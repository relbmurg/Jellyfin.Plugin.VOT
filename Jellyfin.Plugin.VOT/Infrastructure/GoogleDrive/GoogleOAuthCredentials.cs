namespace Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;

/// <summary>
/// Google OAuth client credentials supplied by the server administrator.
/// </summary>
/// <param name="ClientId">The OAuth client identifier.</param>
/// <param name="ClientSecret">The OAuth client secret.</param>
public sealed record GoogleOAuthCredentials(string ClientId, string ClientSecret);
