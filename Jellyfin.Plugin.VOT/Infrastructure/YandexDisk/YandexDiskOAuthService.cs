using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;

/// <summary>
/// Implements Yandex OAuth Device Flow and refreshes Disk access tokens.
/// </summary>
public sealed class YandexDiskOAuthService : IAsyncDisposable
{
    private const string DeviceCodeEndpoint = "https://oauth.yandex.com/device/code";
    private const string TokenEndpoint = "https://oauth.yandex.com/token";
    private static readonly TimeSpan AccessTokenRefreshMargin = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaximumTokenRefreshAge = TimeSpan.FromDays(90);

    private readonly string[] _allowedHosts = ["oauth.yandex.com", "oauth.yandex.ru", "ya.ru"];
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly YandexOAuthVault _vault;
    private readonly ILogger<YandexDiskOAuthService> _logger;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly SemaphoreSlim _tokenRefreshGate = new(1, 1);
    private readonly Lock _statusLock = new();
    private YandexDeviceAuthorizationStatus _status = new(false, false, false, null, null, null);
    private Task? _pollingTask;
    private CancellationTokenSource? _pollingCancellation;

    /// <summary>
    /// Initializes a new instance of the <see cref="YandexDiskOAuthService"/> class.
    /// </summary>
    /// <param name="httpClientFactory">The HTTP client factory.</param>
    /// <param name="vault">Encrypted storage for Yandex credentials and tokens.</param>
    /// <param name="logger">The logger.</param>
    public YandexDiskOAuthService(
        IHttpClientFactory httpClientFactory,
        YandexOAuthVault vault,
        ILogger<YandexDiskOAuthService> logger)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Saves Yandex OAuth client credentials encrypted at rest.
    /// </summary>
    /// <param name="credentials">The OAuth client credentials.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task SaveCredentialsAsync(YandexOAuthCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        if (string.IsNullOrWhiteSpace(credentials.ClientId) || string.IsNullOrWhiteSpace(credentials.ClientSecret))
        {
            throw new ArgumentException("Both Yandex OAuth client ID and client secret are required.", nameof(credentials));
        }

        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopPollingAsync().ConfigureAwait(false);
            var recovered = await _vault.SaveCredentialsAsync(
                    new YandexOAuthCredentials(credentials.ClientId.Trim(), credentials.ClientSecret.Trim()),
                    cancellationToken)
                .ConfigureAwait(false);
            if (recovered)
            {
                SetStatus(new YandexDeviceAuthorizationStatus(
                    true,
                    false,
                    false,
                    null,
                    null,
                    "Не удалось расшифровать сохранённые данные OAuth. Проверьте постоянное хранилище ключей Jellyfin и подключите Яндекс.Диск заново."));
                return;
            }

            var token = await _vault.GetTokenAsync(cancellationToken).ConfigureAwait(false);
            SetStatus(new YandexDeviceAuthorizationStatus(true, token is not null, false, null, null, "Данные OAuth сохранены."));
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>
    /// Starts Yandex Device Flow and returns the user code and verification URL.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The initial authorization status.</returns>
    public async Task<YandexDeviceAuthorizationStatus> StartDeviceAuthorizationAsync(CancellationToken cancellationToken)
    {
        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_statusLock)
            {
                if (_pollingTask is { IsCompleted: false })
                {
                    throw new InvalidOperationException("Yandex Device Flow authorization is already in progress.");
                }
            }

