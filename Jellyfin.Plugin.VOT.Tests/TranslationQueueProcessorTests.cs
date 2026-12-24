using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Application;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class TranslationQueueProcessorTests
{
    [Test]
    public async Task ProcessNextAsync_MarksSuccessfulJobCompleted()
    {
        var store = new InMemoryTranslationJobStore();
        var job = CreateJob(TranslationJobState.Queued);
        await store.AddAsync(job, CancellationToken.None);
        var handler = new FakeJobHandler();
        var processor = CreateProcessor(store, handler);

        var result = await processor.ProcessNextAsync(CancellationToken.None);

        await Assert.That(result?.Id).IsEqualTo(job.Id);
        await Assert.That(result?.State).IsEqualTo(TranslationJobState.Completed);
        await Assert.That(handler.ExecutedJobId).IsEqualTo(job.Id);
        await Assert.That((await store.GetAsync(job.Id, CancellationToken.None))?.State).IsEqualTo(TranslationJobState.Completed);
    }

    [Test]
    public async Task ProcessNextAsync_MarksFailedJobFailed()
    {
        var store = new InMemoryTranslationJobStore();
        var job = CreateJob(TranslationJobState.Queued);
        await store.AddAsync(job, CancellationToken.None);
        var processor = CreateProcessor(store, new FakeJobHandler(new InvalidOperationException("translation failed")));

        var result = await processor.ProcessNextAsync(CancellationToken.None);

        await Assert.That(result?.State).IsEqualTo(TranslationJobState.Failed);
        await Assert.That((await store.GetAsync(job.Id, CancellationToken.None))?.State).IsEqualTo(TranslationJobState.Failed);
    }

    [Test]
    public async Task CancelAsync_MarksQueuedJobCancelled()
    {
        var store = new InMemoryTranslationJobStore();
        var job = CreateJob(TranslationJobState.Queued);
        await store.AddAsync(job, CancellationToken.None);
        var processor = CreateProcessor(store, new FakeJobHandler());

        await processor.CancelAsync(job.Id, CancellationToken.None);

        await Assert.That((await store.GetAsync(job.Id, CancellationToken.None))?.State).IsEqualTo(TranslationJobState.Cancelled);
        await Assert.That(await processor.ProcessNextAsync(CancellationToken.None)).IsNull();
    }

    private static TranslationQueueProcessor CreateProcessor(ITranslationJobStore store, FakeJobHandler handler)
    {
        return new TranslationQueueProcessor(store, handler, NullLogger<TranslationQueueProcessor>.Instance);
    }

    private static TranslationJob CreateJob(TranslationJobState state)
    {
        return new TranslationJob(
            Guid.NewGuid(),
            new TranslationRequest(Guid.NewGuid(), "en", "ru", TranslationTrigger.UserRequested),
            state);
    }

    private sealed class FakeJobHandler(Exception? failure = null) : ITranslationJobHandler
    {
        public Guid? ExecutedJobId { get; private set; }

        public Task ExecuteAsync(TranslationJob job, CancellationToken cancellationToken)
        {
            ExecutedJobId = job.Id;
            return failure is null ? Task.CompletedTask : Task.FromException(failure);
        }
    }

    private sealed class InMemoryTranslationJobStore : ITranslationJobStore
    {
        private readonly List<TranslationJob> _jobs = [];

        public Task AddAsync(TranslationJob job, CancellationToken cancellationToken)
        {
            _jobs.Add(job);
            return Task.CompletedTask;
        }

        public Task<TranslationJob> AddOrGetActiveAsync(TranslationJob job, CancellationToken cancellationToken)
        {
            var activeJob = _jobs.FirstOrDefault(existingJob => existingJob.ItemId == job.ItemId
                && existingJob.State is TranslationJobState.Queued or TranslationJobState.Processing);
            if (activeJob is not null)
            {
                return Task.FromResult(activeJob);
            }

            _jobs.Add(job);
            return Task.FromResult(job);
        }

        public Task<bool> TryReplaceFailedWithQueuedAsync(Guid failedJobId, TranslationJob queuedJob, CancellationToken cancellationToken)
        {
            var failedIndex = _jobs.FindIndex(job => job.Id == failedJobId && job.State == TranslationJobState.Failed);
            if (failedIndex < 0
                || _jobs[failedIndex].ItemId != queuedJob.ItemId
                || _jobs.Any(job => job.ItemId == queuedJob.ItemId
                    && job.Id != failedJobId
                    && job.State is TranslationJobState.Queued or TranslationJobState.Processing)
                || _jobs.Any(job => job.Id == queuedJob.Id))
            {
                return Task.FromResult(false);
            }

            _jobs.RemoveAt(failedIndex);
            _jobs.Add(queuedJob);
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<TranslationJob>> GetAllAsync(CancellationToken cancellationToken)
        {
            IReadOnlyList<TranslationJob> jobs = _jobs.ToArray();
            return Task.FromResult(jobs);
        }

        public Task<TranslationJob?> GetAsync(Guid jobId, CancellationToken cancellationToken)
        {
            return Task.FromResult(_jobs.FirstOrDefault(job => job.Id == jobId));
        }

        public Task<IReadOnlyList<TranslationJob>> GetByItemIdAsync(Guid itemId, CancellationToken cancellationToken)
        {
            IReadOnlyList<TranslationJob> jobs = _jobs.Where(job => job.ItemId == itemId).ToArray();
            return Task.FromResult(jobs);
        }

        public Task<TranslationJob?> TryClaimNextAsync(CancellationToken cancellationToken)
        {
            var index = _jobs.FindIndex(job => job.State == TranslationJobState.Queued);
            if (index < 0)
            {
                return Task.FromResult<TranslationJob?>(null);
            }

            _jobs[index] = _jobs[index] with { State = TranslationJobState.Processing };
            return Task.FromResult<TranslationJob?>(_jobs[index]);
        }

        public Task<bool> TryUpdateAsync(TranslationJob job, TranslationJobState expectedState, CancellationToken cancellationToken)
        {
            var index = _jobs.FindIndex(existingJob => existingJob.Id == job.Id && existingJob.State == expectedState);
            if (index < 0)
            {
                return Task.FromResult(false);
            }

            _jobs[index] = job;
            return Task.FromResult(true);
        }

        public Task<bool> TryRemoveAsync(Guid jobId, CancellationToken cancellationToken)
        {
            var index = _jobs.FindIndex(job => job.Id == jobId);
            if (index < 0 || _jobs[index].State is not (TranslationJobState.Failed or TranslationJobState.Cancelled))
            {
                return Task.FromResult(false);
            }

            _jobs.RemoveAt(index);
            return Task.FromResult(true);
        }
    }
}
