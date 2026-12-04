using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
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

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationController"/> class.
    /// </summary>
    /// <param name="translationCoordinator">Coordinates translation jobs.</param>
    public TranslationController(ITranslationCoordinator translationCoordinator)
    {
        _translationCoordinator = translationCoordinator ?? throw new ArgumentNullException(nameof(translationCoordinator));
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
        try
        {
            var request = new TranslationRequest(
                itemId,
                configuration.SourceLanguage,
                configuration.TargetLanguage,
                TranslationTrigger.UserRequested);
            var job = await _translationCoordinator.EnqueueAsync(request, cancellationToken).ConfigureAwait(false);
            return AcceptedAtAction(nameof(GetJob), new { jobId = job.Id }, job);
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { message = exception.Message });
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
    [HttpDelete("Jobs/{jobId:guid}")]
    public async Task<IActionResult> CancelJob(Guid jobId, CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
        {
            return BadRequest(new { message = "A job identifier is required." });
        }

        try
        {
            await _translationCoordinator.CancelAsync(jobId, cancellationToken).ConfigureAwait(false);
            return NoContent();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }
}
