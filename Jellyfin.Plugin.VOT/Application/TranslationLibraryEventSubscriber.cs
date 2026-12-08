using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VOT.Application;

/// <summary>
/// Enqueues eligible videos when Jellyfin adds them to the library.
/// </summary>
public sealed class TranslationLibraryEventSubscriber : BackgroundService
{
    private readonly ILibraryManager _libraryManager;
    private readonly ITranslationMediaSource _mediaSource;
    private readonly ITranslationCoordinator _translationCoordinator;
    private readonly ILogger<TranslationLibraryEventSubscriber> _logger;
    private readonly Channel<Guid> _addedItems = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationLibraryEventSubscriber"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides Jellyfin library events.</param>
    /// <param name="mediaSource">Provides audio track metadata.</param>
    /// <param name="translationCoordinator">Enqueues translation jobs.</param>
    /// <param name="logger">The logger.</param>
    public TranslationLibraryEventSubscriber(
        ILibraryManager libraryManager,
        ITranslationMediaSource mediaSource,
        ITranslationCoordinator translationCoordinator,
        ILogger<TranslationLibraryEventSubscriber> logger)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
        _mediaSource = mediaSource ?? throw new ArgumentNullException(nameof(mediaSource));
        _translationCoordinator = translationCoordinator ?? throw new ArgumentNullException(nameof(translationCoordinator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _libraryManager.ItemAdded += OnItemAdded;
        try
        {
            await foreach (var itemId in _addedItems.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await EnqueueIfEligibleAsync(itemId, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    _logger.LogError(exception, "Unable to enqueue an automatic translation for library item {ItemId}.", itemId);
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _libraryManager.ItemAdded -= OnItemAdded;
        }
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs eventArgs)
    {
        if (eventArgs.Item is Video video)
        {
            _addedItems.Writer.TryWrite(video.Id);
        }
    }

    private async Task EnqueueIfEligibleAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var configuration = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
        var sourceLanguage = configuration.SourceLanguage;
        var targetLanguage = configuration.TargetLanguage;
        if (string.IsNullOrWhiteSpace(sourceLanguage) || string.IsNullOrWhiteSpace(targetLanguage))
        {
            throw new InvalidOperationException("The configured source and target languages must not be empty.");
        }

        if (TranslationLanguageMatcher.LanguagesMatch(sourceLanguage, targetLanguage))
        {
            _logger.LogWarning("Skipping automatic translation for item {ItemId}: source and target languages are identical.", itemId);
            return;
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
                return;
            }
        }

        var hasSourceTrack = false;
        foreach (var track in tracks)
        {
            if (TranslationLanguageMatcher.Matches(track.Language, sourceLanguage))
            {
                hasSourceTrack = true;
                break;
            }
        }

        if (!hasSourceTrack)
        {
            _logger.LogInformation(
                "Skipping automatic translation for item {ItemId}: no audio track in source language {Language} exists.",
                itemId,
                sourceLanguage);
            return;
        }

        await _translationCoordinator.EnqueueAsync(
            new TranslationRequest(itemId, sourceLanguage, targetLanguage, TranslationTrigger.LibraryAdded),
            cancellationToken).ConfigureAwait(false);
    }
}
