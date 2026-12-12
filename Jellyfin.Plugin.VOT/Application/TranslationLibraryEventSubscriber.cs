using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Data.Events;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.VOT.Application;

/// <summary>
/// Enqueues eligible videos after Jellyfin completes the containing folder's library refresh.
/// </summary>
public sealed class TranslationLibraryEventSubscriber : BackgroundService
{
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly ITranslationMediaSource _mediaSource;
    private readonly ITranslationCoordinator _translationCoordinator;
    private readonly ILogger<TranslationLibraryEventSubscriber> _logger;
    private readonly ConcurrentDictionary<Guid, byte> _pendingItems = new();
    private readonly Channel<Guid> _readyItems = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationLibraryEventSubscriber"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides Jellyfin library events.</param>
    /// <param name="providerManager">Provides metadata refresh events.</param>
    /// <param name="mediaSource">Provides audio track metadata.</param>
    /// <param name="translationCoordinator">Enqueues translation jobs.</param>
    /// <param name="logger">The logger.</param>
    public TranslationLibraryEventSubscriber(
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        ITranslationMediaSource mediaSource,
        ITranslationCoordinator translationCoordinator,
        ILogger<TranslationLibraryEventSubscriber> logger)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
        _providerManager = providerManager ?? throw new ArgumentNullException(nameof(providerManager));
        _mediaSource = mediaSource ?? throw new ArgumentNullException(nameof(mediaSource));
        _translationCoordinator = translationCoordinator ?? throw new ArgumentNullException(nameof(translationCoordinator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _libraryManager.ItemAdded += OnItemAdded;
        _providerManager.RefreshCompleted += OnRefreshCompleted;
        try
        {
            await foreach (var itemId in _readyItems.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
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
            _providerManager.RefreshCompleted -= OnRefreshCompleted;
        }
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs eventArgs)
    {
        if (eventArgs.Item is Video video)
        {
            _pendingItems.TryAdd(video.Id, 0);
        }
    }

    private void OnRefreshCompleted(object? sender, GenericEventArgs<BaseItem> eventArgs)
    {
        if (eventArgs.Argument is Video video)
        {
            QueueIfPending(video.Id);
            return;
        }

        if (eventArgs.Argument is not Folder refreshedFolder)
        {
            return;
        }

        foreach (var itemId in _pendingItems.Keys)
        {
            if (_libraryManager.GetItemById(itemId) is Video addedVideo
                && addedVideo.GetParents().Any(parent => parent.Id == refreshedFolder.Id))
            {
                QueueIfPending(itemId);
            }
        }
    }

    private void QueueIfPending(Guid itemId)
    {
        if (_pendingItems.TryRemove(itemId, out _))
        {
            _readyItems.Writer.TryWrite(itemId);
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

        var job = await _translationCoordinator.EnqueueAsync(
            new TranslationRequest(
                itemId,
                sourceLanguage,
                targetLanguage,
                TranslationTrigger.LibraryAdded,
                configuration.OriginalAudioVolumeDuringTranslationPercent),
            cancellationToken).ConfigureAwait(false);
        _logger.LogInformation(
            "Automatic translation job {JobId} enqueued for item {ItemId}.",
            job.Id,
            itemId);
    }
}
