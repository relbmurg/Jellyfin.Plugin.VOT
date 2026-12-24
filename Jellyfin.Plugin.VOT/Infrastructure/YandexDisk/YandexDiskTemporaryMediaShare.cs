using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;

/// <summary>
/// Uploads lightweight video to Yandex Disk, publishes it for translation, then unpublishes and deletes it.
/// </summary>
public sealed class YandexDiskTemporaryMediaShare : ITemporaryMediaShare
{
    private const string DiskApiBaseUrl = "https://cloud-api.yandex.net/v1/disk";
    private const string MediaPathPrefix = "app:/jellyfin-vot-";
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly YandexDiskOAuthService _oauthService;
    private readonly ILogger<YandexDiskTemporaryMediaShare> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="YandexDiskTemporaryMediaShare"/> class.
    /// </summary>
    /// <param name="httpClientFactory">Creates Disk API clients.</param>
    /// <param name="oauthService">Provides a valid encrypted OAuth token.</param>
    /// <param name="logger">Logs temporary upload and cleanup progress.</param>
    public YandexDiskTemporaryMediaShare(
        IHttpClientFactory httpClientFactory,
        YandexDiskOAuthService oauthService,
        ILogger<YandexDiskTemporaryMediaShare>? logger = null)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _oauthService = oauthService ?? throw new ArgumentNullException(nameof(oauthService));
        _logger = logger ?? NullLogger<YandexDiskTemporaryMediaShare>.Instance;
    }

    /// <inheritdoc />
    public async Task<TranslationResult> ProcessWithTemporaryShareAsync(
        Stream media,
        Func<Uri, CancellationToken, Task<TranslationResult>> processSharedMediaAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(processSharedMediaAsync);
        if (!media.CanRead)
        {
            throw new ArgumentException("The media stream must be readable.", nameof(media));
        }

        var diskPath = MediaPathPrefix + Guid.NewGuid().ToString("N") + ".mp4";
        TranslationResult? result = null;
        Exception? operationException = null;
        try
        {
            _logger.LogInformation("Starting temporary Yandex Disk upload and share.");
            var accessToken = await _oauthService.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var uploadUrl = await GetUploadUrlAsync(diskPath, accessToken, cancellationToken).ConfigureAwait(false);
            await UploadMediaAsync(media, uploadUrl, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Temporary Yandex Disk media upload completed.");
            await PublishAsync(diskPath, accessToken, cancellationToken).ConfigureAwait(false);
            var publicUrl = await GetPublicUrlAsync(diskPath, accessToken, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            _logger.LogInformation("Processing media through temporary Yandex Disk public link.");
            result = await processSharedMediaAsync(publicUrl, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The media processor returned no translated result.");
            _logger.LogInformation("Temporary shared-media processing completed.");
        }
        catch (Exception exception)
        {
            operationException = exception;
        }

        _logger.LogInformation("Starting temporary Yandex Disk cleanup.");
        var cleanupExceptions = await CleanupAsync(diskPath).ConfigureAwait(false);
        if (cleanupExceptions.Count > 0 && result is not null)
        {
            try
            {
                result.Dispose();
            }
            catch (Exception exception)
            {
                cleanupExceptions.Add(exception);
            }
        }

        if (operationException is not null)
        {
            if (cleanupExceptions.Count > 0)
            {
                cleanupExceptions.Insert(0, operationException);
                throw new AggregateException("Temporary Yandex Disk processing failed and cleanup was incomplete.", cleanupExceptions);
            }

            ExceptionDispatchInfo.Capture(operationException).Throw();
        }

        if (cleanupExceptions.Count > 0)
        {
            throw new AggregateException("Temporary Yandex Disk cleanup was incomplete.", cleanupExceptions);
        }

        _logger.LogInformation("Temporary Yandex Disk public link revoked and cloud file deleted.");
        return result ?? throw new InvalidOperationException("The temporary Yandex Disk operation returned no translated result.");
    }

    private async Task<Uri> GetUploadUrlAsync(string diskPath, string accessToken, CancellationToken cancellationToken)
    {
        using var response = await SendApiAsync(
                HttpMethod.Get,
                "/resources/upload",
                new Dictionary<string, string> { ["path"] = diskPath, ["overwrite"] = "true" },
                accessToken,
                cancellationToken)
            .ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response.StatusCode, body, "Yandex Disk upload URL request");
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("href", out var hrefElement)
            || hrefElement.ValueKind != JsonValueKind.String
            || !Uri.TryCreate(hrefElement.GetString(), UriKind.Absolute, out var uploadUrl)
            || uploadUrl.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("Yandex Disk returned an invalid upload URL.");
        }

        return uploadUrl;
    }

    private async Task UploadMediaAsync(Stream media, Uri uploadUrl, CancellationToken cancellationToken)
    {
        using var content = new StreamContent(new NonDisposingStream(media));
        content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        if (media.CanSeek)
        {
            content.Headers.ContentLength = media.Length - media.Position;
        }

        using var request = new HttpRequestMessage(HttpMethod.Put, uploadUrl) { Content = content };
        using var response = await _httpClientFactory.CreateClient(nameof(YandexDiskTemporaryMediaShare))
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response.StatusCode, body, "Yandex Disk media upload");
    }

    private async Task PublishAsync(string diskPath, string accessToken, CancellationToken cancellationToken)
    {
        using var response = await SendApiAsync(
                HttpMethod.Put,
                "/resources/publish",
                new Dictionary<string, string> { ["path"] = diskPath },
                accessToken,
                cancellationToken)
            .ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response.StatusCode, body, "Yandex Disk temporary link publication");
    }

    private async Task<Uri> GetPublicUrlAsync(string diskPath, string accessToken, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var response = await SendApiAsync(
                    HttpMethod.Get,
                    "/resources",
                    new Dictionary<string, string> { ["path"] = diskPath, ["fields"] = "public_url" },
                    accessToken,
                    cancellationToken)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            EnsureSuccess(response.StatusCode, body, "Yandex Disk public link lookup");
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("public_url", out var publicUrlElement)
                && publicUrlElement.ValueKind == JsonValueKind.String
                && Uri.TryCreate(publicUrlElement.GetString(), UriKind.Absolute, out var publicUrl)
                && publicUrl.Scheme == Uri.UriSchemeHttps)
            {
                return publicUrl;
            }

            if (attempt < 4)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt + 1), cancellationToken).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException("Yandex Disk did not provide a public link after publishing the temporary file.");
    }

    private async Task<List<Exception>> CleanupAsync(string diskPath)
    {
        var exceptions = new List<Exception>();
        string accessToken;
        try
        {
            accessToken = await _oauthService.GetAccessTokenAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            exceptions.Add(exception);
            return exceptions;
        }

        await TryCleanupRequestAsync(
                HttpMethod.Put,
                "/resources/unpublish",
                diskPath,
                "Yandex Disk public link revocation",
                accessToken,
                exceptions,
                ignoreConflict: true)
            .ConfigureAwait(false);
        await TryCleanupRequestAsync(
                HttpMethod.Delete,
                "/resources",
                diskPath,
                "Yandex Disk temporary file deletion",
                accessToken,
                exceptions,
                permanently: true)
            .ConfigureAwait(false);
        return exceptions;
    }

    private async Task TryCleanupRequestAsync(
        HttpMethod method,
        string endpoint,
        string diskPath,
        string operation,
        string accessToken,
        List<Exception> exceptions,
        bool permanently = false,
        bool ignoreConflict = false)
    {
        try
        {
            var parameters = new Dictionary<string, string> { ["path"] = diskPath };
            if (permanently)
            {
                parameters["permanently"] = "true";
            }

            using var response = await SendApiAsync(method, endpoint, parameters, accessToken, CancellationToken.None)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(CancellationToken.None).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound
                || (ignoreConflict && response.StatusCode == HttpStatusCode.Conflict))
            {
                return;
            }

            EnsureSuccess(response.StatusCode, body, operation);
            if (method == HttpMethod.Delete)
            {
                await WaitForDeleteOperationAsync(body, accessToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            exceptions.Add(exception);
        }
    }

    private async Task WaitForDeleteOperationAsync(string responseBody, string accessToken)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return;
        }

        using var document = JsonDocument.Parse(responseBody);
        if (!document.RootElement.TryGetProperty("href", out var hrefElement)
            || hrefElement.ValueKind != JsonValueKind.String
            || !Uri.TryCreate(hrefElement.GetString(), UriKind.Absolute, out var operationUrl)
            || !operationUrl.AbsolutePath.Contains("/operations/", StringComparison.Ordinal))
        {
            return;
        }

        var operationPath = operationUrl.AbsolutePath[
            operationUrl.AbsolutePath.IndexOf("/operations/", StringComparison.Ordinal)..];
        for (var attempt = 0; attempt < 60; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None).ConfigureAwait(false);
            using var response = await SendApiAsync(HttpMethod.Get, operationPath, null, accessToken, CancellationToken.None)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(CancellationToken.None).ConfigureAwait(false);
            EnsureSuccess(response.StatusCode, body, "Yandex Disk deletion status request");
            using var status = JsonDocument.Parse(body);
            var state = status.RootElement.TryGetProperty("status", out var statusElement) ? statusElement.GetString() : null;
            if (string.Equals(state, "success", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (string.Equals(state, "failed", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Yandex Disk reported that temporary file deletion failed.");
            }
        }

        throw new TimeoutException("Yandex Disk did not finish deleting the temporary file within one minute.");
    }

    private async Task<HttpResponseMessage> SendApiAsync(
        HttpMethod method,
        string endpoint,
        IReadOnlyDictionary<string, string>? parameters,
        string accessToken,
        CancellationToken cancellationToken)
    {
        var url = DiskApiBaseUrl + endpoint;
        if (parameters is { Count: > 0 })
        {
            var query = string.Join("&", System.Linq.Enumerable.Select(parameters, pair =>
                Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
            url += "?" + query;
        }

        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("OAuth", accessToken);
        return await _httpClientFactory.CreateClient(nameof(YandexDiskTemporaryMediaShare))
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
    }

    private static void EnsureSuccess(HttpStatusCode statusCode, string responseBody, string operation)
    {
        if ((int)statusCode is >= 200 and <= 299)
        {
            return;
        }

        string? message = null;
        try
        {
            using var document = JsonDocument.Parse(responseBody);
            if (document.RootElement.TryGetProperty("message", out var messageElement)
                && messageElement.ValueKind == JsonValueKind.String)
            {
                message = messageElement.GetString();
            }
            else if (document.RootElement.TryGetProperty("description", out var descriptionElement)
                && descriptionElement.ValueKind == JsonValueKind.String)
            {
                message = descriptionElement.GetString();
            }
        }
        catch (JsonException)
        {
            // The HTTP status remains actionable when Disk does not return a JSON error body.
        }

        var detail = string.IsNullOrWhiteSpace(message) ? string.Empty : $": {message}";
        throw new HttpRequestException($"{operation} failed with HTTP {(int)statusCode}{detail}.", null, statusCode);
    }

    private sealed class NonDisposingStream(Stream inner) : Stream
    {
        [SuppressMessage("Usage", "CA2213", Justification = "The wrapped media stream remains owned by the caller.")]
        private readonly Stream _inner = inner;

        public override bool CanRead => _inner.CanRead;

        public override bool CanSeek => _inner.CanSeek;

        public override bool CanWrite => false;

        public override long Length => _inner.Length;

        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override int Read(Span<byte> buffer) => _inner.Read(buffer);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => _inner.ReadAsync(buffer, offset, count, cancellationToken);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => _inner.ReadAsync(buffer, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
