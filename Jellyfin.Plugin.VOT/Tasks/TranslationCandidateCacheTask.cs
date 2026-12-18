using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Application;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.VOT.Tasks;

/// <summary>
/// Refreshes the cached translation candidate snapshot.
/// </summary>
public sealed class TranslationCandidateCacheTask : IScheduledTask
{
    private readonly TranslationCandidateCache _candidateCache;

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationCandidateCacheTask"/> class.
    /// </summary>
    /// <param name="candidateCache">Maintains the cached candidate snapshot.</param>
    public TranslationCandidateCacheTask(TranslationCandidateCache candidateCache)
    {
        _candidateCache = candidateCache ?? throw new ArgumentNullException(nameof(candidateCache));
    }

    /// <inheritdoc />
    public string Name => "Обновление кэша кандидатов VOT";

    /// <inheritdoc />
    public string Key => "Jellyfin.Plugin.VOT.TranslationCandidateCache";

    /// <inheritdoc />
    public string Description => "Обновляет список кандидатов на перевод для страницы управления VOT.";

    /// <inheritdoc />
    public string Category => "VOT";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var configuration = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
        await _candidateCache.RefreshAsync(configuration, cancellationToken).ConfigureAwait(false);
        progress.Report(100);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.StartupTrigger
            },
            new TaskTriggerInfo
            {
                Type = TaskTriggerInfoType.IntervalTrigger,
                IntervalTicks = TimeSpan.FromHours(1).Ticks,
                MaxRuntimeTicks = TimeSpan.FromHours(1).Ticks
            }
        ];
    }
}
