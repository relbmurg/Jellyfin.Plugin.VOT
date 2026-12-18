using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Configuration;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Media;
using Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;

namespace Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;

/// <summary>
/// Selects the configured cloud provider for temporary translation media.
/// </summary>
public sealed class TemporaryMediaShareSelector : ITemporaryMediaShare
{
    private readonly GoogleDriveTemporaryMediaShare _googleDriveShare;
    private readonly YandexDiskTemporaryMediaShare _yandexDiskShare;

    /// <summary>
    /// Initializes a new instance of the <see cref="TemporaryMediaShareSelector"/> class.
    /// </summary>
    /// <param name="googleDriveShare">The Google Drive implementation.</param>
    /// <param name="yandexDiskShare">The Yandex Disk implementation.</param>
    public TemporaryMediaShareSelector(
        GoogleDriveTemporaryMediaShare googleDriveShare,
        YandexDiskTemporaryMediaShare yandexDiskShare)
    {
        _googleDriveShare = googleDriveShare ?? throw new ArgumentNullException(nameof(googleDriveShare));
        _yandexDiskShare = yandexDiskShare ?? throw new ArgumentNullException(nameof(yandexDiskShare));
    }

    /// <inheritdoc />
    public Task<TranslationResult> ProcessWithTemporaryShareAsync(
        Stream media,
        Func<Uri, CancellationToken, Task<TranslationResult>> processSharedMediaAsync,
        CancellationToken cancellationToken)
    {
        var configuration = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("The VOT plugin configuration is unavailable.");
        return configuration.TemporaryStorageProvider switch
        {
            TemporaryStorageProviders.GoogleDrive => _googleDriveShare.ProcessWithTemporaryShareAsync(media, processSharedMediaAsync, cancellationToken),
            TemporaryStorageProviders.YandexDisk => _yandexDiskShare.ProcessWithTemporaryShareAsync(media, processSharedMediaAsync, cancellationToken),
            _ => throw new InvalidOperationException($"Unsupported temporary storage provider '{configuration.TemporaryStorageProvider}'.")
        };
    }
}
