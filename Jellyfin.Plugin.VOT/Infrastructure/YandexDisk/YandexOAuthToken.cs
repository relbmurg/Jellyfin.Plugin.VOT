using System;

namespace Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;

/// <summary>
/// A Yandex OAuth token set.
/// </summary>
/// <param name="AccessToken">The access token.</param>
/// <param name="RefreshToken">The refresh token.</param>
/// <param name="ExpiresAtUtc">The access-token expiration time.</param>
public sealed record YandexOAuthToken(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAtUtc)
{
    /// <summary>
    /// Gets the time the token was last refreshed. Older stored tokens default to their load time.
    /// </summary>
    public DateTimeOffset LastRefreshedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}
