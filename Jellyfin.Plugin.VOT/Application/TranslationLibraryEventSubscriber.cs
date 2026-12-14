using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Data.Events;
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
    private readonly AutomaticTranslationEnqueuer _automaticTranslationEnqueuer;
    private readonly ILogger<TranslationLibraryEventSubscriber> _logger;
    private readonly ConcurrentDictionary<Guid, byte> _pendingItems = new();
    private readonly Channel<Guid> _readyItems = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationLibraryEventSubscriber"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides Jellyfin library events.</param>
    /// <param name="providerManager">Provides metadata refresh events.</param>
    /// <param name="automaticTranslationEnqueuer">Checks and enqueues eligible media items.</param>
    /// <param name="logger">The logger.</param>
    public TranslationLibraryEventSubscriber(
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        AutomaticTranslationEnqueuer automaticTranslationEnqueuer,
        ILogger<TranslationLibraryEventSubscriber> logger)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
        _providerManager = providerManager ?? throw new ArgumentNullException(nameof(providerManager));
        _automaticTranslationEnqueuer = automaticTranslationEnqueuer ?? throw new ArgumentNullException(nameof(automaticTranslationEnqueuer));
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
        if (!configuration.TranslateWhenMediaAdded)
        {
            return;
        }

        await _automaticTranslationEnqueuer.EnqueueIfEligibleAsync(
            itemId,
            TranslationTrigger.LibraryAdded,
            cancellationToken).ConfigureAwait(false);
    }
}
