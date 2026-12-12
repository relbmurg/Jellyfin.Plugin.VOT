using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Media;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VOT.Infrastructure.Yandex;

/// <summary>
/// Requests a voice-over from Yandex's unofficial VOT service.
/// </summary>
public sealed class YandexVoiceOverClient : IYandexVoiceOverClient
{
    private const string ApiBaseUrl = "https://api.browser.yandex.ru";
    private const string HmacKey = "bt8xH3VOlb4mqf0nqAibnDOoiPlXsisf";
    private const string ComponentVersion = "26.11.1.1124";
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/154.0.0.0 YaBrowser/26.11.0.0 Safari/537.36";
    private const string SessionPath = "/session/create";
    private const string TranslationPath = "/video-translation/translate";
    private const string SubtitlesPath = "/video-subtitles/get-subtitles";
    private const long MaximumAudioBytes = 1024L * 1024 * 1024;
    private const int MaximumSubtitleResponseBytes = 16 * 1024 * 1024;
    private const int MaximumProtocolResponseBytes = 1024 * 1024;
    private const int MaximumDownloadAttempts = 4;
    private const int MaximumConsecutiveRequestFailures = 5;

    private static readonly TimeSpan TranslationTimeout = TimeSpan.FromHours(1);
    private static readonly TimeSpan ApiRequestTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MinimumPollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BusyRetryInterval = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MaximumSessionAge = TimeSpan.FromHours(1);
    private static readonly TimeSpan[] SubtitleRetryIntervals =
    [
        TimeSpan.Zero,
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(15)
    ];

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<YandexVoiceOverClient> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="YandexVoiceOverClient"/> class.
    /// </summary>
    /// <param name="httpClientFactory">Creates HTTP clients.</param>
    /// <param name="logger">Logs optional subtitle retrieval failures.</param>
    public YandexVoiceOverClient(IHttpClientFactory httpClientFactory, ILogger<YandexVoiceOverClient> logger)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<TranslationResult> TranslateAsync(
        Uri sourceVideoUrl,
        TimeSpan mediaDuration,
        string sourceLanguage,
        string targetLanguage,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourceVideoUrl);
        if (sourceVideoUrl.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("The shared video URL must use HTTPS.", nameof(sourceVideoUrl));
        }

        if (mediaDuration <= TimeSpan.Zero || mediaDuration > TimeSpan.FromHours(4))
        {
            throw new ArgumentOutOfRangeException(nameof(mediaDuration), "Yandex VOT accepts media durations up to four hours.");
        }

        var requestLanguage = NormalizeLanguage(sourceLanguage, nameof(sourceLanguage));
        var responseLanguage = NormalizeLanguage(targetLanguage, nameof(targetLanguage));
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(TranslationTimeout);
        var operationToken = timeoutSource.Token;
        var startedAt = Stopwatch.GetTimestamp();
        var errors = 0;
        VotSession? session = null;

