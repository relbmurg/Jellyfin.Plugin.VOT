using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Application;
using Jellyfin.Plugin.VOT.Configuration;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using Jellyfin.Plugin.VOT.Domain.Media;
using Jellyfin.Plugin.VOT.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class TranslationCandidateQueryTests
{
    [Test]
    public async Task GetCandidatesAsync_SeparatesMoviesAndEpisodesAndAppliesSearchLibraryAndPaging()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vot-candidates-{Guid.NewGuid():N}");
        var movie = CreateMovie(Path.Combine(root, "Zulu.mkv"), "Zulu");
        var firstEpisode = CreateEpisode(Path.Combine(root, "Episode-2.mkv"), "Episode 2", "Series", 1, 2);
        var secondEpisode = CreateEpisode(Path.Combine(root, "Episode-1.mkv"), "Episode 1", "Series", 1, 1);
        var (query, mediaSource, coordinator, configuration) = CreateQuery(root, movie, firstEpisode, secondEpisode);
        SetTracks(mediaSource, movie.Id, new MediaAudioTrack(0, "en", true));
        SetTracks(mediaSource, firstEpisode.Id, new MediaAudioTrack(0, "en", true));
        SetTracks(mediaSource, secondEpisode.Id, new MediaAudioTrack(0, "en", true));

        var moviePage = await query.GetCandidatesAsync("Movie", null, null, 1, 10, configuration, CancellationToken.None);
        var episodePage = await query.GetCandidatesAsync("Episode", null, "Series", 1, 1, configuration, CancellationToken.None);
        var combinedPage = await query.GetCandidatesAsync("All", null, null, 1, 2, configuration, CancellationToken.None);
        var combinedLastPage = await query.GetCandidatesAsync("All", null, null, 2, 2, configuration, CancellationToken.None);

        await Assert.That(moviePage.Items.Select(candidate => candidate.Name).ToArray()).IsEquivalentTo(["Zulu"]);
        await Assert.That(episodePage.TotalCount).IsEqualTo(2);
        await Assert.That(episodePage.Items.Single().EpisodeNumber).IsEqualTo(1);
        await Assert.That(moviePage.Items.Single().SourceLanguage).IsEqualTo("en");
        await Assert.That(combinedPage.TotalCount).IsEqualTo(3);
        await Assert.That(combinedPage.Items.Select(candidate => candidate.MediaType).ToArray()).IsEquivalentTo(["Movie", "Episode"]);
        await Assert.That(combinedLastPage.Items.Single().EpisodeNumber).IsEqualTo(2);
        await Assert.That(coordinator.ReceivedCalls().Count()).IsEqualTo(4);
    }

    [Test]
    public async Task GetCandidatesAsync_FiltersOutItemsOutsideEnabledDirectoryAndOtherLibraries()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vot-candidates-{Guid.NewGuid():N}");
        var allowedMovie = CreateMovie(Path.Combine(root, "Allowed.mkv"), "Allowed");
        var outsideMovie = CreateMovie(Path.Combine(root + "-sibling", "Outside.mkv"), "Outside");
        var (query, mediaSource, _, configuration) = CreateQuery(root, allowedMovie, outsideMovie);
        SetTracks(mediaSource, allowedMovie.Id, new MediaAudioTrack(0, "en", true));

        var allLibraries = await query.GetCandidatesAsync("Movie", null, null, 1, 10, configuration, CancellationToken.None);
        var otherLibrary = await query.GetCandidatesAsync("Movie", "not-the-configured-library", null, 1, 10, configuration, CancellationToken.None);

        await Assert.That(allLibraries.Items.Select(candidate => candidate.Name).ToArray()).IsEquivalentTo(["Allowed"]);
        await Assert.That(otherLibrary.TotalCount).IsEqualTo(0);
    }

    [Test]
    public async Task GetCandidatesAsync_RetrievesVirtualFoldersOnceForCatalog()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vot-candidates-{Guid.NewGuid():N}");
        var firstMovie = CreateMovie(Path.Combine(root, "First.mkv"), "First");
        var secondMovie = CreateMovie(Path.Combine(root, "Second.mkv"), "Second");
        var libraryId = Guid.NewGuid().ToString();
        var folder = new VirtualFolderInfo
        {
            ItemId = libraryId,
            Name = "Movies",
            Locations = [root],
            CollectionType = CollectionTypeOptions.movies
        };
        var libraryManager = Substitute.For<ILibraryManager>();
        libraryManager.GetVirtualFolders().Returns([folder]);
        libraryManager.GetItemList(Arg.Any<InternalItemsQuery>()).Returns([firstMovie, secondMovie]);
        var mediaSource = Substitute.For<ITranslationMediaSource>();
        mediaSource.GetAudioTracksAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<MediaAudioTrack>>([new MediaAudioTrack(0, "en", true)]));
        var coordinator = Substitute.For<ITranslationCoordinator>();
        coordinator.GetAllJobsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TranslationJob>>([]));
        var configuration = new PluginConfiguration
        {
            SourceLanguage = "auto",
            LibraryScopes = [new LibraryTranslationScope { LibraryId = libraryId, AllowedDirectories = [root] }]
        };
        var query = new TranslationCandidateQuery(
            libraryManager,
            mediaSource,
            coordinator,
            Substitute.For<ILogger<TranslationCandidateQuery>>());

        var result = await query.GetCandidatesAsync("Movie", null, null, 1, 10, configuration, CancellationToken.None);

        await Assert.That(result.TotalCount).IsEqualTo(2);
        await Assert.That(libraryManager.ReceivedCalls()
            .Count(call => call.GetMethodInfo().Name == nameof(ILibraryManager.GetVirtualFolders))).IsEqualTo(1);
        await Assert.That(libraryManager.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ILibraryManager.GetItemList))
            .Select(call => (InternalItemsQuery)call.GetArguments()[0]!)
            .Single()
            .AncestorIds).IsEquivalentTo([Guid.Parse(libraryId)]);
    }

    [Test]
    public async Task GetCandidatesAsync_SkipsCatalogQueryWhenNoLibraryIsEnabled()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vot-candidates-{Guid.NewGuid():N}");
        var movie = CreateMovie(Path.Combine(root, "Movie.mkv"), "Movie");
        var (query, _, _, configuration) = CreateQuery(root, movie);
        configuration.LibraryScopes.Clear();

        var result = await query.GetCandidatesAsync("All", null, null, 1, 10, configuration, CancellationToken.None);

        await Assert.That(result.TotalCount).IsEqualTo(0);
        await Assert.That(result.Items).IsEmpty();
    }

    [Test]
    public async Task GetCandidatesAsync_ReportsFailedJobState()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vot-candidates-{Guid.NewGuid():N}");
        var movie = CreateMovie(Path.Combine(root, "Movie.mkv"), "Movie");
        var (query, mediaSource, coordinator, configuration) = CreateQuery(root, movie);
        SetTracks(mediaSource, movie.Id, new MediaAudioTrack(0, "en", true));
        var failed = new TranslationJob(
            Guid.NewGuid(),
            new TranslationRequest(movie.Id, "en", "ru", TranslationTrigger.UserRequested),
            TranslationJobState.Failed);
        coordinator.GetAllJobsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TranslationJob>>([failed]));

        var result = await query.GetCandidatesAsync("Movie", null, null, 1, 10, configuration, CancellationToken.None);

        await Assert.That(result.Items.Single().State).IsEqualTo("Failed");
        await Assert.That(result.Items.Single().JobId).IsEqualTo(failed.Id);
    }

    [Test]
    public async Task GetCandidatesAsync_SkipsRussianAudioButRetainsJobStateAndAutomaticSelectedLanguage()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vot-candidates-{Guid.NewGuid():N}");
        var movie = CreateMovie(Path.Combine(root, "Movie.mkv"), "Movie");
        var (query, mediaSource, coordinator, configuration) = CreateQuery(root, movie);
        SetTracks(mediaSource, movie.Id, new MediaAudioTrack(0, "de", false), new MediaAudioTrack(1, "fr", true), new MediaAudioTrack(2, "ru", false));
        var cancelled = new TranslationJob(
            Guid.NewGuid(),
            new TranslationRequest(movie.Id, "auto", "ru", TranslationTrigger.UserRequested),
            TranslationJobState.Cancelled);
        coordinator.GetAllJobsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TranslationJob>>([cancelled]));

        var result = await query.GetCandidatesAsync("Movie", null, null, 1, 10, configuration, CancellationToken.None);

        await Assert.That(result.Items).Count().IsEqualTo(1);
        await Assert.That(result.Items[0].State).IsEqualTo("Cancelled");
        await Assert.That(result.Items[0].JobId).IsEqualTo(cancelled.Id);
        await Assert.That(result.Items[0].SourceLanguage).IsEqualTo("auto");
    }

    [Test]
    public async Task GetCandidatesAsync_ExcludesQueuedProcessingAndCompletedJobsFromCandidateList()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vot-candidates-{Guid.NewGuid():N}");
        var queuedMovie = CreateMovie(Path.Combine(root, "Queued.mkv"), "Queued");
        var processingMovie = CreateMovie(Path.Combine(root, "Processing.mkv"), "Processing");
        var completedMovie = CreateMovie(Path.Combine(root, "Completed.mkv"), "Completed");
        var (query, mediaSource, coordinator, configuration) = CreateQuery(root, queuedMovie, processingMovie, completedMovie);
        SetTracks(mediaSource, queuedMovie.Id, new MediaAudioTrack(0, "en", true));
        SetTracks(mediaSource, processingMovie.Id, new MediaAudioTrack(0, "en", true));
        SetTracks(mediaSource, completedMovie.Id, new MediaAudioTrack(0, "en", true));
        var queued = new TranslationJob(
            Guid.NewGuid(),
            new TranslationRequest(queuedMovie.Id, "en", "ru", TranslationTrigger.UserRequested),
            TranslationJobState.Queued);
        var processing = new TranslationJob(
            Guid.NewGuid(),
            new TranslationRequest(processingMovie.Id, "en", "ru", TranslationTrigger.UserRequested),
            TranslationJobState.Processing);
        var completed = new TranslationJob(
            Guid.NewGuid(),
            new TranslationRequest(completedMovie.Id, "en", "ru", TranslationTrigger.UserRequested),
            TranslationJobState.Completed);
        coordinator.GetAllJobsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TranslationJob>>([queued, processing, completed]));

        var result = await query.GetCandidatesAsync("Movie", null, null, 1, 10, configuration, CancellationToken.None);

        await Assert.That(result.TotalCount).IsEqualTo(0);
        await Assert.That(result.Items).IsEmpty();
    }

    [Test]
    public async Task GetCandidatesAsync_ReturnsPartialPageWhenTrackInspectionFails()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vot-candidates-{Guid.NewGuid():N}");
        var movie = CreateMovie(Path.Combine(root, "Movie.mkv"), "Movie");
        var (query, mediaSource, _, configuration) = CreateQuery(root, movie);
        mediaSource.GetAudioTracksAsync(movie.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlyList<MediaAudioTrack>>(new IOException("Audio metadata unavailable.")));

        var result = await query.GetCandidatesAsync("Movie", null, null, 1, 10, configuration, CancellationToken.None);

        await Assert.That(result.IsPartial).IsTrue();
        await Assert.That(result.Warnings).Count().IsEqualTo(1);
        await Assert.That(result.TotalCount).IsEqualTo(0);
    }

    [Test]
    public async Task CandidateCache_UsesOneSnapshotUntilRefreshedAndAppliesPointJobUpdates()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vot-candidates-{Guid.NewGuid():N}");
        var movie = CreateMovie(Path.Combine(root, "Movie.mkv"), "Movie");
        var (query, mediaSource, coordinator, configuration) = CreateQuery(root, movie);
        SetTracks(mediaSource, movie.Id, new MediaAudioTrack(0, "en", true));
        using var cache = new TranslationCandidateCache(query, coordinator, Substitute.For<ILogger<TranslationCandidateCache>>());

        var emptyPage = await cache.GetCandidatesAsync("All", null, null, 1, 10, CancellationToken.None);
        await Assert.That(emptyPage.TotalCount).IsEqualTo(0);
        await cache.RefreshAsync(configuration, CancellationToken.None);
        var firstPage = await cache.GetCandidatesAsync("All", null, null, 1, 10, CancellationToken.None);
        var filteredPage = await cache.GetCandidatesAsync("All", null, "missing", 1, 10, CancellationToken.None);
        await Assert.That(firstPage.TotalCount).IsEqualTo(1);
        await Assert.That(filteredPage.TotalCount).IsEqualTo(0);
        await Assert.That(coordinator.ReceivedCalls()
            .Count(call => call.GetMethodInfo().Name == nameof(ITranslationCoordinator.GetAllJobsAsync))).IsEqualTo(1);

        var queued = new TranslationJob(
            Guid.NewGuid(),
            new TranslationRequest(movie.Id, "en", "ru", TranslationTrigger.UserRequested),
            TranslationJobState.Queued);
        coordinator.GetJobsAsync(movie.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TranslationJob>>([queued]));
        await cache.UpdateItemAsync(movie.Id, removedCompletedJob: false, configuration, CancellationToken.None);
        var queuedPage = await cache.GetCandidatesAsync("All", null, null, 1, 10, CancellationToken.None);
        await Assert.That(queuedPage.TotalCount).IsEqualTo(0);

        var cancelled = queued with { State = TranslationJobState.Cancelled };
        coordinator.GetJobsAsync(movie.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TranslationJob>>([cancelled]));
        await cache.UpdateItemAsync(movie.Id, removedCompletedJob: false, configuration, CancellationToken.None);
        var cancelledPage = await cache.GetCandidatesAsync("All", null, null, 1, 10, CancellationToken.None);
        await Assert.That(cancelledPage.Items.Single().State).IsEqualTo("Cancelled");

        await cache.RefreshAsync(configuration, CancellationToken.None);
        await Assert.That(coordinator.ReceivedCalls()
            .Count(call => call.GetMethodInfo().Name == nameof(ITranslationCoordinator.GetAllJobsAsync))).IsEqualTo(2);
    }

    [Test]
    public async Task CandidateCacheTask_UsesStartupAndHourlyTriggers()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vot-candidates-{Guid.NewGuid():N}");
        var movie = CreateMovie(Path.Combine(root, "Movie.mkv"), "Movie");
        var (query, _, coordinator, _) = CreateQuery(root, movie);
        using var cache = new TranslationCandidateCache(query, coordinator, Substitute.For<ILogger<TranslationCandidateCache>>());
        var task = new TranslationCandidateCacheTask(cache);
        var triggers = task.GetDefaultTriggers().ToArray();

        var intervalTrigger = MediaBrowser.Model.Tasks.TaskTriggerInfoType.IntervalTrigger;
        var startupTrigger = MediaBrowser.Model.Tasks.TaskTriggerInfoType.StartupTrigger;
        await Assert.That(triggers.Select(trigger => trigger.Type).ToArray())
            .IsEquivalentTo([startupTrigger, intervalTrigger]);
        await Assert.That(triggers.Single(trigger => trigger.Type == intervalTrigger).IntervalTicks)
            .IsEqualTo(TimeSpan.FromHours(1).Ticks);
    }

    private static (TranslationCandidateQuery Query, ITranslationMediaSource MediaSource, ITranslationCoordinator Coordinator, PluginConfiguration Configuration)
        CreateQuery(string root, params BaseItem[] items)
    {
        var libraryId = Guid.NewGuid().ToString();
        var folder = new VirtualFolderInfo
        {
            ItemId = libraryId,
            Name = "Movies and TV",
            Locations = [root],
            CollectionType = CollectionTypeOptions.mixed
        };
        var libraryManager = Substitute.For<ILibraryManager>();
        libraryManager.GetVirtualFolders().Returns([folder]);
        libraryManager.GetItemList(Arg.Any<InternalItemsQuery>()).Returns(items);
        var mediaSource = Substitute.For<ITranslationMediaSource>();
        var coordinator = Substitute.For<ITranslationCoordinator>();
        coordinator.GetAllJobsAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<TranslationJob>>([]));
        var configuration = new PluginConfiguration
        {
            SourceLanguage = "auto",
            LibraryScopes = [new LibraryTranslationScope { LibraryId = libraryId, AllowedDirectories = [root] }]
        };
        return (new TranslationCandidateQuery(libraryManager, mediaSource, coordinator, Substitute.For<ILogger<TranslationCandidateQuery>>()), mediaSource, coordinator, configuration);
    }

    private static Movie CreateMovie(string path, string name)
    {
        var item = Substitute.For<Movie>();
        item.Id = Guid.NewGuid();
        item.Name.Returns(name);
        item.Path.Returns(path);
        return item;
    }

    private static Episode CreateEpisode(string path, string name, string series, int season, int episodeNumber)
    {
        return new Episode
        {
            Id = Guid.NewGuid(),
            Name = name,
            Path = path,
            SeriesName = series,
            ParentIndexNumber = season,
            IndexNumber = episodeNumber
        };
    }

    private static void SetTracks(ITranslationMediaSource mediaSource, Guid itemId, params MediaAudioTrack[] tracks)
    {
        mediaSource.GetAudioTracksAsync(itemId, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<MediaAudioTrack>>(tracks));
    }
}
