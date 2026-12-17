using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Domain.Jobs;

namespace Jellyfin.Plugin.VOT.Contracts;

/// <summary>
/// Coordinates translation jobs for media library items.
/// </summary>
public interface ITranslationCoordinator
{
    /// <summary>
    /// Adds a translation request to the job queue.
    /// </summary>
    /// <param name="request">The translation request.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The queued translation job.</returns>
    Task<TranslationJob> EnqueueAsync(TranslationRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Gets queued, processing, and completed translation jobs.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>Active and successfully completed jobs.</returns>
    Task<IReadOnlyList<TranslationJob>> GetCurrentJobsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Gets all translation jobs, including failed and cancelled jobs.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>All translation jobs.</returns>
    Task<IReadOnlyList<TranslationJob>> GetAllJobsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Gets translation jobs for a media library item.
    /// </summary>
    /// <param name="itemId">The identifier of the media library item.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The translation jobs for the item.</returns>
    Task<IReadOnlyList<TranslationJob>> GetJobsAsync(Guid itemId, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a failed translation job with a new queued attempt.
    /// </summary>
    /// <param name="jobId">The identifier of the failed job.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The new queued attempt.</returns>
    Task<TranslationJob> RetryAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets a translation job by its identifier.
    /// </summary>
    /// <param name="jobId">The identifier of the job.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The job, or <see langword="null"/> if it does not exist.</returns>
    Task<TranslationJob?> GetJobAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>
    /// Cancels a translation job.
    /// </summary>
    /// <param name="jobId">The identifier of the job to cancel.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    Task CancelAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a failed, cancelled, or completed translation job.
    /// </summary>
    /// <param name="jobId">The identifier of the job to remove.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    Task RemoveAsync(Guid jobId, CancellationToken cancellationToken);
}
