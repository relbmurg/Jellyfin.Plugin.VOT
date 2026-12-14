using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Configuration;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using Jellyfin.Plugin.VOT.Domain.Media;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VOT.Application;

/// <summary>
/// Checks automatic-translation eligibility and enqueues eligible media items.
/// </summary>
public sealed class AutomaticTranslationEnqueuer
{
    private readonly ILibraryManager _libraryManager;
    private readonly ITranslationMediaSource _mediaSource;
    private readonly ITranslationCoordinator _translationCoordinator;
    private readonly ILogger<AutomaticTranslationEnqueuer> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AutomaticTranslationEnqueuer"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides access to media library items and folders.</param>
    /// <param name="mediaSource">Provides audio track metadata.</param>
    /// <param name="translationCoordinator">Enqueues translation jobs.</param>
    /// <param name="logger">The logger.</param>
    public AutomaticTranslationEnqueuer(
        ILibraryManager libraryManager,
        ITranslationMediaSource mediaSource,
        ITranslationCoordinator translationCoordinator,
        ILogger<AutomaticTranslationEnqueuer> logger)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
        _mediaSource = mediaSource ?? throw new ArgumentNullException(nameof(mediaSource));
        _translationCoordinator = translationCoordinator ?? throw new ArgumentNullException(nameof(translationCoordinator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Enqueues an item when it satisfies the automatic translation requirements.
    /// </summary>
    /// <param name="itemId">The media item identifier.</param>
    /// <param name="trigger">The source of the automatic request.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>True when a job was added or an active job already existed; otherwise false.</returns>
    public async Task<bool> EnqueueIfEligibleAsync(
        Guid itemId,
        TranslationTrigger trigger,
        CancellationToken cancellationToken)
    {
        var configuration = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
        if (!LibraryTranslationScopeMatcher.IsAllowed(_libraryManager, configuration, itemId))
        {
            _logger.LogInformation(
                "Skipping automatic translation for item {ItemId}: it is outside the enabled directories for its library.",
                itemId);
            return false;
        }

        var sourceLanguage = configuration.SourceLanguage;
        var targetLanguage = configuration.TargetLanguage;
        if (!TranslationSourceLanguageSelector.IsSupportedSelection(sourceLanguage))
        {
            throw new InvalidOperationException($"The configured source language '{sourceLanguage}' is not supported.");
        }

        var tracks = await _mediaSource.GetAudioTracksAsync(itemId, cancellationToken).ConfigureAwait(false);
        foreach (var track in tracks)
        {
            if (TranslationLanguageMatcher.Matches(track.Language, targetLanguage))
            {
                _logger.LogInformation(
                    "Skipping automatic translation for item {ItemId}: an audio track in {Language} already exists.",
                    itemId,
                    targetLanguage);
                return false;
            }
        }

        if (TranslationSourceLanguageSelector.SelectTrack(tracks, sourceLanguage) is null)
        {
            _logger.LogInformation(
                "Skipping automatic translation for item {ItemId}: no supported audio track for source language {Language} exists.",
                itemId,
                sourceLanguage);
            return false;
        }

        try
        {
            var job = await _translationCoordinator.EnqueueAsync(
                new TranslationRequest(
                    itemId,
                    sourceLanguage,
                    targetLanguage,
                    trigger,
                    configuration.OriginalAudioVolumeDuringTranslationPercent),
                cancellationToken).ConfigureAwait(false);
            _logger.LogInformation(
                "Automatic translation job {JobId} enqueued for item {ItemId} with trigger {Trigger}.",
                job.Id,
                itemId,
                trigger);
            return true;
        }
        catch (InvalidOperationException exception)
        {
            _logger.LogInformation(
                "Skipping automatic translation for item {ItemId}: {Reason}",
                itemId,
                exception.Message);
            return false;
        }
    }
}
