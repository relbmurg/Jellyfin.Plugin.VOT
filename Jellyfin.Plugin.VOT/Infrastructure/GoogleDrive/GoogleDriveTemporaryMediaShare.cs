using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;

/// <summary>
/// Uploads a lightweight video to Google Drive, grants temporary public read access, and removes both after processing.
/// </summary>
public sealed class GoogleDriveTemporaryMediaShare : ITemporaryMediaShare
{
    private const string DriveApiBaseUrl = "https://www.googleapis.com/drive/v3/files";
    private const string DriveUploadBaseUrl = "https://www.googleapis.com/upload/drive/v3/files";
    private const string DownloadUrlBase = "https://drive.google.com/uc?export=download&id=";
    private const string MediaFileName = "jellyfin-vot-video.mp4";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly GoogleDriveOAuthService _oauthService;
    private readonly ILogger<GoogleDriveTemporaryMediaShare> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="GoogleDriveTemporaryMediaShare"/> class.
    /// </summary>
    /// <param name="httpClientFactory">Creates Drive API clients.</param>
    /// <param name="oauthService">Provides a valid encrypted OAuth token.</param>
    /// <param name="logger">Logs temporary upload, sharing, and cleanup progress.</param>
    public GoogleDriveTemporaryMediaShare(
        IHttpClientFactory httpClientFactory,
        GoogleDriveOAuthService oauthService,
        ILogger<GoogleDriveTemporaryMediaShare>? logger = null)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _oauthService = oauthService ?? throw new ArgumentNullException(nameof(oauthService));
        _logger = logger ?? NullLogger<GoogleDriveTemporaryMediaShare>.Instance;
    }

    /// <summary>
    /// Temporarily uploads media and grants anonymous read access while the callback processes its download URL.
    /// </summary>
    /// <param name="media">The media stream to upload. This method does not dispose it.</param>
    /// <param name="processSharedMediaAsync">Processes the temporary public download URL.</param>
    /// <param name="cancellationToken">A token to cancel upload or processing.</param>
    /// <returns>The translated media produced by the callback.</returns>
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

        string? fileId = null;
        string? permissionId = null;
        TranslationResult? result = null;
        Exception? operationException = null;
        try
        {
            _logger.LogInformation("Starting temporary Google Drive upload and share.");
            var accessToken = await _oauthService.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            fileId = await CreateMediaFileAsync(accessToken).ConfigureAwait(false);
            _logger.LogInformation("Temporary Google Drive file created.");
            cancellationToken.ThrowIfCancellationRequested();
            await UploadMediaContentAsync(media, fileId, accessToken, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Temporary media upload completed.");
            permissionId = await CreatePublicReadPermissionAsync(fileId, accessToken, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Temporary public read permission created.");
            cancellationToken.ThrowIfCancellationRequested();

            var downloadUrl = new Uri(DownloadUrlBase + Uri.EscapeDataString(fileId), UriKind.Absolute);
            _logger.LogInformation("Processing media through temporary public share.");
            result = await processSharedMediaAsync(downloadUrl, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The media processor returned no translated result.");
            _logger.LogInformation("Temporary shared-media processing completed.");
        }
        catch (Exception exception)
        {
            operationException = exception;
        }

        _logger.LogInformation("Starting temporary Google Drive cleanup.");
        var cleanupExceptions = await CleanupAsync(fileId, permissionId).ConfigureAwait(false);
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
                throw new AggregateException("Temporary Google Drive processing failed and cleanup was incomplete.", cleanupExceptions);
            }

            ExceptionDispatchInfo.Capture(operationException).Throw();
        }

        if (cleanupExceptions.Count == 0)
        {
            _logger.LogInformation("Temporary Google Drive public permission revoked and cloud file deleted.");
        }

        if (cleanupExceptions.Count > 0)
        {
            throw new AggregateException("Temporary Google Drive cleanup was incomplete.", cleanupExceptions);
        }

        return result ?? throw new InvalidOperationException("The temporary Google Drive operation returned no translated result.");
    }

    private async Task<string> CreateMediaFileAsync(string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{DriveApiBaseUrl}?fields=id");
        request.Content = new StringContent(
            JsonSerializer.Serialize(new { name = MediaFileName, mimeType = "video/mp4" }),
            Encoding.UTF8,
            "application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        // Finish creation to capture the file ID, so cancellation can still clean up the cloud file.
        using var response = await _httpClientFactory.CreateClient(nameof(GoogleDriveTemporaryMediaShare))
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None)
            .ConfigureAwait(false);
        var responseBody = await response.Content.ReadAsStringAsync(CancellationToken.None).ConfigureAwait(false);
        EnsureSuccess(response.StatusCode, responseBody, "Google Drive temporary file creation");

        using var document = JsonDocument.Parse(responseBody);
        if (!document.RootElement.TryGetProperty("id", out var fileIdElement)
            || fileIdElement.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(fileIdElement.GetString()))
        {
            throw new InvalidOperationException("Google Drive returned a file creation response without a file ID.");
        }

        return fileIdElement.GetString()!;
    }

    private async Task UploadMediaContentAsync(Stream media, string fileId, string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Patch,
            $"{DriveUploadBaseUrl}/{Uri.EscapeDataString(fileId)}?uploadType=media")
        {
            Content = new StreamContent(new NonDisposingStream(media))
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await _httpClientFactory.CreateClient(nameof(GoogleDriveTemporaryMediaShare))
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        var responseBody = await response.Content.ReadAsStringAsync(CancellationToken.None).ConfigureAwait(false);
        EnsureSuccess(response.StatusCode, responseBody, "Google Drive media upload");
    }

    private async Task<string> CreatePublicReadPermissionAsync(string fileId, string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{DriveApiBaseUrl}/{Uri.EscapeDataString(fileId)}/permissions?fields=id");
        request.Content = new StringContent("{\"type\":\"anyone\",\"role\":\"reader\"}", Encoding.UTF8, "application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await _httpClientFactory.CreateClient(nameof(GoogleDriveTemporaryMediaShare))
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        var responseBody = await response.Content.ReadAsStringAsync(CancellationToken.None).ConfigureAwait(false);
        EnsureSuccess(response.StatusCode, responseBody, "Google Drive temporary sharing");

        using var document = JsonDocument.Parse(responseBody);
        if (!document.RootElement.TryGetProperty("id", out var permissionIdElement)
            || permissionIdElement.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(permissionIdElement.GetString()))
        {
            throw new InvalidOperationException("Google Drive returned a sharing response without a permission ID.");
        }

        return permissionIdElement.GetString()!;
    }

    private async Task<List<Exception>> CleanupAsync(string? fileId, string? permissionId)
    {
        var exceptions = new List<Exception>();
        if (fileId is null)
        {
            return exceptions;
        }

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

        if (permissionId is not null)
        {
            await TryDeleteAsync(
                    $"{DriveApiBaseUrl}/{Uri.EscapeDataString(fileId)}/permissions/{Uri.EscapeDataString(permissionId)}",
                    accessToken,
                    "Google Drive public permission revocation",
                    exceptions)
                .ConfigureAwait(false);
        }

        await TryDeleteAsync(
                $"{DriveApiBaseUrl}/{Uri.EscapeDataString(fileId)}",
                accessToken,
                "Google Drive temporary file deletion",
                exceptions)
            .ConfigureAwait(false);
        return exceptions;
    }

    private async Task TryDeleteAsync(string url, string accessToken, string operation, List<Exception> exceptions)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await _httpClientFactory.CreateClient(nameof(GoogleDriveTemporaryMediaShare))
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None)
                .ConfigureAwait(false);
            var responseBody = await response.Content.ReadAsStringAsync(CancellationToken.None).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                EnsureSuccess(response.StatusCode, responseBody, operation);
            }
        }
        catch (Exception exception)
        {
            exceptions.Add(exception);
        }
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
            if (document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out var errorMessage)
                && errorMessage.ValueKind == JsonValueKind.String)
            {
                message = errorMessage.GetString();
            }
        }
        catch (JsonException)
        {
            // The HTTP status remains actionable when Google does not return a JSON error body.
        }

        var detail = string.IsNullOrWhiteSpace(message) ? string.Empty : $": {message}";
        throw new HttpRequestException($"{operation} failed with HTTP {(int)statusCode}{detail}.", null, statusCode);
    }

    private sealed class NonDisposingStream(Stream inner) : Stream
    {
        [SuppressMessage("Usage", "CA2213", Justification = "The wrapped audio stream remains owned by the caller.")]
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
