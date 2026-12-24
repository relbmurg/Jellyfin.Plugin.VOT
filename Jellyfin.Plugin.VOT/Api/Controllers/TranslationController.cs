using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Api.Contracts;
using Jellyfin.Plugin.VOT.Application;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using Jellyfin.Plugin.VOT.Domain.Media;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.VOT.Api.Controllers;

/// <summary>
/// Provides administrator-only endpoints for translation jobs.
/// </summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("VOT/Translations")]
public sealed class TranslationController : ControllerBase
{
    private readonly ITranslationCoordinator _translationCoordinator;
    private readonly TranslationCandidateCache _candidateCache;
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationController"/> class.
    /// </summary>
    /// <param name="translationCoordinator">Coordinates translation jobs.</param>
    /// <param name="candidateCache">Provides cached translation candidates.</param>
    /// <param name="libraryManager">Provides access to media library items.</param>
    public TranslationController(
        ITranslationCoordinator translationCoordinator,
        TranslationCandidateCache candidateCache,
        ILibraryManager libraryManager)
    {
        _translationCoordinator = translationCoordinator ?? throw new ArgumentNullException(nameof(translationCoordinator));
        _candidateCache = candidateCache ?? throw new ArgumentNullException(nameof(candidateCache));
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
    }

    /// <summary>
    /// Gets active, failed, cancelled, and completed translation jobs.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>Jobs that are active or available for history actions.</returns>
    [HttpGet("Jobs")]
    public async Task<ActionResult<IReadOnlyList<TranslationJobSummary>>> GetCurrentJobs(CancellationToken cancellationToken)
    {
        var jobs = await _translationCoordinator.GetCurrentJobsAsync(cancellationToken).ConfigureAwait(false);
        return Ok(jobs.Select(ToSummary).ToArray());
    }

    /// <summary>
    /// Gets eligible movies and/or episodes with their current translation state.
    /// </summary>
    /// <param name="type">The catalog item type, Movie, Episode, or All.</param>
    /// <param name="libraryId">An optional Jellyfin library identifier.</param>
    /// <param name="search">An optional title or series-name filter.</param>
    /// <param name="page">The one-based page number.</param>
    /// <param name="pageSize">The number of items per page.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A page of eligible translation candidates.</returns>
    [HttpGet("Candidates")]
    public async Task<ActionResult<TranslationCandidatesPage>> GetCandidates(
        string type,
        string? libraryId,
        string? search,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(type, "Movie", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(type, "Episode", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(type, "All", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "The media type must be Movie, Episode, or All." });
        }

        if (page < 1 || pageSize is < 1 or > 100)
        {
            return BadRequest(new { message = "Page must be positive and page size must be between 1 and 100." });
        }

        var result = await _candidateCache.GetCandidatesAsync(
            type,
            libraryId,
            search,
            page,
            pageSize,
            cancellationToken).ConfigureAwait(false);
        return Ok(result);
    }