        _logger.LogInformation(
            "Starting Yandex VOT translation: {SourceLanguage} -> {TargetLanguage}, media duration {DurationSeconds} seconds.",
            requestLanguage,
            responseLanguage,
            mediaDuration.TotalSeconds);
        try
        {
            while (true)
            {
                operationToken.ThrowIfCancellationRequested();
                try
                {
                    session = await EnsureSessionAsync(session, operationToken).ConfigureAwait(false);
                    var requestBody = EncodeTranslationRequest(
                        sourceVideoUrl.AbsoluteUri,
                        mediaDuration.TotalSeconds,
                        requestLanguage,
                        responseLanguage);
                    var responseBytes = await SendProtocolRequestAsync(
                            TranslationPath,
                            requestBody,
                            session,
                            "Vtrans",
                            operationToken)
                        .ConfigureAwait(false);
                    var translation = DecodeTranslationResponse(responseBytes);
                    errors = 0;
                    _logger.LogInformation("Yandex VOT translation status {Status} received.", translation.Status);

                    switch (translation.Status)
                    {
                        case 0:
                            throw new InvalidOperationException(GetFailureMessage(translation.Message));
                        case 1:
                            if (string.IsNullOrWhiteSpace(translation.AudioUrl))
                            {
                                throw new InvalidDataException("Yandex reported a completed translation without an audio URL.");
                            }

                            _logger.LogInformation("Yandex VOT translation completed; downloading translated audio.");
                            var audio = await DownloadAudioAsync(translation.AudioUrl, operationToken).ConfigureAwait(false);
                            try
                            {
                                session = await EnsureSessionAsync(session, operationToken).ConfigureAwait(false);
                                var subtitles = await DownloadTranslatedSubtitlesAsync(
                                        sourceVideoUrl,
                                        requestLanguage,
                                        responseLanguage,
                                        session,
                                        operationToken)
                                    .ConfigureAwait(false);
                                _logger.LogInformation("Yandex VOT audio and subtitle artifacts downloaded.");
                                return new TranslationResult(audio, subtitles);
                            }
                            catch
                            {
                                await audio.DisposeAsync().ConfigureAwait(false);
                                throw;
                            }

                        case 2:
                        case 3:
                        case 5:
                            await Task.Delay(GetPollInterval(translation.RemainingTimeSeconds), operationToken).ConfigureAwait(false);
                            break;
                        case 6:
                            throw new InvalidOperationException("Yandex requested audio upload instead of accepting the shared audio URL. This source format is not supported by the current VOT workflow.");
                        case 7:
                            throw new InvalidOperationException("Yandex requires an authenticated session to translate this media.");
                        case 8:
                            if (Stopwatch.GetElapsedTime(startedAt) >= TranslationTimeout)
                            {
                                throw new TimeoutException("Yandex kept refusing new translations for an hour. Please try again later.");
                            }

                            await Task.Delay(BusyRetryInterval, operationToken).ConfigureAwait(false);
                            break;
                        default:
                            throw new InvalidDataException($"Yandex returned an unsupported VOT status ({translation.Status}).");
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeoutSource.IsCancellationRequested)
                {
                    throw new TimeoutException("Yandex did not finish the voice-over within one hour.");
                }
                catch (TimeoutException) when (Stopwatch.GetElapsedTime(startedAt) < TranslationTimeout)
                {
                    if (++errors > MaximumConsecutiveRequestFailures)
                    {
                        throw new HttpRequestException("Yandex VOT did not respond after repeated request timeouts.");
                    }

                    await Task.Delay(BusyRetryInterval, operationToken).ConfigureAwait(false);
                }
                catch (HttpRequestException exception) when (Stopwatch.GetElapsedTime(startedAt) < TranslationTimeout)
                {
                    if (++errors > MaximumConsecutiveRequestFailures)
                    {
                        throw new HttpRequestException("Yandex VOT did not respond after repeated request failures.", exception);
                    }

                    await Task.Delay(BusyRetryInterval, operationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeoutSource.IsCancellationRequested)
        {
            throw new TimeoutException("Yandex did not finish the voice-over within one hour.");
        }
    }

    private async Task<VotSession> EnsureSessionAsync(VotSession? session, CancellationToken cancellationToken)
    {
        if (session is not null && session.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(1))
        {
            return session;
        }

        var uuid = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        using var body = new ProtoWriter();
        body.WriteString(1, uuid);
        body.WriteString(2, "video-translation");
        var sessionBody = body.ToArray();
        using var request = CreateProtocolRequest(SessionPath, sessionBody);
        request.Headers.TryAddWithoutValidation("Vtrans-Signature", Sign(sessionBody));

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(ApiRequestTimeout);
        try
        {
            using var response = await _httpClientFactory.CreateClient(nameof(YandexVoiceOverClient))
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token)
                .ConfigureAwait(false);
            var responseBody = await ReadProtocolResponseAsync(response, timeoutSource.Token).ConfigureAwait(false);
            EnsureSuccess(response.StatusCode, "Yandex VOT session creation");
            var sessionResponse = DecodeSessionResponse(responseBody);
            if (string.IsNullOrWhiteSpace(sessionResponse.SecretKey) || sessionResponse.ExpiresInSeconds <= 0)
            {
                throw new InvalidDataException("Yandex returned an incomplete VOT session response.");
            }

            var expiresIn = TimeSpan.FromSeconds(Math.Min(sessionResponse.ExpiresInSeconds, MaximumSessionAge.TotalSeconds));
            return new VotSession(uuid, sessionResponse.SecretKey, DateTimeOffset.UtcNow.Add(expiresIn));
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Yandex VOT session creation timed out.", exception);
        }
    }

    private async Task<byte[]> SendProtocolRequestAsync(
        string path,
        byte[] body,
        VotSession session,
        string securityType,
        CancellationToken cancellationToken)
    {
        using var request = CreateProtocolRequest(path, body);
        var token = $"{session.Uuid}:{path}:{ComponentVersion}";
        request.Headers.TryAddWithoutValidation($"{securityType}-Signature", Sign(body));
        request.Headers.TryAddWithoutValidation($"Sec-{securityType}-Sk", session.SecretKey);
        request.Headers.TryAddWithoutValidation($"Sec-{securityType}-Token", $"{Sign(Encoding.UTF8.GetBytes(token))}:{token}");

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(ApiRequestTimeout);
        try
        {
            using var response = await _httpClientFactory.CreateClient(nameof(YandexVoiceOverClient))
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token)
                .ConfigureAwait(false);
            var responseBody = await ReadProtocolResponseAsync(response, timeoutSource.Token).ConfigureAwait(false);
            EnsureSuccess(response.StatusCode, "Yandex VOT translation request");
            return responseBody;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Yandex VOT translation request timed out.", exception);
        }
    }

    private async Task<Stream?> DownloadTranslatedSubtitlesAsync(
            Uri sourceVideoUrl,
            string requestLanguage,
            string targetLanguage,
            VotSession session,
            CancellationToken cancellationToken)
        {
            Exception? lastException = null;
            for (var attempt = 0; attempt < SubtitleRetryIntervals.Length; attempt++)
            {
                var delay = SubtitleRetryIntervals[attempt];
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }

                try
                {
                    var requestBody = EncodeSubtitlesRequest(sourceVideoUrl.AbsoluteUri, requestLanguage);
                    var responseBytes = await SendProtocolRequestAsync(
                            SubtitlesPath,
                            requestBody,
                            session,
                            "Vsubs",
                            cancellationToken)
                        .ConfigureAwait(false);
                    var response = DecodeSubtitlesResponse(responseBytes);
                    var subtitle = response.Subtitles.FirstOrDefault(entry =>
                            LanguageMatches(entry.TranslatedLanguage, targetLanguage)
                            && !string.IsNullOrWhiteSpace(entry.TranslatedUrl))
                        ?? response.Subtitles.FirstOrDefault(entry =>
                            LanguageMatches(entry.Language, targetLanguage)
                            && !string.IsNullOrWhiteSpace(entry.Url));
                    if (subtitle is not null)
                    {
                        var subtitleUrl = !string.IsNullOrWhiteSpace(subtitle.TranslatedUrl)
                            ? subtitle.TranslatedUrl
                            : subtitle.Url;
                        return await DownloadAndFormatSubtitlesAsync(subtitleUrl!, cancellationToken).ConfigureAwait(false);
                    }

                    if (!response.Waiting && attempt == SubtitleRetryIntervals.Length - 1)
                    {
                        return null;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is HttpRequestException or IOException or TimeoutException or InvalidDataException or JsonException)
                {
                    lastException = exception;
                }
            }

            if (lastException is not null)
            {
                _logger.LogWarning(lastException, "Yandex subtitles were unavailable; continuing with translated audio only.");
            }

            return null;
        }

    private async Task<Stream?> DownloadAndFormatSubtitlesAsync(string subtitleUrl, CancellationToken cancellationToken)
    {
            if (!Uri.TryCreate(subtitleUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidDataException("Yandex returned an invalid or non-HTTPS subtitle URL.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(ApiRequestTimeout);
            try
            {
                using var response = await _httpClientFactory.CreateClient(nameof(YandexVoiceOverClient))
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token)
                    .ConfigureAwait(false);
                EnsureSuccess(response.StatusCode, "Yandex translated-subtitle download");
                if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                {
                    throw new InvalidDataException("Yandex redirected the translated-subtitle download to a non-HTTPS URL.");
                }

                if (response.Content.Headers.ContentLength is > MaximumSubtitleResponseBytes)
                {
                    throw new InvalidDataException("Yandex returned an oversized translated-subtitle response.");
                }

                using var input = await response.Content.ReadAsStreamAsync(timeoutSource.Token).ConfigureAwait(false);
                using var contents = new MemoryStream();
                var buffer = new byte[8192];
                int bytesRead;
                while ((bytesRead = await input.ReadAsync(buffer, timeoutSource.Token).ConfigureAwait(false)) > 0)
                {
                    if (contents.Length + bytesRead > MaximumSubtitleResponseBytes)
                    {
                        throw new InvalidDataException("Yandex returned an oversized translated-subtitle response.");
                    }

                    await contents.WriteAsync(buffer.AsMemory(0, bytesRead), timeoutSource.Token).ConfigureAwait(false);
                }

                return FormatSubtitlesAsSrt(contents.ToArray());
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Yandex translated-subtitle download timed out.", exception);
            }
    }

    private async Task<Stream> DownloadAudioAsync(string audioUrl, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(audioUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidDataException("Yandex returned an invalid or non-HTTPS audio URL.");
        }

        Exception? lastException = null;
        for (var attempt = 1; attempt <= MaximumDownloadAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var temporaryPath = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-yandex-{Guid.NewGuid():N}.audio");
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                using var response = await _httpClientFactory.CreateClient(nameof(YandexVoiceOverClient))
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                EnsureSuccess(response.StatusCode, "Yandex translated-audio download");
                if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                {
                    throw new InvalidDataException("Yandex redirected the translated-audio download to a non-HTTPS URL.");
                }

                if (response.Content.Headers.ContentLength is > MaximumAudioBytes)
                {
                    throw new InvalidDataException("The translated audio exceeds the 1 GiB download limit.");
                }

                var buffer = new byte[81920];
                long totalBytes = 0;
                var output = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using (output.ConfigureAwait(false))
                {
                    using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    int bytesRead;
                    while ((bytesRead = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        totalBytes += bytesRead;
                        if (totalBytes > MaximumAudioBytes)
                        {
                            throw new InvalidDataException("The translated audio exceeds the 1 GiB download limit.");
                        }

                        await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                    }
                }

                if (totalBytes < 1024)
                {
                    throw new InvalidDataException("Yandex returned an empty or truncated translated-audio file.");
                }

                var mediaType = response.Content.Headers.ContentType?.MediaType;
                if (IsHtmlResponse(mediaType) || !HasMpegAudioSignature(temporaryPath))
                {
                    throw new InvalidDataException("Yandex returned a non-MP3 response instead of translated audio.");
                }

                return new FileStream(temporaryPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
            }
            catch (OperationCanceledException)
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }

                throw;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or TimeoutException or InvalidDataException)
            {
                lastException = exception;
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }

                if (attempt == MaximumDownloadAttempts)
                {
                    break;
                }

                await Task.Delay(TimeSpan.FromSeconds(5 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException("Yandex's translated audio could not be downloaded after repeated attempts.", lastException);
    }

    private static HttpRequestMessage CreateProtocolRequest(string path, byte[] body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, ApiBaseUrl + path)
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/x-protobuf"));
        request.Headers.AcceptLanguage.ParseAdd("en");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Pragma", "no-cache");
        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache");
        return request;
    }

    private static byte[] EncodeTranslationRequest(string url, double durationSeconds, string requestLanguage, string responseLanguage)
    {
        using var writer = new ProtoWriter();
        writer.WriteString(3, url);
        writer.WriteBool(5, true);
        writer.WriteDouble(6, durationSeconds);
        writer.WriteBool(7, true);
        writer.WriteString(8, requestLanguage);
        writer.WriteBool(9, false);
        writer.WriteBool(10, false);
        writer.WriteBool(13, false);
        writer.WriteString(14, responseLanguage);
        writer.WriteBool(15, true);
        writer.WriteInt32(16, 2);
        writer.WriteBool(17, false);
        writer.WriteBool(18, false);
        writer.WriteString(19, string.Empty);
        return writer.ToArray();
    }

    private static byte[] EncodeSubtitlesRequest(string url, string requestLanguage)
    {
        using var writer = new ProtoWriter();
        writer.WriteString(1, url);
        writer.WriteString(2, requestLanguage);
        return writer.ToArray();
    }

    private static VotSessionResponse DecodeSessionResponse(byte[] response)
    {
        var reader = new ProtoReader(response);
        string? secretKey = null;
        var expiresIn = 0;
        while (reader.TryReadField(out var field, out var wireType))
        {
            switch (field)
            {
                case 1 when wireType == 2:
                    secretKey = reader.ReadString();
                    break;
                case 2 when wireType == 0:
                    expiresIn = checked((int)reader.ReadVarInt());
                    break;
                default:
                    reader.Skip(wireType);
                    break;
            }
        }

        return new VotSessionResponse(secretKey, expiresIn);
    }

    private static VotTranslationResponse DecodeTranslationResponse(byte[] response)
    {
        var reader = new ProtoReader(response);
        string? audioUrl = null;
        string? message = null;
        var status = -1;
        int? remainingTimeSeconds = null;
        while (reader.TryReadField(out var field, out var wireType))
        {
            switch (field)
            {
                case 1 when wireType == 2:
                    audioUrl = reader.ReadString();
                    break;
                case 4 when wireType == 0:
                    status = checked((int)reader.ReadVarInt());
                    break;
                case 5 when wireType == 0:
                    remainingTimeSeconds = checked((int)reader.ReadVarInt());
                    break;
                case 9 when wireType == 2:
                    message = reader.ReadString();
                    break;
                default:
                    reader.Skip(wireType);
                    break;
            }
        }

        if (status < 0)
        {
            throw new InvalidDataException("Yandex returned a VOT response without a status.");
        }

        return new VotTranslationResponse(status, audioUrl, remainingTimeSeconds, message);
    }

    private static VotSubtitlesResponse DecodeSubtitlesResponse(byte[] response)
    {
        var reader = new ProtoReader(response);
        var waiting = false;
        var subtitles = new List<YandexSubtitle>();
        while (reader.TryReadField(out var field, out var wireType))
        {
            switch (field)
            {
                case 1 when wireType == 0:
                    waiting = reader.ReadVarInt() != 0;
                    break;
                case 2 when wireType == 2:
                    subtitles.Add(DecodeSubtitle(reader.ReadBytes()));
                    break;
                default:
                    reader.Skip(wireType);
                    break;
            }
        }

        return new VotSubtitlesResponse(waiting, subtitles);
    }

    private static YandexSubtitle DecodeSubtitle(byte[] response)
    {
        var reader = new ProtoReader(response);
        string? language = null;
        string? url = null;
        string? translatedLanguage = null;
        string? translatedUrl = null;
        while (reader.TryReadField(out var field, out var wireType))
        {
            switch (field)
            {
                case 1 when wireType == 2:
                    language = reader.ReadString();
                    break;
                case 2 when wireType == 2:
                    url = reader.ReadString();
                    break;
                case 4 when wireType == 2:
                    translatedLanguage = reader.ReadString();
                    break;
                case 5 when wireType == 2:
                    translatedUrl = reader.ReadString();
                    break;
                default:
                    reader.Skip(wireType);
                    break;
            }
        }

        return new YandexSubtitle(language, url, translatedLanguage, translatedUrl);
    }

    private static Stream? FormatSubtitlesAsSrt(byte[] response)
    {
        using var document = JsonDocument.Parse(response);
        if (!document.RootElement.TryGetProperty("subtitles", out var subtitleItems)
            || subtitleItems.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Yandex returned subtitles without a subtitle cue list.");
        }

        var result = new StringBuilder();
        var cueNumber = 0;
        foreach (var item in subtitleItems.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("startMs", out var startElement)
                || !startElement.TryGetDecimal(out var startMillisecondsValue)
                || !item.TryGetProperty("durationMs", out var durationElement)
                || !durationElement.TryGetDecimal(out var durationMillisecondsValue)
                || !item.TryGetProperty("text", out var textElement)
                || textElement.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("Yandex returned a subtitle cue with invalid fields.");
            }

            var maximumDurationMilliseconds = (decimal)TimeSpan.FromHours(4).TotalMilliseconds;
            if (startMillisecondsValue < 0 || durationMillisecondsValue <= 0
                || startMillisecondsValue > maximumDurationMilliseconds - durationMillisecondsValue)
            {
                throw new InvalidDataException("Yandex returned subtitle timestamps outside the supported media duration.");
            }

            var startMilliseconds = decimal.ToInt64(decimal.Round(startMillisecondsValue, 0, MidpointRounding.AwayFromZero));
            var endMilliseconds = decimal.ToInt64(decimal.Round(startMillisecondsValue + durationMillisecondsValue, 0, MidpointRounding.AwayFromZero));

            var text = textElement.GetString();
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            cueNumber++;
            result.Append(cueNumber.ToString(CultureInfo.InvariantCulture))
                .Append("\r\n")
                .Append(FormatSrtTimestamp(startMilliseconds))
                .Append(" --> ")
                .Append(FormatSrtTimestamp(endMilliseconds))
                .Append("\r\n")
                .Append(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'))
                .Append("\r\n\r\n");
        }

        return cueNumber == 0
            ? null
            : new MemoryStream(Encoding.UTF8.GetBytes(result.ToString()), writable: false);
    }

    private static string FormatSrtTimestamp(long milliseconds)
    {
        var value = TimeSpan.FromMilliseconds(milliseconds);
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0:00}:{1:00}:{2:00},{3:000}",
            (long)value.TotalHours,
            value.Minutes,
            value.Seconds,
            value.Milliseconds);
    }

    private static bool LanguageMatches(string? language, string expectedLanguage)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return false;
        }

        var languageCode = language.Trim().Replace('_', '-').Split('-', 2)[0];
        return string.Equals(languageCode, expectedLanguage, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<byte[]> ReadProtocolResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is > MaximumProtocolResponseBytes)
        {
            throw new InvalidDataException("Yandex returned an oversized VOT protocol response.");
        }

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();

        var chunk = new byte[8192];
        int count;

        while ((count = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + count > MaximumProtocolResponseBytes)
            {
                throw new InvalidDataException("Yandex returned an oversized VOT protocol response.");
            }

            await buffer.WriteAsync(chunk.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
        }

        return buffer.ToArray();
    }

    private static void EnsureSuccess(HttpStatusCode statusCode, string operation)
    {
        if (statusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException($"{operation} failed with HTTP {(int)statusCode}.", null, statusCode);
        }
    }

    private static TimeSpan GetPollInterval(int? remainingTimeSeconds)
    {
        if (remainingTimeSeconds is not > 0)
        {
            return DefaultPollInterval;
        }

        var indicatedWait = TimeSpan.FromSeconds(remainingTimeSeconds.Value);
        return indicatedWait < MinimumPollInterval
            ? MinimumPollInterval
            : indicatedWait < DefaultPollInterval ? indicatedWait : DefaultPollInterval;
    }

    private static string GetFailureMessage(string? message)
    {
        return string.IsNullOrWhiteSpace(message)
            ? "Yandex could not translate the supplied media."
            : $"Yandex could not translate the supplied media: {message}";
    }

    private static string NormalizeLanguage(string language, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            throw new ArgumentException("A language code is required.", parameterName);
        }

        var normalized = language.Trim().Replace('_', '-').Split('-', 2)[0].ToLowerInvariant();
        return normalized.Length switch
        {
            2 => normalized,
            3 => NormalizeThreeLetterLanguage(normalized, parameterName),
            _ => throw new ArgumentException("Language codes must use ISO 639-1 or ISO 639-2 format.", parameterName)
        };
    }

