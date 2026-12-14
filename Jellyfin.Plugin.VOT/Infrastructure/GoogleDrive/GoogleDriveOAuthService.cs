using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;

/// <summary>
/// Implements Google OAuth Device Flow and refreshes Drive access tokens.
/// </summary>
public sealed class GoogleDriveOAuthService : IAsyncDisposable
{
    private const string DeviceCodeEndpoint = "https://oauth2.googleapis.com/device/code";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string DriveFileScope = "https://www.googleapis.com/auth/drive.file";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly GoogleOAuthVault _vault;
    private readonly ILogger<GoogleDriveOAuthService> _logger;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly SemaphoreSlim _tokenRefreshGate = new(1, 1);
    private readonly Lock _statusLock = new();
    private GoogleDeviceAuthorizationStatus _status = new(false, false, false, null, null, null);
    private Task? _pollingTask;
    private CancellationTokenSource? _pollingCancellation;

    /// <summary>
    /// Initializes a new instance of the <see cref="GoogleDriveOAuthService"/> class.
    /// </summary>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="vault">Encrypted storage for Google credentials and tokens.</param>
    /// <param name="logger">The logger.</param>
    public GoogleDriveOAuthService(IHttpClientFactory httpClientFactory, GoogleOAuthVault vault, ILogger<GoogleDriveOAuthService> logger)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Saves Google OAuth client credentials encrypted at rest.
    /// </summary>
    /// <param name="credentials">The OAuth client credentials.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task SaveCredentialsAsync(GoogleOAuthCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        if (string.IsNullOrWhiteSpace(credentials.ClientId) || string.IsNullOrWhiteSpace(credentials.ClientSecret))
        {
            throw new ArgumentException("Both Google OAuth client ID and client secret are required.", nameof(credentials));
        }

        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopPollingAsync().ConfigureAwait(false);
            var recovered = await _vault.SaveCredentialsAsync(
                    new GoogleOAuthCredentials(credentials.ClientId.Trim(), credentials.ClientSecret.Trim()),
                    cancellationToken)
                .ConfigureAwait(false);
            if (recovered)
            {
                _logger.LogWarning("The Google OAuth store could not be decrypted with the current Jellyfin Data Protection key ring and was reset. Google Drive authorization must be renewed.");
                SetStatus(new GoogleDeviceAuthorizationStatus(
                    true,
                    false,
                    false,
                    null,
                    null,
                    "Сохранённые данные OAuth не удалось расшифровать. Проверьте постоянное хранилище ключей Jellyfin; данные пересохранены, подключите Google Drive заново."));
                return;
            }

            var token = await _vault.GetTokenAsync(cancellationToken).ConfigureAwait(false);
            SetStatus(new GoogleDeviceAuthorizationStatus(true, token is not null, false, null, null, "Данные OAuth сохранены."));
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>
    /// Starts Google Device Flow and returns the user code and verification URL.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The initial device authorization status.</returns>
    public async Task<GoogleDeviceAuthorizationStatus> StartDeviceAuthorizationAsync(CancellationToken cancellationToken)
    {
        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_statusLock)
            {
                if (_pollingTask is { IsCompleted: false })
                {
                    throw new InvalidOperationException("Google Device Flow authorization is already in progress.");
                }
            }

