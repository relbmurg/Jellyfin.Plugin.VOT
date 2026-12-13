using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Media;
using Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.VOT.Application;

/// <summary>
/// Validates Google Drive authorization and current library directory settings for translation jobs.
/// </summary>
public sealed class TranslationJobPrecondition : ITranslationJobPrecondition
{
    private readonly ILibraryManager _libraryManager;
    private readonly GoogleDriveOAuthService _googleDriveOAuthService;

    /// <summary>
    /// Initializes a new instance of the <see cref="TranslationJobPrecondition"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides access to media library items and folders.</param>
    /// <param name="googleDriveOAuthService">Provides the current Google Drive authorization status.</param>
    public TranslationJobPrecondition(ILibraryManager libraryManager, GoogleDriveOAuthService googleDriveOAuthService)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
        _googleDriveOAuthService = googleDriveOAuthService ?? throw new ArgumentNullException(nameof(googleDriveOAuthService));
    }

    /// <inheritdoc />
    public async Task EnsureCanProcessAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var googleStatus = await _googleDriveOAuthService.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        if (!googleStatus.IsConfigured || !googleStatus.IsAuthorized)
        {
            throw new InvalidOperationException("Google Drive is not configured and authorized. Connect Google Drive before queuing translation jobs.");
        }

        var configuration = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
        if (!LibraryTranslationScopeMatcher.IsAllowed(_libraryManager, configuration, itemId))
        {
            throw new InvalidOperationException("The media item's current path is not selected for translation in its library settings.");
        }
    }
}
