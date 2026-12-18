using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;

/// <summary>
/// Yandex OAuth client credentials submitted by an administrator.
/// </summary>
/// <param name="ClientId">The OAuth application identifier.</param>
/// <param name="ClientSecret">The OAuth application secret.</param>
public sealed record YandexOAuthCredentialsRequest(
    [Required] string ClientId,
    [Required] string ClientSecret);