    /// <summary>
    /// Rebuilds the candidate cache and returns the requested page.
    /// </summary>
    /// <returns>The refreshed candidate page.</returns>
    /// <param name="type">The catalog type, Movie, Episode, or All.</param>
    /// <param name="libraryId">An optional Jellyfin library identifier.</param>
    /// <param name="search">An optional title or series-name filter.</param>
    /// <param name="page">The one-based page number.</param>
    /// <param name="pageSize">The number of items per page.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    [HttpPost("Candidates/Refresh")]
    public async Task<ActionResult<TranslationCandidatesPage>> RefreshCandidates(
        string type,
        string? libraryId,
        string? search,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(type, "Movie", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(type, "Episode", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(type, "All", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "The media type must be Movie, Episode, or All." });
        }

        if (page < 1 || pageSize is < 1 or > 100)
        {
            return BadRequest(new { message = "Page must be positive and page size must be between 1 and 100." });
        }

        var configuration = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
        await _candidateCache.RefreshAsync(configuration, cancellationToken).ConfigureAwait(false);
        return Ok(await _candidateCache.GetCandidatesAsync(
            type,
            libraryId,
            search,
            page,
            pageSize,
            cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Gets one candidate's current position in the cached filtered list.
    /// </summary>
    /// <returns>The candidate, if visible, and its filtered-list position.</returns>
    /// <param name="itemId">The Jellyfin media item identifier.</param>
    /// <param name="type">The catalog type, Movie, Episode, or All.</param>
    /// <param name="libraryId">An optional Jellyfin library identifier.</param>
    /// <param name="search">An optional title or series-name filter.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    [HttpGet("Candidates/Items/{itemId:guid}")]
    public async Task<ActionResult<TranslationCandidateLookup>> GetCandidate(
        Guid itemId,
        string type = "All",
        string? libraryId = null,
        string? search = null,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(type, "Movie", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(type, "Episode", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(type, "All", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "The media type must be Movie, Episode, or All." });
        }

        return Ok(await _candidateCache.GetCandidateAsync(
            itemId,
            type,
            libraryId,
            search,
            cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Gets Jellyfin libraries and their configured translation directories.
    /// </summary>
    /// <returns>Libraries with configured and available directory scopes.</returns>
    [HttpGet("Libraries")]
    public ActionResult<IReadOnlyList<LibraryTranslationScopeSummary>> GetLibraries()
    {
        var configuration = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
        var libraries = _libraryManager.GetVirtualFolders()
            .Where(LibraryTranslationScopeMatcher.IsSupportedLibrary)
            .Select(folder =>
            {
                var scope = configuration.LibraryScopes?.FirstOrDefault(candidate =>
                    string.Equals(candidate.LibraryId, folder.ItemId, StringComparison.OrdinalIgnoreCase));
                return new LibraryTranslationScopeSummary(
                    folder.ItemId,
                    folder.Name,
                    (folder.Locations ?? []).ToArray(),
                    scope?.AllowedDirectories?.ToArray() ?? []);
            })
            .ToArray();
        return Ok(libraries);
    }

    /// <summary>
    /// Enqueues a translation job using the configured source and target languages.
    /// </summary>
    /// <param name="itemId">The media library item identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The queued translation job.</returns>
    [HttpPost("Items/{itemId:guid}/Jobs")]
    public async Task<ActionResult<TranslationJob>> Enqueue(Guid itemId, CancellationToken cancellationToken)
    {
        if (itemId == Guid.Empty)
        {
            return BadRequest(new { message = "A media item identifier is required." });
        }

        var configuration = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
        if (!LibraryTranslationScopeMatcher.IsAllowed(_libraryManager, configuration, itemId))
        {
            return BadRequest(new { message = "Translation is not enabled for this media item's library directory." });
        }

        try
        {
            var request = new TranslationRequest(
                itemId,
                configuration.SourceLanguage,
                configuration.TargetLanguage,
                TranslationTrigger.UserRequested,
                configuration.OriginalAudioVolumeDuringTranslationPercent);
            var job = await _translationCoordinator.EnqueueAsync(request, cancellationToken).ConfigureAwait(false);
            await _candidateCache.UpdateItemAsync(itemId, removedCompletedJob: false, configuration, cancellationToken).ConfigureAwait(false);
            return AcceptedAtAction(nameof(GetJob), new { jobId = job.Id }, job);
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { message = exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return Conflict(new { message = exception.Message });
        }
    }

    /// <summary>
    /// Gets translation jobs for a media library item.
    /// </summary>
    /// <param name="itemId">The media library item identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The jobs for the item.</returns>
    [HttpGet("Items/{itemId:guid}/Jobs")]
    public async Task<ActionResult<IReadOnlyList<TranslationJob>>> GetJobs(Guid itemId, CancellationToken cancellationToken)
    {
        if (itemId == Guid.Empty)
        {
            return BadRequest(new { message = "A media item identifier is required." });
        }

        return Ok(await _translationCoordinator.GetJobsAsync(itemId, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Queues a new attempt for a failed translation job.
    /// </summary>
    /// <param name="jobId">The failed translation job identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The newly queued attempt.</returns>
    [HttpPost("Jobs/{jobId:guid}/Retry")]
    public async Task<ActionResult<TranslationJobSummary>> RetryJob(Guid jobId, CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
        {
            return BadRequest(new { message = "A job identifier is required." });
        }

        try
        {
            var retry = await _translationCoordinator.RetryAsync(jobId, cancellationToken).ConfigureAwait(false);
            var configuration = Plugin.Instance?.Configuration
                ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
            await _candidateCache.UpdateItemAsync(retry.ItemId, removedCompletedJob: false, configuration, cancellationToken).ConfigureAwait(false);
            return AcceptedAtAction(nameof(GetJob), new { jobId = retry.Id }, ToSummary(retry));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (InvalidOperationException exception)
        {
            return Conflict(new { message = exception.Message });
        }
    }

    /// <summary>
    /// Gets the status of a translation job.
    /// </summary>
    /// <param name="jobId">The translation job identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The job, or not found if it does not exist.</returns>
    [HttpGet("Jobs/{jobId:guid}")]
    public async Task<ActionResult<TranslationJob>> GetJob(Guid jobId, CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
        {
            return BadRequest(new { message = "A job identifier is required." });
        }

        var job = await _translationCoordinator.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        return job is null ? NotFound() : Ok(job);
    }

    /// <summary>
    /// Cancels a queued or processing translation job.
    /// </summary>
    /// <param name="jobId">The translation job identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>No content on success.</returns>
    [HttpPost("Jobs/{jobId:guid}/Cancel")]
    public async Task<IActionResult> CancelJob(Guid jobId, CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
        {
            return BadRequest(new { message = "A job identifier is required." });
        }

        try
        {
            var job = await _translationCoordinator.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (job is null)
            {
                return NotFound();
            }

            await _translationCoordinator.CancelAsync(jobId, cancellationToken).ConfigureAwait(false);
            var configuration = Plugin.Instance?.Configuration
                ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
            await _candidateCache.UpdateItemAsync(job.ItemId, removedCompletedJob: false, configuration, cancellationToken).ConfigureAwait(false);
            return NoContent();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    /// <summary>
    /// Removes a failed, cancelled, or completed translation job.
    /// </summary>
    /// <param name="jobId">The translation job identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>No content on success.</returns>
    [HttpDelete("Jobs/{jobId:guid}")]
    public async Task<IActionResult> RemoveJob(Guid jobId, CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
        {
            return BadRequest(new { message = "A job identifier is required." });
        }

        try
        {
            var job = await _translationCoordinator.GetJobAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (job is null)
            {
                return NotFound();
            }

            await _translationCoordinator.RemoveAsync(jobId, cancellationToken).ConfigureAwait(false);
            var configuration = Plugin.Instance?.Configuration
                ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
            await _candidateCache.UpdateItemAsync(
                job.ItemId,
                removedCompletedJob: job.State == TranslationJobState.Completed,
                configuration,
                cancellationToken).ConfigureAwait(false);
            return NoContent();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (InvalidOperationException exception)
        {
            return Conflict(new { message = exception.Message });
        }
    }

    private TranslationJobSummary ToSummary(TranslationJob job)
    {
        var item = _libraryManager.GetItemById(job.ItemId);
        return new TranslationJobSummary(
            job.Id,
            job.ItemId,
            GetTitle(item),
            job.Request.SourceLanguage,
            job.Request.TargetLanguage,
            job.State.ToString());

        static string GetTitle(BaseItem? item)
        {
            if (item is null)
            {
                return "Не определено";
            }

            return item is not Episode episode
                ? item.Name
                : $"{episode.SeriesName} · сезон {episode.ParentIndexNumber}, серия {episode.IndexNumber}: {item.Name}";
        }
    }
}
