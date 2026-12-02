using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.VOT.Tasks;

/// <summary>
/// Refreshes Google Drive access tokens before they expire.
/// </summary>
public sealed class GoogleAccessTokenRefreshTask : IScheduledTask
{
    private readonly GoogleDriveOAuthService _oauthService;

    /// <summary>
    /// Initializes a new instance of the <see cref="GoogleAccessTokenRefreshTask"/> class.
    /// </summary>
    /// <param name="oauthService">The Google OAuth service.</param>
    public GoogleAccessTokenRefreshTask(GoogleDriveOAuthService oauthService)
    {
        _oauthService = oauthService ?? throw new ArgumentNullException(nameof(oauthService));
    }

    /// <inheritdoc />
    public string Name => "Обновление токена Google Drive VOT";

    /// <inheritdoc />
    public string Key => "Jellyfin.Plugin.VOT.GoogleAccessTokenRefresh";

    /// <inheritdoc />
    public string Description => "Обновляет токен Google Drive для фоновой работы плагина VOT.";

    /// <inheritdoc />
    public string Category => "VOT";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        await _oauthService.RefreshAccessTokenIfNeededAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(100);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromMinutes(30).Ticks,
                MaxRuntimeTicks = TimeSpan.FromMinutes(2).Ticks
            }
        ];
    }
}
