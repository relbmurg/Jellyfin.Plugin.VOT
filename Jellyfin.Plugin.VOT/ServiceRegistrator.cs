using System;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;
using Jellyfin.Plugin.VOT.Infrastructure.Media;
using Jellyfin.Plugin.VOT.Infrastructure.Persistence;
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
        serviceCollection.AddHttpClient(nameof(GoogleDriveTemporaryAudioShare));
        serviceCollection.AddSingleton<GoogleDriveTemporaryAudioShare>();
        serviceCollection.AddSingleton<ITranslationJobStore, FileTranslationJobStore>();
        serviceCollection.AddSingleton<ITranslationMediaSource, JellyfinTranslationMediaSource>();
        serviceCollection.AddSingleton<GoogleOAuthVault>();
        serviceCollection.AddSingleton<GoogleDriveOAuthService>();
        serviceCollection.AddSingleton<IScheduledTask, GoogleAccessTokenRefreshTask>();
    }
}
