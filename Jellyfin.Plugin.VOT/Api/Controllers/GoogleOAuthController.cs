using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Api.Contracts;
using Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.VOT.Api.Controllers;

/// <summary>
/// Provides administrator-only endpoints for Google Drive authorization.
/// </summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("VOT/Google")]
public sealed class GoogleOAuthController : ControllerBase
{
    private readonly GoogleDriveOAuthService _oauthService;

    /// <summary>
    /// Initializes a new instance of the <see cref="GoogleOAuthController"/> class.
    /// </summary>
    /// <param name="oauthService">The Google OAuth service.</param>
    public GoogleOAuthController(GoogleDriveOAuthService oauthService)
    {
        _oauthService = oauthService ?? throw new ArgumentNullException(nameof(oauthService));
    }

    /// <summary>
    /// Gets Google Drive connection status without returning credentials or tokens.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The connection status.</returns>
    [HttpGet("Status")]
    public Task<GoogleDeviceAuthorizationStatus> GetStatus(CancellationToken cancellationToken)
    {
        return _oauthService.GetStatusAsync(cancellationToken);
    }

    /// <summary>
    /// Saves Google OAuth client credentials encrypted at rest.
    /// </summary>
    /// <param name="request">The Google OAuth client credentials.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>No content on success.</returns>
    [HttpPost("Credentials")]
    public async Task<IActionResult> SaveCredentials([FromBody] SaveGoogleOAuthCredentialsRequest request, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return BadRequest(new { message = "Request body cannot be null." });
        }

        await _oauthService.SaveCredentialsAsync(new GoogleOAuthCredentials(request.ClientId, request.ClientSecret), cancellationToken)
            .ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>
    /// Starts Google Device Flow authorization.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The verification URL and user code.</returns>
    [HttpPost("DeviceAuthorization")]
    public async Task<IActionResult> StartDeviceAuthorization(CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _oauthService.StartDeviceAuthorizationAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (InvalidOperationException exception)
        {
            return Conflict(new { message = exception.Message });
        }
    }
}
