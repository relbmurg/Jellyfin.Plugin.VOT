using System;
using System.Threading;
using Jellyfin.Plugin.VOT.Application;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;
using Jellyfin.Plugin.VOT.Infrastructure.Media;
using Jellyfin.Plugin.VOT.Infrastructure.Persistence;
using Jellyfin.Plugin.VOT.Infrastructure.Yandex;
using Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;
using Jellyfin.Plugin.VOT.Tasks;
using JetBrains.Annotations;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.VOT;

/// <summary>
/// Registers VOT translation services with Jellyfin.
/// </summary>
[UsedImplicitly]
public sealed class ServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        ArgumentNullException.ThrowIfNull(serviceCollection);
        ArgumentNullException.ThrowIfNull(applicationHost);
        serviceCollection.AddHttpClient(nameof(GoogleDriveOAuthService));
        serviceCollection.AddHttpClient(nameof(GoogleDriveTemporaryMediaShare));
        serviceCollection.AddHttpClient(nameof(YandexDiskOAuthService));
        serviceCollection.AddHttpClient(nameof(YandexDiskTemporaryMediaShare), client => client.Timeout = Timeout.InfiniteTimeSpan);
        serviceCollection.AddHttpClient(nameof(YandexVoiceOverClient), client => client.Timeout = Timeout.InfiniteTimeSpan);
        serviceCollection.AddSingleton<IYandexVoiceOverClient, YandexVoiceOverClient>();
        serviceCollection.AddSingleton<GoogleDriveTemporaryMediaShare>();
        serviceCollection.AddSingleton<YandexDiskTemporaryMediaShare>();
        serviceCollection.AddSingleton<ITemporaryMediaShare, TemporaryMediaShareSelector>();
        serviceCollection.AddSingleton<ITranslationJobStore, FileTranslationJobStore>();
        serviceCollection.AddSingleton<ITranslationMediaSource, JellyfinTranslationMediaSource>();
        serviceCollection.AddSingleton<IExternalTranslationPublisher, LocalExternalTranslationPublisher>();
        serviceCollection.AddSingleton<AutomaticTranslationEnqueuer>();
        serviceCollection.AddSingleton<TranslationCandidateQuery>();
        serviceCollection.AddSingleton<TranslationCandidateCache>();
        serviceCollection.AddSingleton<ITranslationJobPrecondition, TranslationJobPrecondition>();
        serviceCollection.AddSingleton<ITranslationJobHandler, TranslationJobHandler>();
        serviceCollection.AddSingleton<ITranslationQueueProcessor, TranslationQueueProcessor>();
        serviceCollection.AddSingleton<ITranslationCoordinator, TranslationCoordinator>();
        serviceCollection.AddHostedService<TranslationLibraryEventSubscriber>();
        serviceCollection.AddSingleton<GoogleOAuthVault>();
        serviceCollection.AddSingleton<GoogleDriveOAuthService>();
        serviceCollection.AddSingleton<YandexOAuthVault>();
        serviceCollection.AddSingleton<YandexDiskOAuthService>();
        serviceCollection.AddSingleton<IScheduledTask, OAuthTokenRefreshTask>();
        serviceCollection.AddSingleton<IScheduledTask, TranslationQueueTask>();
        serviceCollection.AddSingleton<IScheduledTask, LibraryTranslationScanTask>();
        serviceCollection.AddSingleton<IScheduledTask, TranslationCandidateCacheTask>();
    }
}
