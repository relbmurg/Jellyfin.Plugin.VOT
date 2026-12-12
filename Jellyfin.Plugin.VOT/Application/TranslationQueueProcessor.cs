using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VOT.Application;

/// <summary>
/// Claims translation jobs and runs them through the translation handler.
/// </summary>
public sealed class TranslationQueueProcessor : ITranslationQueueProcessor
{
    private readonly ITranslationJobStore _jobStore;
    private readonly ITranslationJobHandler _jobHandler;
    private readonly ILogger<TranslationQueueProcessor> _logger;
    private readonly Lock _activeJobsLock = new();
    private readonly Dictionary<Guid, CancellationTokenSource> _activeJobs = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationQueueProcessor"/> class.
    /// </summary>
    /// <param name="jobStore">The persistent translation job store.</param>
    /// <param name="jobHandler">The handler that performs the translation.</param>
    /// <param name="logger">The logger.</param>
    public TranslationQueueProcessor(
        ITranslationJobStore jobStore,
        ITranslationJobHandler jobHandler,
        ILogger<TranslationQueueProcessor> logger)
    {
        _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));
        _jobHandler = jobHandler ?? throw new ArgumentNullException(nameof(jobHandler));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<TranslationJob?> ProcessNextAsync(CancellationToken cancellationToken)
    {
        var job = await _jobStore.TryClaimNextAsync(cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return null;
        }

        _logger.LogInformation("Translation job {JobId} claimed for item {ItemId}; processing started.", job.Id, job.ItemId);

        var jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_activeJobsLock)
        {
            if (!_activeJobs.TryAdd(job.Id, jobCancellation))
            {
                jobCancellation.Dispose();
                throw new InvalidOperationException($"Translation job {job.Id} is already being processed.");
            }
        }

        try
        {
            var currentJob = await GetRequiredJobAsync(job.Id, CancellationToken.None).ConfigureAwait(false);
            if (currentJob.State != TranslationJobState.Processing)
            {
                return currentJob;
            }

            if (jobCancellation.IsCancellationRequested)
            {
                _logger.LogInformation("Translation job {JobId} cancellation requested; marking it cancelled.", job.Id);
                await _jobStore.TryUpdateAsync(
                    currentJob with { State = TranslationJobState.Cancelled },
                    TranslationJobState.Processing,
                    CancellationToken.None).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();
                return await GetRequiredJobAsync(job.Id, CancellationToken.None).ConfigureAwait(false);
            }

            try
            {
                await _jobHandler.ExecuteAsync(currentJob, jobCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (jobCancellation.IsCancellationRequested)
            {
                _logger.LogInformation("Translation job {JobId} cancelled during execution.", job.Id);
                await _jobStore.TryUpdateAsync(
                    currentJob with { State = TranslationJobState.Cancelled },
                    TranslationJobState.Processing,
                    CancellationToken.None).ConfigureAwait(false);

                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                return await GetRequiredJobAsync(job.Id, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Translation job {JobId} failed.", job.Id);
                var failedJob = currentJob with { State = TranslationJobState.Failed };
                if (await _jobStore.TryUpdateAsync(failedJob, TranslationJobState.Processing, CancellationToken.None).ConfigureAwait(false))
                {
                    return failedJob;
                }

                return await GetRequiredJobAsync(job.Id, CancellationToken.None).ConfigureAwait(false);
            }

            var completedJob = currentJob with { State = TranslationJobState.Completed };
            if (await _jobStore.TryUpdateAsync(completedJob, TranslationJobState.Processing, CancellationToken.None).ConfigureAwait(false))
            {
                _logger.LogInformation("Translation job {JobId} completed successfully.", job.Id);
                return completedJob;
            }

            return await GetRequiredJobAsync(job.Id, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            lock (_activeJobsLock)
            {
                _activeJobs.Remove(job.Id);
                jobCancellation.Dispose();
            }
        }
    }

    /// <inheritdoc />
    public async Task CancelAsync(Guid jobId, CancellationToken cancellationToken)
    {
        while (true)
        {
            var job = await _jobStore.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (job is null)
            {
                throw new KeyNotFoundException($"Translation job {jobId} was not found.");
            }

            if (job.State is TranslationJobState.Completed or TranslationJobState.Failed or TranslationJobState.Cancelled)
            {
                return;
            }

            var updated = await _jobStore.TryUpdateAsync(
                job with { State = TranslationJobState.Cancelled },
                job.State,
                cancellationToken).ConfigureAwait(false);
            if (!updated)
            {
                continue;
            }

            _logger.LogInformation("Translation job {JobId} cancelled and set to {State}.", jobId, TranslationJobState.Cancelled);

            if (job.State == TranslationJobState.Processing)
            {
                lock (_activeJobsLock)
                {
                    if (_activeJobs.TryGetValue(jobId, out var jobCancellation))
                    {
                        jobCancellation.Cancel();
                    }
                }
            }

            return;
        }
    }

    private async Task<TranslationJob> GetRequiredJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        return await _jobStore.GetAsync(jobId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Translation job {jobId} disappeared from the store.");
    }
}