    private static string NormalizeThreeLetterLanguage(string language, string parameterName)
    {
        var culture = CultureInfo.GetCultures(CultureTypes.AllCultures)
            .FirstOrDefault(candidate => string.Equals(candidate.ThreeLetterISOLanguageName, language, StringComparison.OrdinalIgnoreCase)
                && candidate.TwoLetterISOLanguageName.Length == 2
                && !string.Equals(candidate.TwoLetterISOLanguageName, "iv", StringComparison.OrdinalIgnoreCase));
        return culture?.TwoLetterISOLanguageName
            ?? throw new ArgumentException("The language code is not recognized.", parameterName);
    }

    private static string Sign(ReadOnlySpan<byte> data)
    {
        var key = Encoding.UTF8.GetBytes(HmacKey);
        return Convert.ToHexString(HMACSHA256.HashData(key, data)).ToLowerInvariant();
    }

    private static bool IsHtmlResponse(string? mediaType)
    {
        return mediaType is not null
            && (mediaType.Contains("html", StringComparison.OrdinalIgnoreCase)
                || mediaType.Contains("json", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasMpegAudioSignature(string path)
    {
        using var stream = File.OpenRead(path);
        var header = new byte[2048];
        var bytesRead = stream.Read(header);
        if (bytesRead >= 3 && header.AsSpan(0, 3).SequenceEqual("ID3"u8))
        {
            return true;
        }

        for (var index = 0; index < bytesRead - 1; index++)
        {
            if (header[index] == 0xff
                && (header[index + 1] & 0xe0) == 0xe0
                && (header[index + 1] & 0x18) != 0x08
                && (header[index + 1] & 0x06) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private sealed record VotSession(string Uuid, string SecretKey, DateTimeOffset ExpiresAtUtc);

    private sealed record VotSessionResponse(string? SecretKey, int ExpiresInSeconds);

    private sealed record VotTranslationResponse(int Status, string? AudioUrl, int? RemainingTimeSeconds, string? Message);

    private sealed record VotSubtitlesResponse(bool Waiting, IReadOnlyList<YandexSubtitle> Subtitles);

    private sealed record YandexSubtitle(string? Language, string? Url, string? TranslatedLanguage, string? TranslatedUrl);

    private sealed class ProtoWriter : IDisposable
    {
        private readonly MemoryStream _stream = new();

        public void WriteString(int fieldNumber, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            WriteKey(fieldNumber, 2);
            WriteVarInt((ulong)bytes.Length);
            _stream.Write(bytes);
        }

        public void WriteBool(int fieldNumber, bool value)
        {
            WriteKey(fieldNumber, 0);
            WriteVarInt(value ? 1UL : 0UL);
        }

        public void WriteInt32(int fieldNumber, int value)
        {
            WriteKey(fieldNumber, 0);
            WriteVarInt(unchecked((ulong)(long)value));
        }

        public void WriteDouble(int fieldNumber, double value)
        {
            WriteKey(fieldNumber, 1);
            Span<byte> bytes = stackalloc byte[sizeof(double)];
            BinaryPrimitives.WriteInt64LittleEndian(bytes, BitConverter.DoubleToInt64Bits(value));
            _stream.Write(bytes);
        }

        public byte[] ToArray() => _stream.ToArray();

        public void Dispose() => _stream.Dispose();

        private void WriteKey(int fieldNumber, int wireType)
        {
            WriteVarInt((ulong)((fieldNumber << 3) | wireType));
        }

        private void WriteVarInt(ulong value)
        {
            while (value >= 0x80)
            {
                _stream.WriteByte((byte)(value | 0x80));
                value >>= 7;
            }

            _stream.WriteByte((byte)value);
        }
    }

    private sealed class ProtoReader(byte[] data)
    {
        private int _position;

        public bool TryReadField(out int fieldNumber, out int wireType)
        {
            if (_position >= data.Length)
            {
                fieldNumber = 0;
                wireType = 0;
                return false;
            }

            var key = ReadVarInt();
            fieldNumber = checked((int)(key >> 3));
            wireType = (int)(key & 7);
            if (fieldNumber == 0)
            {
                throw new InvalidDataException("Yandex returned an invalid protobuf field number.");
            }

            return true;
        }

        public ulong ReadVarInt()
        {
            ulong value = 0;
            for (var shift = 0; shift < 64; shift += 7)
            {
                if (_position >= data.Length)
                {
                    throw new InvalidDataException("Yandex returned a truncated protobuf value.");
                }

                var current = data[_position++];
                if (shift == 63 && current > 1)
                {
                    throw new InvalidDataException("Yandex returned an invalid protobuf varint.");
                }

                value |= (ulong)(current & 0x7f) << shift;
                if ((current & 0x80) == 0)
                {
                    return value;
                }
            }

            throw new InvalidDataException("Yandex returned an invalid protobuf varint.");
        }

        public string ReadString()
        {
            var length = checked((int)ReadVarInt());
            if (length < 0 || _position + length > data.Length)
            {
                throw new InvalidDataException("Yandex returned a truncated protobuf string.");
            }

            var value = Encoding.UTF8.GetString(data.AsSpan(_position, length));
            _position += length;
            return value;
        }

        public byte[] ReadBytes()
        {
            var length = checked((int)ReadVarInt());
            if (length < 0 || length > data.Length - _position)
            {
                throw new InvalidDataException("Yandex returned a truncated protobuf byte sequence.");
            }

            var value = data.AsSpan(_position, length).ToArray();
            _position += length;
            return value;
        }

        public void Skip(int wireType)
        {
            switch (wireType)
            {
                case 0:
                    _ = ReadVarInt();
                    break;
                case 1:
                    Advance(sizeof(long));
                    break;
                case 2:
                    Advance(checked((int)ReadVarInt()));
                    break;
                case 5:
                    Advance(sizeof(int));
                    break;
                default:
                    throw new InvalidDataException("Yandex returned an unsupported protobuf wire type.");
            }
        }

        private void Advance(int count)
        {
            if (count < 0 || count > data.Length - _position)
            {
                throw new InvalidDataException("Yandex returned a truncated protobuf field.");
            }

            _position += count;
        }
    }
}
