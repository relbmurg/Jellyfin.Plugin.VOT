using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.VOT.Application;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VOT.Tasks;

/// <summary>
/// Scans the Jellyfin catalog and queues eligible untranslated videos in enabled directories.
/// </summary>
public sealed class LibraryTranslationScanTask : IScheduledTask
{
    private static readonly BaseItemKind[] VideoItemKinds =
    [
        BaseItemKind.Movie,
        BaseItemKind.Episode,
        //BaseItemKind.MusicVideo,
        BaseItemKind.Video
    ];

    private readonly ILibraryManager _libraryManager;
    private readonly AutomaticTranslationEnqueuer _automaticTranslationEnqueuer;
    private readonly ILogger<LibraryTranslationScanTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryTranslationScanTask"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides access to all items in the Jellyfin catalog.</param>
    /// <param name="automaticTranslationEnqueuer">Applies the shared automatic enqueue eligibility rules.</param>
    /// <param name="logger">The logger.</param>
    public LibraryTranslationScanTask(
        ILibraryManager libraryManager,
        AutomaticTranslationEnqueuer automaticTranslationEnqueuer,
        ILogger<LibraryTranslationScanTask> logger)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
        _automaticTranslationEnqueuer = automaticTranslationEnqueuer ?? throw new ArgumentNullException(nameof(automaticTranslationEnqueuer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string Name => "Сканирование медиатеки и перевод VOT";

    /// <inheritdoc />
    public string Key => "Jellyfin.Plugin.VOT.LibraryTranslationScan";

    /// <inheritdoc />
    public string Description => "Находит непереведённые видео в разрешённых каталогах и добавляет их в очередь VOT.";

    /// <inheritdoc />
    public string Category => "VOT";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var configuration = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
        if (!configuration.AutomaticallyScanLibrary)
        {
            _logger.LogInformation("Library translation scan skipped because automatic scanning is disabled.");
            progress.Report(100);
            return;
        }

        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = VideoItemKinds
        }).OfType<Video>().ToArray();
        _logger.LogInformation("Library translation scan found {VideoCount} videos to check.", items.Length);

        for (var index = 0; index < items.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _automaticTranslationEnqueuer.EnqueueIfEligibleAsync(
                    items[index].Id,
                    TranslationTrigger.LibraryScan,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Unable to check library video {ItemId} during the translation scan.", items[index].Id);
            }

            progress.Report((index + 1d) * 100d / items.Length);
        }

        if (items.Length == 0)
        {
            progress.Report(100);
        }

        _logger.LogInformation("Library translation scan completed for {VideoCount} videos.", items.Length);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromHours(24).Ticks,
                MaxRuntimeTicks = TimeSpan.FromHours(24).Ticks
            }
        ];
    }
}
