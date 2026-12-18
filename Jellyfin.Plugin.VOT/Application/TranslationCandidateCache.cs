using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Api.Contracts;
using Jellyfin.Plugin.VOT.Configuration;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VOT.Application;

/// <summary>
/// Maintains a shared snapshot of eligible translation candidates.
/// </summary>
public sealed class TranslationCandidateCache : IDisposable
{
    private readonly TranslationCandidateQuery _candidateQuery;
    private readonly ITranslationCoordinator _translationCoordinator;
    private readonly ILogger<TranslationCandidateCache> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private TranslationCandidateSummary[] _candidates = [];
    private IReadOnlyList<string> _warnings = [];
    private bool _isPartial;

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationCandidateCache"/> class.
    /// </summary>
    /// <param name="candidateQuery">Builds candidate snapshots from the library.</param>
    /// <param name="translationCoordinator">Provides current job states.</param>
    /// <param name="logger">The logger.</param>
    public TranslationCandidateCache(
        TranslationCandidateQuery candidateQuery,
        ITranslationCoordinator translationCoordinator,
        ILogger<TranslationCandidateCache> logger)
    {
        _candidateQuery = candidateQuery ?? throw new ArgumentNullException(nameof(candidateQuery));
        _translationCoordinator = translationCoordinator ?? throw new ArgumentNullException(nameof(translationCoordinator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Gets a filtered and paged view of the cached candidate snapshot.
    /// </summary>
    /// <param name="type">The catalog type, Movie, Episode, or All.</param>
    /// <param name="libraryId">An optional Jellyfin library identifier.</param>
    /// <param name="search">An optional title or series-name filter.</param>
    /// <param name="page">The one-based page number.</param>
    /// <param name="pageSize">The number of items per page.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A page of cached translation candidates.</returns>
    public async Task<TranslationCandidatesPage> GetCandidatesAsync(
        string type,
        string? libraryId,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        if ((!string.Equals(type, "Movie", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(type, "Episode", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(type, "All", StringComparison.OrdinalIgnoreCase))
            || page < 1
            || pageSize is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(page), "The candidate type or paging values are invalid.");
        }

        var requestedSearch = search?.Trim();
        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var matching = GetVisibleCandidates(_candidates)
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
            return new TranslationCandidatesPage(pageItems, matching.Length, page, pageSize, _isPartial, _warnings);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>
    /// Gets the current candidate position and total for a filtered candidate list.
    /// </summary>
    /// <param name="itemId">The Jellyfin media item identifier.</param>
    /// <param name="type">The catalog type, Movie, Episode, or All.</param>
    /// <param name="libraryId">An optional Jellyfin library identifier.</param>
    /// <param name="search">An optional title or series-name filter.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The candidate, if visible, and its filtered-list position.</returns>
    public async Task<TranslationCandidateLookup> GetCandidateAsync(
        Guid itemId,
        string type,
        string? libraryId,
        string? search,
        CancellationToken cancellationToken)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("A media item identifier is required.", nameof(itemId));
        }

        var candidates = await GetAllFilteredCandidatesAsync(type, libraryId, search, cancellationToken)
            .ConfigureAwait(false);
        var position = -1;
        TranslationCandidateSummary? candidate = null;
        for (var index = 0; index < candidates.Count; index++)
        {
            if (candidates[index].ItemId == itemId)
            {
                candidate = candidates[index];
                position = index;
                break;
            }
        }

        return new TranslationCandidateLookup(candidate, position, candidates.Count);
    }

    /// <summary>
    /// Rebuilds the snapshot from the current library and configuration.
    /// </summary>
    /// <param name="configuration">The current plugin configuration.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous refresh operation.</returns>
    public async Task RefreshAsync(PluginConfiguration configuration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RefreshSnapshotLockedAsync(configuration, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>
    /// Applies a completed job action to the cached candidate for one media item.
    /// </summary>
    /// <param name="itemId">The Jellyfin media item identifier.</param>
    /// <param name="removedCompletedJob">Whether the removed job was completed.</param>
    /// <param name="configuration">The current plugin configuration.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous update operation.</returns>
    public async Task UpdateItemAsync(Guid itemId, bool removedCompletedJob, PluginConfiguration configuration, CancellationToken cancellationToken)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("A media item identifier is required.", nameof(itemId));
        }

        ArgumentNullException.ThrowIfNull(configuration);
        var jobs = await _translationCoordinator.GetJobsAsync(itemId, cancellationToken).ConfigureAwait(false);
        var activeJob = jobs.FirstOrDefault(candidate => candidate.State is TranslationJobState.Queued or TranslationJobState.Processing);
        var job = activeJob ?? (jobs.Count == 0 ? null : jobs[^1]);

        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var index = Array.FindIndex(_candidates, candidate => candidate.ItemId == itemId);
            if (index < 0)
            {
                return;
            }

            if (removedCompletedJob && job is null)
            {
                _candidates = _candidates.Where(candidate => candidate.ItemId != itemId).ToArray();
                return;
            }

            var cached = _candidates[index];
            _candidates[index] = job is null
                ? cached with { State = "Available", JobId = null, TargetLanguage = configuration.TargetLanguage }
                : cached with
                {
                    State = job.State.ToString(),
                    JobId = job.Id,
                    SourceLanguage = job.Request.SourceLanguage,
                    TargetLanguage = job.Request.TargetLanguage
                };
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task RefreshSnapshotLockedAsync(PluginConfiguration configuration, CancellationToken cancellationToken)
    {
        var snapshot = await _candidateQuery.GetCandidateSnapshotAsync(configuration, includeUnavailable: true, cancellationToken)
            .ConfigureAwait(false);
        _candidates = [.. snapshot.Items];
        _isPartial = snapshot.IsPartial;
        _warnings = snapshot.Warnings;
        _logger.LogInformation("Translation candidate cache refreshed with {CandidateCount} candidates.", _candidates.Length);
    }

    private async Task<IReadOnlyList<TranslationCandidateSummary>> GetAllFilteredCandidatesAsync(
        string type,
        string? libraryId,
        string? search,
        CancellationToken cancellationToken)
    {
        var requestedSearch = search?.Trim();
        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return
            [
                .. GetVisibleCandidates(_candidates)
                    .Where(candidate => string.Equals(type, "All", StringComparison.OrdinalIgnoreCase)
                                        || string.Equals(candidate.MediaType, type, StringComparison.OrdinalIgnoreCase))
                    .Where(candidate => string.IsNullOrWhiteSpace(libraryId)
                                        || string.Equals(candidate.LibraryId, libraryId, StringComparison.OrdinalIgnoreCase))
                    .Where(candidate => string.IsNullOrEmpty(requestedSearch)
                                        || candidate.Name.Contains(requestedSearch, StringComparison.OrdinalIgnoreCase)
                                        || (candidate.SeriesName?.Contains(requestedSearch, StringComparison.OrdinalIgnoreCase) ?? false))
            ];
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static IEnumerable<TranslationCandidateSummary> GetVisibleCandidates(IEnumerable<TranslationCandidateSummary> candidates)
    {
        return candidates.Where(candidate => candidate.State is not ("Queued" or "Processing" or "Completed"));
    }

    /// <summary>
    /// Disposes the cache's synchronization resources.
    /// </summary>
    public void Dispose()
    {
        _refreshLock.Dispose();
    }
}