            var credentials = await _vault.GetCredentialsAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Configure Google OAuth client credentials before connecting Google Drive.");
            using var content = new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["client_id"] = credentials.ClientId,
                    ["scope"] = DriveFileScope
                });
            using var response = await _httpClientFactory.CreateClient(nameof(GoogleDriveOAuthService))
                .PostAsync(DeviceCodeEndpoint, content, cancellationToken)
                .ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var deviceCode = DeserializeResponse<DeviceCodeResponse>(body, response.IsSuccessStatusCode, "Google device authorization request failed");
            if (string.IsNullOrWhiteSpace(deviceCode.DeviceCode)
                || string.IsNullOrWhiteSpace(deviceCode.UserCode)
                || !Uri.TryCreate(deviceCode.VerificationUrl, UriKind.Absolute, out var verificationUri)
                || verificationUri.Scheme != Uri.UriSchemeHttps
                || deviceCode.ExpiresIn <= 0
                || deviceCode.Interval <= 0)
            {
                throw new InvalidOperationException("Google returned an invalid device authorization response.");
            }

            var existingToken = await _vault.GetTokenAsync(cancellationToken).ConfigureAwait(false);
            var nextStatus = new GoogleDeviceAuthorizationStatus(
                true,
                existingToken is not null,
                true,
                deviceCode.UserCode,
                deviceCode.VerificationUrl,
                "Откройте страницу Google и введите код для подтверждения доступа.");
            var pollingCancellation = new CancellationTokenSource(TimeSpan.FromSeconds(deviceCode.ExpiresIn));
            lock (_statusLock)
            {
                _pollingCancellation?.Dispose();
                _pollingCancellation = pollingCancellation;
                _status = nextStatus;
                _pollingTask = PollForAuthorizationAsync(credentials, deviceCode, pollingCancellation.Token);
            }

            return nextStatus;
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>
    /// Gets the current authorization state without exposing stored credentials or tokens.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The authorization status.</returns>
    public async Task<GoogleDeviceAuthorizationStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            var credentials = await _vault.GetCredentialsAsync(cancellationToken).ConfigureAwait(false);
            var token = await _vault.GetTokenAsync(cancellationToken).ConfigureAwait(false);
            lock (_statusLock)
            {
                _status = _status with
                {
                    IsConfigured = credentials is not null,
                    IsAuthorized = token is not null,
                    ClientId = credentials?.ClientId
                };
                return _status;
            }
        }
        catch (CryptographicException exception)
        {
            _logger.LogWarning(exception, "The Google OAuth store cannot be decrypted with the current Jellyfin Data Protection key ring. Re-save the OAuth credentials and reconnect Google Drive.");
            lock (_statusLock)
            {
                _status = new GoogleDeviceAuthorizationStatus(
                    false,
                    false,
                    false,
                    null,
                    null,
                    "Сохранённые данные OAuth недоступны: проверьте постоянное хранилище ключей Jellyfin, затем заново сохраните Client ID и Client Secret и подключите Google Drive.");
                return _status;
            }
        }
    }

    /// <summary>
    /// Gets a valid Drive access token, refreshing it when it expires within five minutes.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The access token. Callers must not log or expose it.</returns>
    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        await _tokenRefreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var token = await _vault.GetTokenAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Google Drive is not authorized. Connect Google Drive before starting a translation.");
            if (token.ExpiresAtUtc <= DateTimeOffset.UtcNow.AddMinutes(5))
            {
                token = await RefreshAccessTokenAsync(token, cancellationToken).ConfigureAwait(false);
            }

            var grantedScopes = token.GrantedScope.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!grantedScopes.Contains(DriveFileScope, StringComparer.Ordinal))
            {
                throw new InvalidOperationException("Google Drive authorization is missing the required drive.file scope. Reconnect Google Drive.");
            }

            if (string.IsNullOrWhiteSpace(token.AccessToken) || token.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                throw new InvalidOperationException("Google Drive did not provide a valid access token.");
            }

            return token.AccessToken;
        }
        finally
        {
            _tokenRefreshGate.Release();
        }
    }

    /// <summary>
    /// Refreshes the Drive access token if it expires within five minutes.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task RefreshAccessTokenIfNeededAsync(CancellationToken cancellationToken)
    {
        await _tokenRefreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var token = await _vault.GetTokenAsync(cancellationToken).ConfigureAwait(false);
            if (token is not null && token.ExpiresAtUtc <= DateTimeOffset.UtcNow.AddMinutes(5))
            {
                _ = await RefreshAccessTokenAsync(token, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _tokenRefreshGate.Release();
        }
    }

    private async Task<GoogleOAuthToken> RefreshAccessTokenAsync(GoogleOAuthToken token, CancellationToken cancellationToken)
    {
        var credentials = await _vault.GetCredentialsAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Google OAuth credentials are missing; reconnect Google Drive.");
        using var content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["client_id"] = credentials.ClientId,
                ["client_secret"] = credentials.ClientSecret,
                ["refresh_token"] = token.RefreshToken,
                ["grant_type"] = "refresh_token"
            });
        using var response = await _httpClientFactory.CreateClient(nameof(GoogleDriveOAuthService))
            .PostAsync(TokenEndpoint, content, cancellationToken)
            .ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var refreshed = DeserializeResponse<TokenResponse>(body, response.IsSuccessStatusCode, "Google access token refresh failed");
        if (string.IsNullOrWhiteSpace(refreshed.AccessToken) || refreshed.ExpiresIn <= 0)
        {
            throw new InvalidOperationException("Google returned an invalid access token refresh response.");
        }

        var refreshedToken = new GoogleOAuthToken(
            refreshed.AccessToken,
            string.IsNullOrWhiteSpace(refreshed.RefreshToken) ? token.RefreshToken : refreshed.RefreshToken,
            DateTimeOffset.UtcNow.AddSeconds(refreshed.ExpiresIn),
            string.IsNullOrWhiteSpace(refreshed.Scope) ? token.GrantedScope : refreshed.Scope);
        await _vault.SaveTokenAsync(refreshedToken, cancellationToken).ConfigureAwait(false);
        return refreshedToken;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopPollingAsync().ConfigureAwait(false);
        _startGate.Dispose();
        _tokenRefreshGate.Dispose();
    }

    private async Task StopPollingAsync()
    {
        CancellationTokenSource? pollingCancellation;
        Task? pollingTask;
        lock (_statusLock)
        {
            pollingCancellation = _pollingCancellation;
            pollingTask = _pollingTask;
            _pollingCancellation = null;
        }

        if (pollingCancellation is not null)
        {
            await pollingCancellation.CancelAsync().ConfigureAwait(false);
            if (pollingTask is not null)
            {
                await pollingTask.ConfigureAwait(false);
            }

            pollingCancellation.Dispose();
        }
    }

    private async Task PollForAuthorizationAsync(GoogleOAuthCredentials credentials, DeviceCodeResponse deviceCode, CancellationToken cancellationToken)
    {
        try
        {
            var interval = deviceCode.Interval;
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(interval), cancellationToken).ConfigureAwait(false);
                using var content = new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["client_id"] = credentials.ClientId,
                        ["client_secret"] = credentials.ClientSecret,
                        ["device_code"] = deviceCode.DeviceCode,
                        ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code"
                    });
                using var response = await _httpClientFactory.CreateClient(nameof(GoogleDriveOAuthService))
                    .PostAsync(TokenEndpoint, content, cancellationToken)
                    .ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                using var document = JsonDocument.Parse(body);
                if (response.IsSuccessStatusCode)
                {
                    var tokenResponse = document.RootElement.Deserialize<TokenResponse>()
                        ?? throw new InvalidOperationException("Google returned an empty authorization token response.");
                    var grantedScopes = tokenResponse.Scope?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
                    if (!grantedScopes.Contains(DriveFileScope, StringComparer.Ordinal))
                    {
                        throw new InvalidOperationException("Google authorization did not grant the required Drive file access.");
                    }

                    if (string.IsNullOrWhiteSpace(tokenResponse.AccessToken)
                        || string.IsNullOrWhiteSpace(tokenResponse.RefreshToken)
                        || tokenResponse.ExpiresIn <= 0)
                    {
                        throw new InvalidOperationException("Google returned an incomplete authorization token response.");
                    }

                    await _vault.SaveTokenAsync(
                            new GoogleOAuthToken(
                                tokenResponse.AccessToken,
                                tokenResponse.RefreshToken,
                                DateTimeOffset.UtcNow.AddSeconds(tokenResponse.ExpiresIn),
                                string.Join(' ', grantedScopes)),
                            cancellationToken)
                        .ConfigureAwait(false);
                    SetStatus(new GoogleDeviceAuthorizationStatus(true, true, false, null, null, "Google Drive подключён."));
                    return;
                }

                var error = ReadError(document.RootElement);
                switch (error)
                {
                    case "authorization_pending":
                        continue;
                    case "slow_down":
                        interval = checked(interval + 5);
                        continue;
                    case "access_denied":
                        SetStatus(new GoogleDeviceAuthorizationStatus(true, false, false, null, null, "Доступ к Google Drive отклонён."));
                        return;
                    case "expired_token":
                        SetStatus(new GoogleDeviceAuthorizationStatus(true, false, false, null, null, "Код авторизации истёк. Запустите подключение повторно."));
                        return;
                    default:
                        throw new InvalidOperationException($"Google Device Flow failed: {error ?? $"HTTP {(int)response.StatusCode}"}.");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStatus(new GoogleDeviceAuthorizationStatus(true, false, false, null, null, "Ожидание авторизации завершено."));
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Google Device Flow authorization failed.");
            SetStatus(new GoogleDeviceAuthorizationStatus(true, false, false, null, null, exception.Message));
        }
    }

    private void SetStatus(GoogleDeviceAuthorizationStatus status)
    {
        lock (_statusLock)
        {
            _status = status;
        }
    }

    private static T DeserializeResponse<T>(string body, bool success, string operation)
        where T : class
    {
        using var document = JsonDocument.Parse(body);
        if (!success)
        {
            var error = ReadError(document.RootElement) ?? "unknown error";
            throw new InvalidOperationException($"{operation}: {error}.");
        }

        return document.RootElement.Deserialize<T>() ?? throw new InvalidOperationException($"{operation}: Google returned an empty response.");
    }

    private static string? ReadError(JsonElement root)
    {
        return root.TryGetProperty("error", out var error)
            ? error.ValueKind == JsonValueKind.String ? error.GetString() : error.ToString()
            : null;
    }

    private sealed record DeviceCodeResponse(
        [property: JsonPropertyName("device_code")] string DeviceCode,
        [property: JsonPropertyName("user_code")] string UserCode,
        [property: JsonPropertyName("verification_url")] string VerificationUrl,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("interval")] int Interval);

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("scope")] string? Scope);
}
