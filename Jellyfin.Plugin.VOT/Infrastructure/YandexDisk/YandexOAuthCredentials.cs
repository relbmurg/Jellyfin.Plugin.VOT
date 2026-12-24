namespace Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;

/// <summary>
/// Yandex OAuth application credentials.
/// </summary>
/// <param name="ClientId">The OAuth application identifier.</param>
/// <param name="ClientSecret">The OAuth application secret.</param>
public sealed record YandexOAuthCredentials(string ClientId, string ClientSecret);
