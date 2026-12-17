using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Domain.Jobs;

namespace Jellyfin.Plugin.VOT.Contracts;

/// <summary>
/// Persists translation jobs and provides atomic access to the translation queue.
/// </summary>
public interface ITranslationJobStore
{
    /// <summary>
    /// Adds a translation job to the store.
    /// </summary>
    /// <param name="job">The job to add.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    Task AddAsync(TranslationJob job, CancellationToken cancellationToken);

    /// <summary>
    /// Adds a job unless an active job already exists for the same media item.
    /// </summary>
    /// <param name="job">The job to add.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The existing active job, or the newly added job.</returns>
    Task<TranslationJob> AddOrGetActiveAsync(TranslationJob job, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically replaces a failed job with a queued retry, unless the failed job changed state or another attempt is active.
    /// </summary>
    /// <param name="failedJobId">The identifier of the failed job to replace.</param>
    /// <param name="queuedJob">The new queued attempt.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns><see langword="true"/> if the failed job was replaced; otherwise, <see langword="false"/>.</returns>
    Task<bool> TryReplaceFailedWithQueuedAsync(Guid failedJobId, TranslationJob queuedJob, CancellationToken cancellationToken);

    /// <summary>
    /// Gets all translation jobs.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>All translation jobs.</returns>
    Task<IReadOnlyList<TranslationJob>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Gets a translation job by its identifier.
    /// </summary>
    /// <param name="jobId">The identifier of the job.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The job, or <see langword="null"/> if it does not exist.</returns>
    Task<TranslationJob?> GetAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets all translation jobs for a media library item.
    /// </summary>
    /// <param name="itemId">The identifier of the media library item.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The jobs for the item.</returns>
    Task<IReadOnlyList<TranslationJob>> GetByItemIdAsync(Guid itemId, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically claims the next queued job and changes its state to <see cref="TranslationJobState.Processing"/>.
    /// </summary>
    /// <remarks>
    /// Implementations must ensure that concurrent callers cannot claim the same job.
    /// </remarks>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The claimed job, or <see langword="null"/> if there are no queued jobs.</returns>
    Task<TranslationJob?> TryClaimNextAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Updates a translation job only if it is still in the expected state.
    /// </summary>
    /// <remarks>
    /// Implementations must perform the state check and update atomically so concurrent
    /// cancellation and processing cannot overwrite each other's result.
    /// </remarks>
    /// <param name="job">The job with updated data.</param>
    /// <param name="expectedState">The state the stored job must currently have.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns><see langword="true"/> if the job was updated; otherwise, <see langword="false"/>.</returns>
    Task<bool> TryUpdateAsync(TranslationJob job, TranslationJobState expectedState, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a failed, cancelled, or completed translation job atomically.
    /// </summary>
    /// <param name="jobId">The identifier of the job to remove.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns><see langword="true"/> if the job was removed; otherwise, <see langword="false"/>.</returns>
    Task<bool> TryRemoveAsync(Guid jobId, CancellationToken cancellationToken);
}
