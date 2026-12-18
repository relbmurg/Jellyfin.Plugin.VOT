namespace Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;

/// <summary>
/// Describes the current Yandex Device Flow authorization state.
/// </summary>
/// <param name="IsConfigured">Whether OAuth client credentials are configured.</param>
/// <param name="IsAuthorized">Whether a token is stored.</param>
/// <param name="IsPending">Whether device authorization is in progress.</param>
/// <param name="UserCode">The one-time code to enter on Yandex's verification page.</param>
/// <param name="VerificationUrl">The URL where the one-time code is entered.</param>
/// <param name="Message">A user-facing authorization status message.</param>
public sealed record YandexDeviceAuthorizationStatus(
    bool IsConfigured,
    bool IsAuthorized,
    bool IsPending,
    string? UserCode,
    string? VerificationUrl,
    string? Message)
{
    /// <summary>
    /// Gets the configured OAuth client identifier, which is not a secret.
    /// </summary>
    public string? ClientId { get; init; }
}
