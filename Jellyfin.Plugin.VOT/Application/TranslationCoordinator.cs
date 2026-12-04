using System;
using System.Collections.Generic;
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

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationCoordinator"/> class.
    /// </summary>
    /// <param name="jobStore">The persistent translation job store.</param>
    /// <param name="queueProcessor">The translation queue processor.</param>
    public TranslationCoordinator(ITranslationJobStore jobStore, ITranslationQueueProcessor queueProcessor)
    {
        _jobStore = jobStore ?? throw new ArgumentNullException(nameof(jobStore));
        _queueProcessor = queueProcessor ?? throw new ArgumentNullException(nameof(queueProcessor));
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

        if (!Enum.IsDefined(request.Trigger))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "The translation trigger is not supported.");
        }

        var job = new TranslationJob(Guid.NewGuid(), request, TranslationJobState.Queued);
        await _jobStore.AddAsync(job, cancellationToken).ConfigureAwait(false);
        return job;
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
}
