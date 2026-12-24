using System;

namespace Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;

/// <summary>
/// A Google OAuth token set.
/// </summary>
/// <param name="AccessToken">The short-lived access token.</param>
/// <param name="RefreshToken">The long-lived refresh token.</param>
/// <param name="ExpiresAtUtc">The access token expiration time in UTC.</param>
/// <param name="GrantedScope">The space-delimited set of granted scopes.</param>
public sealed record GoogleOAuthToken(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAtUtc, string GrantedScope);
