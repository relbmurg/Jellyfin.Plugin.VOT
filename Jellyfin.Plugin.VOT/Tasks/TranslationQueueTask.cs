using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.VOT.Tasks;

/// <summary>
/// Processes the next queued translation job.
/// </summary>
public sealed class TranslationQueueTask : IScheduledTask
{
    private readonly ITranslationQueueProcessor _queueProcessor;

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationQueueTask"/> class.
    /// </summary>
    /// <param name="queueProcessor">Processes translation jobs.</param>
    public TranslationQueueTask(ITranslationQueueProcessor queueProcessor)
    {
        _queueProcessor = queueProcessor ?? throw new ArgumentNullException(nameof(queueProcessor));
    }

    /// <inheritdoc />
    public string Name => "Обработка очереди переводов VOT";

    /// <inheritdoc />
    public string Key => "Jellyfin.Plugin.VOT.TranslationQueue";

    /// <inheritdoc />
    public string Description => "Обрабатывает ожидающие задания перевода плагина VOT.";

    /// <inheritdoc />
    public string Category => "VOT";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        await _queueProcessor.ProcessNextAsync(cancellationToken).ConfigureAwait(false);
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
                IntervalTicks = TimeSpan.FromMinutes(1).Ticks,
                MaxRuntimeTicks = TimeSpan.FromHours(24).Ticks
            }
        ];
    }
}
