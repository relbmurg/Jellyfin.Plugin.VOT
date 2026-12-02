using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Plugin.VOT.Api.Contracts;

/// <summary>
/// Google OAuth client credentials submitted by an administrator.
/// </summary>
/// <param name="ClientId">The OAuth client identifier.</param>
/// <param name="ClientSecret">The OAuth client secret.</param>
public sealed record SaveGoogleOAuthCredentialsRequest(
    [property: Required] string ClientId,
    [property: Required] string ClientSecret);
