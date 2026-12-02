namespace Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;

/// <summary>
/// Describes the current Google Device Flow authorization state.
/// </summary>
/// <param name="IsConfigured">Whether OAuth client credentials are configured.</param>
/// <param name="IsAuthorized">Whether a refresh token is stored.</param>
/// <param name="IsPending">Whether device authorization is in progress.</param>
/// <param name="UserCode">The one-time code to enter on Google's verification page.</param>
/// <param name="VerificationUrl">The URL where the user enters the one-time code.</param>
/// <param name="Message">A user-facing authorization status message.</param>
public sealed record GoogleDeviceAuthorizationStatus(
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