            var credentials = await _vault.GetCredentialsAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Configure Yandex OAuth client credentials before connecting Yandex Disk.");
            using var content = new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["client_id"] = credentials.ClientId,
                    ["device_id"] = GetDeviceId(),
                    ["device_name"] = "Jellyfin VOT"
                });
            using var response = await _httpClientFactory.CreateClient(nameof(YandexDiskOAuthService))
                .PostAsync(DeviceCodeEndpoint, content, cancellationToken)
                .ConfigureAwait(false);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var deviceCode = DeserializeResponse<DeviceCodeResponse>(responseBody, response.IsSuccessStatusCode, "Yandex device authorization request failed");
            if (string.IsNullOrWhiteSpace(deviceCode.DeviceCode)
                || string.IsNullOrWhiteSpace(deviceCode.UserCode)
                || !Uri.TryCreate(deviceCode.VerificationUrl, UriKind.Absolute, out var verificationUri)
                || verificationUri.Scheme != Uri.UriSchemeHttps
                || !_allowedHosts.Contains(verificationUri.Host, StringComparer.OrdinalIgnoreCase)
                || deviceCode.ExpiresIn <= 0
                || deviceCode.Interval <= 0)
            {
                throw new InvalidOperationException("Yandex returned an invalid device authorization response.");
            }

            var existingToken = await _vault.GetTokenAsync(cancellationToken).ConfigureAwait(false);
            var nextStatus = new YandexDeviceAuthorizationStatus(
                true,
                existingToken is not null,
                true,
                deviceCode.UserCode,
                deviceCode.VerificationUrl,
                "Откройте страницу Яндекса и введите код для подтверждения доступа.");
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
    public async Task<YandexDeviceAuthorizationStatus> GetStatusAsync(CancellationToken cancellationToken)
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
            _logger.LogWarning(exception, "The Yandex OAuth store cannot be decrypted with the current Jellyfin Data Protection key ring.");
            lock (_statusLock)
            {
                _status = new YandexDeviceAuthorizationStatus(
                    false,
                    false,
                    false,
                    null,
                    null,
                    "Сохранённые данные OAuth недоступны: проверьте хранилище ключей Jellyfin, затем заново сохраните OAuth Client ID и Client Secret.");
                return _status;
            }
        }
    }

    /// <summary>
    /// Gets a valid Disk access token, refreshing it near expiration or after three months.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The access token. Callers must not log or expose it.</returns>
    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        await _tokenRefreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var token = await _vault.GetTokenAsync(cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Yandex Disk is not authorized. Connect Yandex Disk before starting a translation.");
            if (ShouldRefreshToken(token, DateTimeOffset.UtcNow))
            {
                token = await RefreshAccessTokenAsync(token, cancellationToken).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(token.AccessToken) || token.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                throw new InvalidOperationException("Yandex did not provide a valid access token.");
            }

            return token.AccessToken;
        }
        finally
        {
            _tokenRefreshGate.Release();
        }
    }

    /// <summary>
    /// Refreshes the saved token if it is close to expiration or has not been refreshed for three months.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task RefreshAccessTokenIfNeededAsync(CancellationToken cancellationToken)
    {
        await _tokenRefreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var token = await _vault.GetTokenAsync(cancellationToken).ConfigureAwait(false);
            if (token is not null && ShouldRefreshToken(token, DateTimeOffset.UtcNow))
            {
                _ = await RefreshAccessTokenAsync(token, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _tokenRefreshGate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopPollingAsync().ConfigureAwait(false);
        _startGate.Dispose();
        _tokenRefreshGate.Dispose();
    }

    private async Task<YandexOAuthToken> RefreshAccessTokenAsync(YandexOAuthToken token, CancellationToken cancellationToken)
    {
        var credentials = await _vault.GetCredentialsAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Yandex OAuth credentials are missing; reconnect Yandex Disk.");
        using var content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["client_id"] = credentials.ClientId,
                ["client_secret"] = credentials.ClientSecret,
                ["refresh_token"] = token.RefreshToken,
                ["grant_type"] = "refresh_token"
            });
        using var response = await _httpClientFactory.CreateClient(nameof(YandexDiskOAuthService))
            .PostAsync(TokenEndpoint, content, cancellationToken)
            .ConfigureAwait(false);
        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var refreshed = DeserializeResponse<TokenResponse>(responseBody, response.IsSuccessStatusCode, "Yandex access token refresh failed");
        if (string.IsNullOrWhiteSpace(refreshed.AccessToken) || refreshed.ExpiresIn <= 0)
        {
            throw new InvalidOperationException("Yandex returned an invalid access token refresh response.");
        }

        var refreshedToken = new YandexOAuthToken(
            refreshed.AccessToken,
            string.IsNullOrWhiteSpace(refreshed.RefreshToken) ? token.RefreshToken : refreshed.RefreshToken,
            DateTimeOffset.UtcNow.AddSeconds(refreshed.ExpiresIn))
        {
            LastRefreshedAtUtc = DateTimeOffset.UtcNow
        };
        await _vault.SaveTokenAsync(refreshedToken, cancellationToken).ConfigureAwait(false);
        return refreshedToken;
    }

    private static bool ShouldRefreshToken(YandexOAuthToken token, DateTimeOffset now)
    {
        return token.ExpiresAtUtc <= now.Add(AccessTokenRefreshMargin)
            || token.LastRefreshedAtUtc <= now.Subtract(MaximumTokenRefreshAge);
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

    private async Task PollForAuthorizationAsync(YandexOAuthCredentials credentials, DeviceCodeResponse deviceCode, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(deviceCode.Interval), cancellationToken).ConfigureAwait(false);
                using var content = new FormUrlEncodedContent(
                    new Dictionary<string, string>
                    {
                        ["client_id"] = credentials.ClientId,
                        ["client_secret"] = credentials.ClientSecret,
                        ["code"] = deviceCode.DeviceCode,
                        ["grant_type"] = "device_code"
                    });
                using var response = await _httpClientFactory.CreateClient(nameof(YandexDiskOAuthService))
                    .PostAsync(TokenEndpoint, content, cancellationToken)
                    .ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var document = JsonDocument.Parse(body);
                if (response.IsSuccessStatusCode)
                {
                    var tokenResponse = document.RootElement.Deserialize<TokenResponse>()
                        ?? throw new InvalidOperationException("Yandex returned an empty authorization token response.");
                    if (string.IsNullOrWhiteSpace(tokenResponse.AccessToken)
                        || string.IsNullOrWhiteSpace(tokenResponse.RefreshToken)
                        || tokenResponse.ExpiresIn <= 0)
                    {
                        throw new InvalidOperationException("Yandex returned an incomplete authorization token response.");
                    }

                    await _vault.SaveTokenAsync(
                            new YandexOAuthToken(
                                tokenResponse.AccessToken,
                                tokenResponse.RefreshToken,
                                DateTimeOffset.UtcNow.AddSeconds(tokenResponse.ExpiresIn)),
                            cancellationToken)
                        .ConfigureAwait(false);
                    SetStatus(new YandexDeviceAuthorizationStatus(true, true, false, null, null, "Яндекс.Диск подключён."));
                    return;
                }

                var error = ReadError(document.RootElement);
                switch (error)
                {
                    case "authorization_pending":
                        continue;
                    case "access_denied":
                        SetStatus(new YandexDeviceAuthorizationStatus(true, false, false, null, null, "Доступ к Яндекс.Диску отклонён."));
                        return;
                    case "expired_token":
                    case "invalid_grant":
                        SetStatus(new YandexDeviceAuthorizationStatus(true, false, false, null, null, "Код авторизации истёк. Запустите подключение повторно."));
                        return;
                    default:
                        throw new InvalidOperationException($"Yandex Device Flow failed: {error ?? $"HTTP {(int)response.StatusCode}"}.");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStatus(new YandexDeviceAuthorizationStatus(true, false, false, null, null, "Ожидание авторизации завершено."));
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Yandex Device Flow authorization failed.");
            SetStatus(new YandexDeviceAuthorizationStatus(true, false, false, null, null, exception.Message));
        }
    }

    private void SetStatus(YandexDeviceAuthorizationStatus status)
    {
        lock (_statusLock)
        {
            _status = status;
        }
    }

    private static string GetDeviceId()
    {
        var machineName = new string(Environment.MachineName
            .Where(character => char.IsAsciiLetterOrDigit(character) || (character is '-' or '_'))
            .Take(35)
            .ToArray());
        return "jellyfin-vot-" + (string.IsNullOrEmpty(machineName) ? "server" : machineName);
    }

    private static T DeserializeResponse<T>(string body, bool success, string operation)
        where T : class
    {
        using var document = JsonDocument.Parse(body);
        if (!success)
        {
            var error = ReadError(document.RootElement) ?? "unknown error";
            var description = document.RootElement.TryGetProperty("error_description", out var descriptionElement)
                ? descriptionElement.GetString()
                : null;
            throw new InvalidOperationException($"{operation}: {description ?? error}.");
        }

        return document.RootElement.Deserialize<T>() ?? throw new InvalidOperationException($"{operation}: Yandex returned an empty response.");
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
        [property: JsonPropertyName("expires_in")] long ExpiresIn);
}
