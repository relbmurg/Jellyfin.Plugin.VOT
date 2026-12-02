using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Domain.Jobs;

namespace Jellyfin.Plugin.VOT.Contracts;

/// <summary>
/// Claims and processes translation jobs from the queue.
/// </summary>
public interface ITranslationQueueProcessor
{
    /// <summary>
    /// Claims the next queued job and processes it.
    /// </summary>
    /// <remarks>
    /// Implementations must claim jobs atomically, update their state while processing,
    /// and leave the job in a terminal state when processing finishes. Cancellation must
    /// be observed and reflected in the job state.
    /// </remarks>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The processed job, or <see langword="null"/> when the queue is empty.</returns>
    Task<TranslationJob?> ProcessNextAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Cancels a queued or currently processing translation job.
    /// </summary>
    /// <param name="jobId">The identifier of the job to cancel.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    Task CancelAsync(Guid jobId, CancellationToken cancellationToken);
}
