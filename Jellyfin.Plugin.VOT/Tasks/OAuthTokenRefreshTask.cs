using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;
using Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.VOT.Tasks;

/// <summary>
/// Refreshes Google Drive and Yandex Disk OAuth tokens when needed.
/// </summary>
public sealed class OAuthTokenRefreshTask : IScheduledTask
{
    private readonly GoogleDriveOAuthService _googleOAuthService;
    private readonly YandexDiskOAuthService _yandexOAuthService;

    /// <summary>
    /// Initializes a new instance of the <see cref="OAuthTokenRefreshTask"/> class.
    /// </summary>
    /// <param name="googleOAuthService">The Google Drive OAuth service.</param>
    /// <param name="yandexOAuthService">The Yandex Disk OAuth service.</param>
    public OAuthTokenRefreshTask(
        GoogleDriveOAuthService googleOAuthService,
        YandexDiskOAuthService yandexOAuthService)
    {
        _googleOAuthService = googleOAuthService ?? throw new ArgumentNullException(nameof(googleOAuthService));
        _yandexOAuthService = yandexOAuthService ?? throw new ArgumentNullException(nameof(yandexOAuthService));
    }

    /// <inheritdoc />
    public string Name => "Обновление OAuth-токенов VOT";

    /// <inheritdoc />
    public string Key => "Jellyfin.Plugin.VOT.OAuthTokenRefresh";

    /// <inheritdoc />
    public string Description => "Проверяет и при необходимости обновляет токены Google Drive и Яндекс.Диска для плагина VOT.";

    /// <inheritdoc />
    public string Category => "VOT";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var googleRefreshTask = _googleOAuthService.RefreshAccessTokenIfNeededAsync(cancellationToken);
        var yandexRefreshTask = _yandexOAuthService.RefreshAccessTokenIfNeededAsync(cancellationToken);

        try
        {
            await Task.WhenAll(googleRefreshTask, yandexRefreshTask).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            var exceptions = new List<Exception>();
            AddExceptions(googleRefreshTask, exceptions);
            AddExceptions(yandexRefreshTask, exceptions);
            throw new AggregateException("One or more cloud OAuth tokens could not be refreshed.", exceptions);
        }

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

    private static void AddExceptions(Task task, ICollection<Exception> exceptions)
    {
        if (task.Exception is { } aggregateException)
        {
            foreach (var exception in aggregateException.Flatten().InnerExceptions)
            {
                exceptions.Add(exception);
            }
        }
    }
}
