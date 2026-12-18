using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.VOT.Api.Controllers;

/// <summary>
/// Provides administrator-only endpoints for Yandex Disk authorization.
/// </summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("VOT/YandexDisk")]
public sealed class YandexDiskOAuthController : ControllerBase
{
    private readonly YandexDiskOAuthService _oauthService;

    /// <summary>
    /// Initializes a new instance of the <see cref="YandexDiskOAuthController"/> class.
    /// </summary>
    /// <param name="oauthService">The Yandex OAuth service.</param>
    public YandexDiskOAuthController(YandexDiskOAuthService oauthService)
    {
        _oauthService = oauthService ?? throw new ArgumentNullException(nameof(oauthService));
    }

    /// <summary>
    /// Gets Yandex Disk connection status without returning credentials or tokens.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The connection status.</returns>
    [HttpGet("Status")]
    public Task<YandexDeviceAuthorizationStatus> GetStatus(CancellationToken cancellationToken)
    {
        return _oauthService.GetStatusAsync(cancellationToken);
    }

    /// <summary>
    /// Saves Yandex OAuth client credentials encrypted at rest.
    /// </summary>
    /// <param name="request">The Yandex OAuth client credentials.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>No content on success.</returns>
    [HttpPost("Credentials")]
    public async Task<IActionResult> SaveCredentials([FromBody] YandexOAuthCredentialsRequest request, CancellationToken cancellationToken)
    {
        await _oauthService.SaveCredentialsAsync(new YandexOAuthCredentials(request.ClientId, request.ClientSecret), cancellationToken)
            .ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>
    /// Starts Yandex Device Flow authorization.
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
