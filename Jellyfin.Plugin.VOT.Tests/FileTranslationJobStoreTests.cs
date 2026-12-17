using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using Jellyfin.Plugin.VOT.Infrastructure.Persistence;
using MediaBrowser.Common.Configuration;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class FileTranslationJobStoreTests
{
    [Test]
    public async Task AddOrGetActiveAsync_ConcurrentRequestsPersistOnlyOneActiveJob()
    {
        var configurationPath = CreateTemporaryConfigurationPath();
        try
        {
            using var store = CreateStore(configurationPath);
            var itemId = Guid.NewGuid();
            var firstJob = CreateJob(itemId);
            var secondJob = CreateJob(itemId);

            var results = await Task.WhenAll(
                store.AddOrGetActiveAsync(firstJob, CancellationToken.None),
                store.AddOrGetActiveAsync(secondJob, CancellationToken.None));
            var storedJobs = await store.GetByItemIdAsync(itemId, CancellationToken.None);

            await Assert.That(storedJobs.Count).IsEqualTo(1);
            await Assert.That(results[0].Id).IsEqualTo(results[1].Id);
            await Assert.That(storedJobs[0].Id).IsEqualTo(results[0].Id);
        }
        finally
        {
            DeleteTemporaryConfigurationPath(configurationPath);
        }
    }

    [Test]
    public async Task TryRemoveAsync_RemovesOnlyTerminalJobs()
    {
        var configurationPath = CreateTemporaryConfigurationPath();
        try
        {
            using var store = CreateStore(configurationPath);
            var itemId = Guid.NewGuid();
            var failed = CreateJob(itemId) with { State = TranslationJobState.Failed };
            var cancelled = CreateJob(itemId) with { State = TranslationJobState.Cancelled };
            var completed = CreateJob(itemId) with { State = TranslationJobState.Completed };
            var queued = CreateJob(itemId);
            await store.AddAsync(failed, CancellationToken.None);
            await store.AddAsync(cancelled, CancellationToken.None);
            await store.AddAsync(completed, CancellationToken.None);
            await store.AddAsync(queued, CancellationToken.None);

            await Assert.That(await store.TryRemoveAsync(failed.Id, CancellationToken.None)).IsTrue();
            await Assert.That(await store.TryRemoveAsync(cancelled.Id, CancellationToken.None)).IsTrue();
            await Assert.That(await store.TryRemoveAsync(completed.Id, CancellationToken.None)).IsTrue();
            await Assert.That(await store.TryRemoveAsync(queued.Id, CancellationToken.None)).IsFalse();

            await Assert.That(await store.GetAsync(failed.Id, CancellationToken.None)).IsNull();
            await Assert.That(await store.GetAsync(cancelled.Id, CancellationToken.None)).IsNull();
            await Assert.That(await store.GetAsync(completed.Id, CancellationToken.None)).IsNull();
            await Assert.That((await store.GetAsync(queued.Id, CancellationToken.None))?.State).IsEqualTo(TranslationJobState.Queued);
        }
        finally
        {
            DeleteTemporaryConfigurationPath(configurationPath);
        }
    }

    [Test]
    public async Task GetAsync_RecoversProcessingJobToQueuedAfterRestart()
    {
        var configurationPath = CreateTemporaryConfigurationPath();
        try
        {
            var itemId = Guid.NewGuid();
            var processingJob = CreateJob(itemId) with { State = TranslationJobState.Processing };
            var storeDirectory = Path.Combine(configurationPath, "Jellyfin.Plugin.VOT");
            Directory.CreateDirectory(storeDirectory);
            var storePath = Path.Combine(storeDirectory, "translation-jobs.json");
            await File.WriteAllTextAsync(storePath, JsonSerializer.Serialize(new[] { processingJob }));

            using var store = CreateStore(configurationPath);
            var recoveredJob = await store.GetAsync(processingJob.Id, CancellationToken.None);

            await Assert.That(recoveredJob?.State).IsEqualTo(TranslationJobState.Queued);
            await Assert.That((await store.GetByItemIdAsync(itemId, CancellationToken.None)).Count).IsEqualTo(1);
        }
        finally
        {
            DeleteTemporaryConfigurationPath(configurationPath);
        }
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

    private static TranslationJob CreateJob(Guid itemId)
    {
        return new TranslationJob(
            Guid.NewGuid(),
            new TranslationRequest(itemId, "en", "ru", TranslationTrigger.LibraryAdded),
            TranslationJobState.Queued);
    }
}
