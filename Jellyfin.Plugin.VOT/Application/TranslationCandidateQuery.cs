using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.VOT.Api.Contracts;
using Jellyfin.Plugin.VOT.Configuration;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using Jellyfin.Plugin.VOT.Domain.Media;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VOT.Application;

/// <summary>
/// Finds eligible movies and episodes without changing translation job state.
/// </summary>
public sealed class TranslationCandidateQuery
{
    private static readonly BaseItemKind[] CandidateItemKinds = [BaseItemKind.Movie, BaseItemKind.Episode];

    private readonly ILibraryManager _libraryManager;
    private readonly ITranslationMediaSource _mediaSource;
    private readonly ITranslationCoordinator _translationCoordinator;
    private readonly ILogger<TranslationCandidateQuery> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationCandidateQuery"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides access to the Jellyfin catalog.</param>
    /// <param name="mediaSource">Provides audio-track metadata.</param>
    /// <param name="translationCoordinator">Provides current translation jobs.</param>
    /// <param name="logger">Logs incomplete candidate inspection.</param>
    public TranslationCandidateQuery(
        ILibraryManager libraryManager,
        ITranslationMediaSource mediaSource,
        ITranslationCoordinator translationCoordinator,
        ILogger<TranslationCandidateQuery> logger)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
        _mediaSource = mediaSource ?? throw new ArgumentNullException(nameof(mediaSource));
        _translationCoordinator = translationCoordinator ?? throw new ArgumentNullException(nameof(translationCoordinator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Gets a page of eligible movies and/or episodes.
    /// </summary>
    /// <param name="type">The catalog type, Movie, Episode, or All.</param>
    /// <param name="libraryId">An optional Jellyfin library identifier.</param>
    /// <param name="search">An optional title or series-name filter.</param>
    /// <param name="page">The one-based page number.</param>
    /// <param name="pageSize">The number of items per page.</param>
    /// <param name="configuration">The current plugin configuration.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A paged candidate list.</returns>
    public async Task<TranslationCandidatesPage> GetCandidatesAsync(
        string type,
        string? libraryId,
        string? search,
        int page,
        int pageSize,
        PluginConfiguration configuration,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(configuration);
        if ((!string.Equals(type, "Movie", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(type, "Episode", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(type, "All", StringComparison.OrdinalIgnoreCase))
            || page < 1
            || pageSize is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(page), "The candidate type or paging values are invalid.");
        }

        var snapshot = await GetCandidateSnapshotAsync(configuration, includeUnavailable: false, cancellationToken).ConfigureAwait(false);
        var requestedSearch = search?.Trim();
        var matching = snapshot.Items
            .Where(candidate => string.Equals(type, "All", StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.MediaType, type, StringComparison.OrdinalIgnoreCase))
            .Where(candidate => string.IsNullOrWhiteSpace(libraryId)
                || string.Equals(candidate.LibraryId, libraryId, StringComparison.OrdinalIgnoreCase))
            .Where(candidate => string.IsNullOrEmpty(requestedSearch)
                || candidate.Name.Contains(requestedSearch, StringComparison.OrdinalIgnoreCase)
                || (candidate.SeriesName?.Contains(requestedSearch, StringComparison.OrdinalIgnoreCase) ?? false))
            .ToArray();
        var offset = (long)(page - 1) * pageSize;
        var pageItems = offset >= matching.Length
            ? []
            : matching.Skip((int)offset).Take(pageSize).ToArray();
        return new TranslationCandidatesPage(pageItems, matching.Length, page, pageSize, snapshot.IsPartial, snapshot.Warnings);
    }

    /// <summary>
    /// Builds a complete, ordered snapshot used by the shared candidate cache.
    /// </summary>
    /// <param name="configuration">The current plugin configuration.</param>
    /// <param name="includeUnavailable">Whether to include candidates with queued, processing, or completed jobs.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The candidates and any partial-data warnings.</returns>
    public async Task<(IReadOnlyList<TranslationCandidateSummary> Items, bool IsPartial, IReadOnlyList<string> Warnings)> GetCandidateSnapshotAsync(
        PluginConfiguration configuration,
        bool includeUnavailable,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!TranslationSourceLanguageSelector.IsSupportedSelection(configuration.SourceLanguage))
        {
            throw new InvalidOperationException($"The configured source language '{configuration.SourceLanguage}' is not supported.");
        }

        var virtualFolders = _libraryManager.GetVirtualFolders();
        var allowedLibraryIds = virtualFolders
            .Where(LibraryTranslationScopeMatcher.IsSupportedLibrary)
            .Where(folder => configuration.LibraryScopes?.Any(scope =>
                string.Equals(scope.LibraryId, folder.ItemId, StringComparison.OrdinalIgnoreCase)
                && scope.AllowedDirectories is { Count: > 0 }) == true)
            .Select(folder => Guid.TryParse(folder.ItemId, out var libraryGuid) ? libraryGuid : Guid.Empty)
            .Where(libraryGuid => libraryGuid != Guid.Empty)
            .Distinct()
            .ToArray();

        var catalogItems = allowedLibraryIds.Length == 0
            ? Array.Empty<BaseItem>()
            : _libraryManager.GetItemList(
                    new InternalItemsQuery
                    {
                        IncludeItemTypes = CandidateItemKinds,
                        AncestorIds = allowedLibraryIds
                    })
                .ToArray();
        var jobs = await _translationCoordinator.GetAllJobsAsync(cancellationToken).ConfigureAwait(false);
        var jobsByItem = jobs
            .GroupBy(job => job.ItemId)
            .ToDictionary(
                group => group.Key,
                group => group.FirstOrDefault(job => job.State is TranslationJobState.Queued or TranslationJobState.Processing)
                    ?? group.Last());

        var partialData = false;
        var candidates = new List<TranslationCandidateSummary>();
        foreach (var item in catalogItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var library = LibraryTranslationScopeMatcher.GetAllowedLibrary(virtualFolders, configuration, item);
            if (library is null)
            {
                continue;
            }

            jobsByItem.TryGetValue(item.Id, out var job);
            if (!includeUnavailable && job is { State: TranslationJobState.Queued or TranslationJobState.Processing or TranslationJobState.Completed })
            {
                continue;
            }

            IReadOnlyList<MediaAudioTrack> tracks;
            try
            {
                tracks = await _mediaSource.GetAudioTracksAsync(item.Id, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                partialData = true;
                _logger.LogWarning(exception, "Unable to inspect audio tracks for translation candidate {ItemId}.", item.Id);
                continue;
            }

            var selectedTrack = TranslationSourceLanguageSelector.SelectTrack(tracks, configuration.SourceLanguage);
            if (selectedTrack is null)
            {
                continue;
            }

            if (job is null && tracks.Any(track => TranslationLanguageMatcher.Matches(track.Language, configuration.TargetLanguage)))
            {
                continue;
            }

            var episode = item as Episode;
            var sourceLanguage = job?.Request.SourceLanguage
                ?? TranslationSourceLanguageSelector.GetYandexLanguage(selectedTrack, configuration.SourceLanguage);
            var targetLanguage = job?.Request.TargetLanguage ?? configuration.TargetLanguage;
            candidates.Add(new TranslationCandidateSummary(
                item.Id,
                item.Name ?? string.Empty,
                episode is null ? "Movie" : "Episode",
                episode?.SeriesName,
                episode?.ParentIndexNumber,
                episode?.IndexNumber,
                library.ItemId,
                library.Name,
                sourceLanguage,
                targetLanguage,
                job?.State.ToString() ?? "Available",
                job?.Id,
                null));
        }

        var ordered = candidates
            .OrderBy(candidate => candidate.LibraryName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.SeriesName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.SeasonNumber)
            .ThenBy(candidate => candidate.EpisodeNumber)
            .ThenBy(candidate => candidate.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(candidate => candidate.ItemId)
            .ToArray();
        IReadOnlyList<string> warnings = partialData
            ? ["Некоторые элементы не удалось проверить; список может быть неполным."]
            : [];
        return (ordered, partialData, warnings);
    }
}
