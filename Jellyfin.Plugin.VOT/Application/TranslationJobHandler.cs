using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using Jellyfin.Plugin.VOT.Domain.Media;
using Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VOT.Application;

/// <summary>
/// Translates the configured source-language audio track when a target-language track is absent.
/// </summary>
public sealed class TranslationJobHandler : ITranslationJobHandler
{
    private readonly ITranslationMediaSource _mediaSource;
    private readonly ITemporaryMediaShare _temporaryMediaShare;
    private readonly IYandexVoiceOverClient _voiceOverClient;
    private readonly IExternalTranslationPublisher _translationPublisher;
    private readonly ITranslationJobPrecondition _jobPrecondition;
    private readonly ILogger<TranslationJobHandler> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationJobHandler"/> class.
    /// </summary>
    /// <param name="mediaSource">Provides audio tracks from library items.</param>
    /// <param name="temporaryMediaShare">Uploads and temporarily shares the lightweight video copy.</param>
    /// <param name="voiceOverClient">Translates video using Yandex.</param>
    /// <param name="translationPublisher">Publishes translated audio and subtitles as sidecars.</param>
    /// <param name="jobPrecondition">Validates current requirements before processing.</param>
    /// <param name="logger">The logger.</param>
    public TranslationJobHandler(
        ITranslationMediaSource mediaSource,
        ITemporaryMediaShare temporaryMediaShare,
        IYandexVoiceOverClient voiceOverClient,
        IExternalTranslationPublisher translationPublisher,
        ITranslationJobPrecondition jobPrecondition,
        ILogger<TranslationJobHandler> logger)
    {
        _mediaSource = mediaSource ?? throw new ArgumentNullException(nameof(mediaSource));
        _temporaryMediaShare = temporaryMediaShare ?? throw new ArgumentNullException(nameof(temporaryMediaShare));
        _voiceOverClient = voiceOverClient ?? throw new ArgumentNullException(nameof(voiceOverClient));
        _translationPublisher = translationPublisher ?? throw new ArgumentNullException(nameof(translationPublisher));
        _jobPrecondition = jobPrecondition ?? throw new ArgumentNullException(nameof(jobPrecondition));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(TranslationJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(job.Request);

        await _jobPrecondition.EnsureCanProcessAsync(job.ItemId, cancellationToken).ConfigureAwait(false);

        var requestedSourceLanguage = job.Request.SourceLanguage;
        var targetLanguage = job.Request.TargetLanguage;
        if (!TranslationSourceLanguageSelector.IsSupportedSelection(requestedSourceLanguage))
        {
            throw new InvalidOperationException($"The source language '{requestedSourceLanguage}' is not supported.");
        }

        if (string.IsNullOrWhiteSpace(targetLanguage))
        {
            throw new InvalidOperationException("The translation request does not specify a target language.");
        }

        var audioTracks = await _mediaSource.GetAudioTracksAsync(job.ItemId, cancellationToken).ConfigureAwait(false);
        if (job.Request.Trigger is TranslationTrigger.LibraryAdded or TranslationTrigger.LibraryScan)
        {
            foreach (var track in audioTracks)
            {
                if (TranslationLanguageMatcher.Matches(track.Language, targetLanguage))
                {
                    _logger.LogInformation(
                        "Skipping automatic translation job {JobId} for item {ItemId}: an audio track in {Language} already exists.",
                        job.Id,
                        job.ItemId,
                        targetLanguage);
                    return;
                }
            }
        }

        var selectedTrack = TranslationSourceLanguageSelector.SelectTrack(audioTracks, requestedSourceLanguage);
        if (selectedTrack is null)
        {
            throw new InvalidOperationException($"No supported source audio track was found for item {job.ItemId}.");
        }

        var sourceLanguage = TranslationSourceLanguageSelector.GetYandexLanguage(selectedTrack, requestedSourceLanguage);
        if (TranslationLanguageMatcher.LanguagesMatch(sourceLanguage, targetLanguage))
        {
            throw new InvalidOperationException("The source and target languages must be different.");
        }

        _logger.LogInformation(
            "Starting translation job {JobId} for item {ItemId}: {SourceLanguage} -> {TargetLanguage}, trigger {Trigger}.",
            job.Id,
            job.ItemId,
            sourceLanguage,
            targetLanguage,
            job.Request.Trigger);
        var mediaDuration = selectedTrack.MediaDuration
            ?? throw new InvalidOperationException($"The media item for audio track {selectedTrack.Index} does not have a known positive duration.");
        _logger.LogInformation(
            "Translation job {JobId}: selected audio track {TrackIndex}; preparing lightweight media copy.",
            job.Id,
            selectedTrack.Index);
        using var sourceVideo = await _mediaSource.OpenLightweightVideoCopyAsync(job.ItemId, selectedTrack.Index, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Translation job {JobId}: lightweight media copy is ready; starting Yandex voice-over.", job.Id);
        using var translatedMedia = await _temporaryMediaShare.ProcessWithTemporaryShareAsync(
                sourceVideo,
                (sourceVideoUrl, token) => _voiceOverClient.TranslateAsync(sourceVideoUrl, mediaDuration, sourceLanguage, targetLanguage, token),
                cancellationToken)
            .ConfigureAwait(false);
        _logger.LogInformation("Translation job {JobId}: Yandex voice-over returned audio and optional subtitles.", job.Id);

        var originalVolume = Math.Clamp(job.Request.OriginalAudioVolumeDuringTranslationPercent, 0, 100);
        using var mixedAudio = await _mediaSource.MixTranslatedAudioAsync(
                job.ItemId,
                selectedTrack.Index,
                translatedMedia.Audio,
                originalVolume,
                cancellationToken)
            .ConfigureAwait(false);
        _logger.LogInformation("Translation job {JobId}: audio mixing completed.", job.Id);

        await _translationPublisher.PublishAsync(
                job.ItemId,
                targetLanguage,
                mixedAudio,
                translatedMedia.Subtitles,
                cancellationToken)
            .ConfigureAwait(false);
        _logger.LogInformation("Translation job {JobId}: translated audio and subtitle sidecars published.", job.Id);
    }
}
