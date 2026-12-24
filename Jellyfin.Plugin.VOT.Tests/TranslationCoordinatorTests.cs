using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Application;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using Jellyfin.Plugin.VOT.Infrastructure.Persistence;
using MediaBrowser.Common.Configuration;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class TranslationCoordinatorTests
{
    [Test]
    public async Task GetCurrentJobsAsync_ReturnsQueuedProcessingAndCompletedJobsOnly()
    {
        var configurationPath = CreateTemporaryConfigurationPath();
        try
        {
            using var store = CreateStore(configurationPath);
            var queued = CreateJob(TranslationJobState.Queued);
            var processing = CreateJob(TranslationJobState.Processing);
            var failed = CreateJob(TranslationJobState.Failed);
            var cancelled = CreateJob(TranslationJobState.Cancelled);
            var completed = CreateJob(TranslationJobState.Completed);
            await store.AddAsync(queued, CancellationToken.None);
            await store.AddAsync(processing, CancellationToken.None);
            await store.AddAsync(failed, CancellationToken.None);
            await store.AddAsync(cancelled, CancellationToken.None);
            await store.AddAsync(completed, CancellationToken.None);
            var coordinator = CreateCoordinator(store);

            var jobs = await coordinator.GetCurrentJobsAsync(CancellationToken.None);
            var allJobs = await coordinator.GetAllJobsAsync(CancellationToken.None);

            await Assert.That(jobs.Select(job => job.Id).ToArray()).IsEquivalentTo([queued.Id, processing.Id, completed.Id]);
            await Assert.That(allJobs.Select(job => job.Id).ToArray()).IsEquivalentTo([queued.Id, processing.Id, failed.Id, cancelled.Id, completed.Id]);
        }
        finally
        {
            DeleteTemporaryConfigurationPath(configurationPath);
        }
    }

    [Test]
    public async Task RetryAsync_ReplacesFailedJobWithNewQueuedAttempt()
    {
        var configurationPath = CreateTemporaryConfigurationPath();
        try
        {
            using var store = CreateStore(configurationPath);
            var failed = CreateJob(TranslationJobState.Failed);
            await store.AddAsync(failed, CancellationToken.None);
            var coordinator = CreateCoordinator(store);

            var retry = await coordinator.RetryAsync(failed.Id, CancellationToken.None);
            var jobs = await store.GetByItemIdAsync(failed.ItemId, CancellationToken.None);

            await Assert.That(retry.Id).IsNotEqualTo(failed.Id);
            await Assert.That(retry.State).IsEqualTo(TranslationJobState.Queued);
            await Assert.That(retry.Request.Trigger).IsEqualTo(TranslationTrigger.UserRequested);
            await Assert.That(await store.GetAsync(failed.Id, CancellationToken.None)).IsNull();
            await Assert.That(jobs.Count).IsEqualTo(1);
            await Assert.That(jobs.Single().Id).IsEqualTo(retry.Id);
            await Assert.That(jobs.Single().State).IsEqualTo(TranslationJobState.Queued);
        }
        finally
        {
            DeleteTemporaryConfigurationPath(configurationPath);
        }
    }

    [Test]
    public async Task EnqueueAsync_RejectsRequestWhenCurrentPreconditionsFail()
    {
        var configurationPath = CreateTemporaryConfigurationPath();
        try
        {
            using var store = CreateStore(configurationPath);
            var precondition = Substitute.For<ITranslationJobPrecondition>();
            precondition.EnsureCanProcessAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException(new InvalidOperationException("Google Drive is not authorized.")));
            var coordinator = new TranslationCoordinator(store, Substitute.For<ITranslationQueueProcessor>(), precondition);
            var request = new TranslationRequest(Guid.NewGuid(), "en", "ru", TranslationTrigger.UserRequested);

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await coordinator.EnqueueAsync(request, CancellationToken.None));
            await Assert.That(await store.GetAllAsync(CancellationToken.None)).Count().IsEqualTo(0);
        }
        finally
        {
            DeleteTemporaryConfigurationPath(configurationPath);
        }
    }

    [Test]
    public async Task RemoveAsync_RemovesFailedAndCompletedJobsAndRejectsQueuedJob()
    {
        var configurationPath = CreateTemporaryConfigurationPath();
        try
        {
            using var store = CreateStore(configurationPath);
            var failed = CreateJob(TranslationJobState.Failed);
            var completed = CreateJob(TranslationJobState.Completed);
            var queued = CreateJob(TranslationJobState.Queued);
            await store.AddAsync(failed, CancellationToken.None);
            await store.AddAsync(completed, CancellationToken.None);
            await store.AddAsync(queued, CancellationToken.None);
            var coordinator = CreateCoordinator(store);

            await coordinator.RemoveAsync(failed.Id, CancellationToken.None);
            await coordinator.RemoveAsync(completed.Id, CancellationToken.None);
            await Assert.That(await store.GetAsync(failed.Id, CancellationToken.None)).IsNull();
            await Assert.That(await store.GetAsync(completed.Id, CancellationToken.None)).IsNull();
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await coordinator.RemoveAsync(queued.Id, CancellationToken.None));
        }
        finally
        {
            DeleteTemporaryConfigurationPath(configurationPath);
        }
    }

    [Test]
    public async Task RetryAsync_RejectsRetryWhenAnotherAttemptIsActive()
    {
        var configurationPath = CreateTemporaryConfigurationPath();
        try
        {
            using var store = CreateStore(configurationPath);
            var failed = CreateJob(TranslationJobState.Failed);
            var active = CreateJob(TranslationJobState.Queued) with { Request = failed.Request };
            await store.AddAsync(failed, CancellationToken.None);
            await store.AddAsync(active, CancellationToken.None);
            var coordinator = CreateCoordinator(store);

            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await coordinator.RetryAsync(failed.Id, CancellationToken.None));
            await Assert.That(await store.GetAsync(failed.Id, CancellationToken.None)).IsNotNull();
        }
        finally
        {
            DeleteTemporaryConfigurationPath(configurationPath);
        }
    }

    private static TranslationCoordinator CreateCoordinator(ITranslationJobStore store)
    {
        var precondition = Substitute.For<ITranslationJobPrecondition>();
        precondition.EnsureCanProcessAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        return new TranslationCoordinator(store, Substitute.For<ITranslationQueueProcessor>(), precondition);
    }

    private static FileTranslationJobStore CreateStore(string configurationPath)
    {
        var applicationPaths = Substitute.For<IApplicationPaths>();
        applicationPaths.PluginConfigurationsPath.Returns(configurationPath);
        return new FileTranslationJobStore(applicationPaths);
    }

    private static string CreateTemporaryConfigurationPath()
    {
        return Path.Combine(Path.GetTempPath(), $"jellyfin-vot-tests-{Guid.NewGuid():N}");
    }

    private static void DeleteTemporaryConfigurationPath(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static TranslationJob CreateJob(TranslationJobState state)
    {
        return new TranslationJob(
            Guid.NewGuid(),
            new TranslationRequest(Guid.NewGuid(), "en", "ru", TranslationTrigger.LibraryAdded),
            state);
    }
}
