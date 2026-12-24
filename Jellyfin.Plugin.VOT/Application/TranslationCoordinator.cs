using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;

namespace Jellyfin.Plugin.VOT.Application;

/// <summary>
/// Coordinates requests and job state changes for media translations.
/// </summary>
public sealed class TranslationCoordinator : ITranslationCoordinator
{
    private readonly ITranslationJobStore _jobStore;
    private readonly ITranslationQueueProcessor _queueProcessor;
    private readonly ITranslationJobPrecondition _jobPrecondition;

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationCoordinator"/> class.
    /// </summary>
    /// <param name="jobStore">The persistent translation job store.</param>
    /// <param name="queueProcessor">The translation queue processor.</param>
    /// <param name="jobPrecondition">Validates current requirements for queueing and processing jobs.</param>
    public TranslationCoordinator(
        ITranslationJobStore jobStore,
        ITranslationQueueProcessor queueProcessor,
        ITranslationJobPrecondition jobPrecondition)
    {
        _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));
        _queueProcessor = queueProcessor ?? throw new ArgumentNullException(nameof(queueProcessor));
        _jobPrecondition = jobPrecondition ?? throw new ArgumentNullException(nameof(jobPrecondition));
    }

    /// <inheritdoc />
    public async Task<TranslationJob> EnqueueAsync(TranslationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.ItemId == Guid.Empty)
        {
            throw new ArgumentException("A media item identifier is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.SourceLanguage))
        {
            throw new ArgumentException("A source language is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.TargetLanguage))
        {
            throw new ArgumentException("A target language is required.", nameof(request));
        }

        if (request.OriginalAudioVolumeDuringTranslationPercent is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "The original-audio volume percentage must be between 0 and 100.");
        }

        if (!Enum.IsDefined(request.Trigger))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "The translation trigger is not supported.");
        }

        await _jobPrecondition.EnsureCanProcessAsync(request.ItemId, cancellationToken).ConfigureAwait(false);
        var job = new TranslationJob(Guid.NewGuid(), request, TranslationJobState.Queued);
        return await _jobStore.AddOrGetActiveAsync(job, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TranslationJob>> GetCurrentJobsAsync(CancellationToken cancellationToken)
    {
        var jobs = await _jobStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
        return jobs
            .Where(job => job.State is TranslationJobState.Queued or TranslationJobState.Processing or TranslationJobState.Completed)
            .ToArray();
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TranslationJob>> GetAllJobsAsync(CancellationToken cancellationToken)
    {
        return _jobStore.GetAllAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TranslationJob>> GetJobsAsync(Guid itemId, CancellationToken cancellationToken)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("A media item identifier is required.", nameof(itemId));
        }

        return _jobStore.GetByItemIdAsync(itemId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<TranslationJob> RetryAsync(Guid jobId, CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
        {
            throw new ArgumentException("A job identifier is required.", nameof(jobId));
        }

        var failedJob = await _jobStore.GetAsync(jobId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Translation job {jobId} was not found.");
        if (failedJob.State != TranslationJobState.Failed)
        {
            throw new InvalidOperationException($"Translation job {jobId} is not failed and cannot be retried.");
        }

        await _jobPrecondition.EnsureCanProcessAsync(failedJob.ItemId, cancellationToken).ConfigureAwait(false);
        var retry = new TranslationJob(Guid.NewGuid(), failedJob.Request with { Trigger = TranslationTrigger.UserRequested }, TranslationJobState.Queued);
        if (!await _jobStore.TryReplaceFailedWithQueuedAsync(jobId, retry, cancellationToken).ConfigureAwait(false))
        {
            var currentJobs = await _jobStore.GetByItemIdAsync(failedJob.ItemId, cancellationToken).ConfigureAwait(false);
            if (currentJobs.Any(job => job.State is TranslationJobState.Queued or TranslationJobState.Processing))
            {
                throw new InvalidOperationException($"An active translation job already exists for item {failedJob.ItemId}.");
            }

            throw new InvalidOperationException($"Translation job {jobId} changed state and cannot be retried.");
        }

        return retry;
    }

    /// <inheritdoc />
    public Task<TranslationJob?> GetJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
        {
            throw new ArgumentException("A job identifier is required.", nameof(jobId));
        }

        return _jobStore.GetAsync(jobId, cancellationToken);
    }

    /// <inheritdoc />
    public Task CancelAsync(Guid jobId, CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
        {
            throw new ArgumentException("A job identifier is required.", nameof(jobId));
        }

        return _queueProcessor.CancelAsync(jobId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task RemoveAsync(Guid jobId, CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
        {
            throw new ArgumentException("A job identifier is required.", nameof(jobId));
        }

        var job = await _jobStore.GetAsync(jobId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Translation job {jobId} was not found.");
        if (job.State is not (TranslationJobState.Failed or TranslationJobState.Cancelled or TranslationJobState.Completed))
        {
            throw new InvalidOperationException($"Translation job {jobId} is active and cannot be removed.");
        }

        if (!await _jobStore.TryRemoveAsync(jobId, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"Translation job {jobId} changed state and cannot be removed.");
        }
    }
}
