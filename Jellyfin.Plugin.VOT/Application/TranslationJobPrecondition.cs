using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Configuration;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Media;
using Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;
using Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.VOT.Application;

/// <summary>
/// Validates the selected cloud provider's authorization and library directory settings for translation jobs.
/// </summary>
public sealed class TranslationJobPrecondition : ITranslationJobPrecondition
{
    private readonly ILibraryManager _libraryManager;
    private readonly GoogleDriveOAuthService _googleDriveOAuthService;
    private readonly YandexDiskOAuthService _yandexDiskOAuthService;

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationJobPrecondition"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides access to media library items and folders.</param>
    /// <param name="googleDriveOAuthService">Provides the current Google Drive authorization status.</param>
    /// <param name="yandexDiskOAuthService">Provides the current Yandex Disk authorization status.</param>
    public TranslationJobPrecondition(
        ILibraryManager libraryManager,
        GoogleDriveOAuthService googleDriveOAuthService,
        YandexDiskOAuthService yandexDiskOAuthService)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
        _googleDriveOAuthService = googleDriveOAuthService ?? throw new ArgumentNullException(nameof(googleDriveOAuthService));
        _yandexDiskOAuthService = yandexDiskOAuthService ?? throw new ArgumentNullException(nameof(yandexDiskOAuthService));
    }

    /// <inheritdoc />
    public async Task EnsureCanProcessAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var configuration = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
        switch (configuration.TemporaryStorageProvider)
        {
            case TemporaryStorageProviders.GoogleDrive:
                var googleStatus = await _googleDriveOAuthService.GetStatusAsync(cancellationToken).ConfigureAwait(false);
                if (!googleStatus.IsConfigured || !googleStatus.IsAuthorized)
                {
                    throw new InvalidOperationException("Google Drive is not configured and authorized. Connect Google Drive before queuing translation jobs.");
                }

                break;
            case TemporaryStorageProviders.YandexDisk:
                var yandexStatus = await _yandexDiskOAuthService.GetStatusAsync(cancellationToken).ConfigureAwait(false);
                if (!yandexStatus.IsConfigured || !yandexStatus.IsAuthorized)
                {
                    throw new InvalidOperationException("Yandex Disk is not configured and authorized. Connect Yandex Disk before queuing translation jobs.");
                }

                break;
            default:
                throw new InvalidOperationException($"Unsupported temporary storage provider '{configuration.TemporaryStorageProvider}'.");
        }

        if (!LibraryTranslationScopeMatcher.IsAllowed(_libraryManager, configuration, itemId))
        {
            throw new InvalidOperationException("The media item's current path is not selected for translation in its library settings.");
        }
    }
}
