using System;
using System.Globalization;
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
    private readonly GoogleDriveTemporaryAudioShare _temporaryAudioShare;
    private readonly IYandexVoiceOverClient _voiceOverClient;
    private readonly IExternalAudioTrackPublisher _audioTrackPublisher;
    private readonly ILogger<TranslationJobHandler> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationJobHandler"/> class.
    /// </summary>
    /// <param name="mediaSource">Provides audio tracks from library items.</param>
    /// <param name="temporaryAudioShare">Uploads and temporarily shares the selected audio track.</param>
    /// <param name="voiceOverClient">Translates audio using Yandex.</param>
    /// <param name="audioTrackPublisher">Publishes translated audio as an external track.</param>
    /// <param name="logger">The logger.</param>
    public TranslationJobHandler(
        ITranslationMediaSource mediaSource,
        GoogleDriveTemporaryAudioShare temporaryAudioShare,
        IYandexVoiceOverClient voiceOverClient,
        IExternalAudioTrackPublisher audioTrackPublisher,
        ILogger<TranslationJobHandler> logger)
    {
        _mediaSource = mediaSource ?? throw new ArgumentNullException(nameof(mediaSource));
        _temporaryAudioShare = temporaryAudioShare ?? throw new ArgumentNullException(nameof(temporaryAudioShare));
        _voiceOverClient = voiceOverClient ?? throw new ArgumentNullException(nameof(voiceOverClient));
        _audioTrackPublisher = audioTrackPublisher ?? throw new ArgumentNullException(nameof(audioTrackPublisher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(TranslationJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(job.Request);

        var sourceLanguage = job.Request.SourceLanguage;
        var targetLanguage = job.Request.TargetLanguage;
        if (string.IsNullOrWhiteSpace(sourceLanguage))
        {
            throw new InvalidOperationException("The translation request does not specify a source language.");
        }

        if (string.IsNullOrWhiteSpace(targetLanguage))
        {
            throw new InvalidOperationException("The translation request does not specify a target language.");
        }

        if (LanguagesMatch(sourceLanguage, targetLanguage))
        {
            throw new InvalidOperationException("The source and target languages must be different.");
        }

        var audioTracks = await _mediaSource.GetAudioTracksAsync(job.ItemId, cancellationToken).ConfigureAwait(false);
        foreach (var track in audioTracks)
        {
            if (LanguageMatches(track.Language, targetLanguage))
            {
                _logger.LogInformation(
                    "Skipping translation job {JobId} for item {ItemId}: an audio track in {Language} already exists.",
                    job.Id,
                    job.ItemId,
                    targetLanguage);
                return;
            }
        }

        MediaAudioTrack? selectedTrack = null;
        MediaAudioTrack? firstSourceTrack = null;
        foreach (var track in audioTracks)
        {
            if (!LanguageMatches(track.Language, sourceLanguage))
            {
                continue;
            }

            firstSourceTrack ??= track;
            if (track.IsDefault)
            {
                selectedTrack = track;
                break;
            }
        }

        selectedTrack ??= firstSourceTrack;
        if (selectedTrack is null)
        {
            throw new InvalidOperationException($"No audio track in source language '{sourceLanguage}' was found for item {job.ItemId}.");
        }

        var mediaDuration = await _mediaSource.GetMediaDurationAsync(job.ItemId, cancellationToken).ConfigureAwait(false);
        using var sourceAudio = await _mediaSource.OpenAudioTrackAsync(job.ItemId, selectedTrack.Index, cancellationToken).ConfigureAwait(false);
        using var translatedAudio = await _temporaryAudioShare.ProcessWithTemporaryShareAsync(
                sourceAudio,
                (sourceAudioUrl, token) => _voiceOverClient.TranslateAsync(sourceAudioUrl, mediaDuration, sourceLanguage, targetLanguage, token),
                cancellationToken)
            .ConfigureAwait(false);

        await _audioTrackPublisher.PublishAsync(job.ItemId, targetLanguage, translatedAudio, cancellationToken)
            .ConfigureAwait(false);
    }

    private static bool LanguageMatches(string? mediaLanguage, string requestedLanguage)
    {
        if (string.IsNullOrWhiteSpace(mediaLanguage))
        {
            return false;
        }

        return string.Equals(NormalizeLanguage(mediaLanguage), NormalizeLanguage(requestedLanguage), StringComparison.OrdinalIgnoreCase);
    }

    private static bool LanguagesMatch(string firstLanguage, string secondLanguage)
    {
        return string.Equals(NormalizeLanguage(firstLanguage), NormalizeLanguage(secondLanguage), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeLanguage(string language)
    {
        var languageSubtag = language.Trim().Replace('_', '-').Split('-', 2)[0];
        try
        {
            return CultureInfo.GetCultureInfo(languageSubtag).ThreeLetterISOLanguageName;
        }
        catch (CultureNotFoundException)
        {
            return languageSubtag;
        }
    }
}
