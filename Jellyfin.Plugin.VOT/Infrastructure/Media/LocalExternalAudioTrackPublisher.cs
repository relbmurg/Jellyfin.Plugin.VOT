using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.VOT.Infrastructure.Media;

/// <summary>
/// Publishes translated audio beside its library item as an external MP3 track.
/// </summary>
public sealed class LocalExternalAudioTrackPublisher : IExternalAudioTrackPublisher
{
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalExternalAudioTrackPublisher"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides access to library items.</param>
    public LocalExternalAudioTrackPublisher(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
    }

    /// <inheritdoc />
    public async Task PublishAsync(Guid itemId, string targetLanguage, Stream translatedAudio, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(translatedAudio);
        if (!translatedAudio.CanRead)
        {
            throw new ArgumentException("The translated audio stream must be readable.", nameof(translatedAudio));
        }

        var languageCode = NormalizeLanguageCode(targetLanguage);
        cancellationToken.ThrowIfCancellationRequested();

        var item = _libraryManager.GetItemById(itemId)
            ?? throw new FileNotFoundException($"Library item {itemId} was not found.");
        if (string.IsNullOrWhiteSpace(item.Path) || !Path.IsPathFullyQualified(item.Path))
        {
            throw new NotSupportedException("External audio publication requires a media item with an absolute local file path.");
        }

        var sourcePath = Path.GetFullPath(item.Path);
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("The library item's media file was not found.", sourcePath);
        }

        var directory = Path.GetDirectoryName(sourcePath)
            ?? throw new InvalidOperationException("The library item's media file has no parent directory.");
        var outputPath = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(sourcePath)}.{languageCode}.mp3");
        if (string.Equals(sourcePath, outputPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The translated audio path must not be the original media path.");
        }

        if (File.Exists(outputPath))
        {
            throw new IOException($"An external audio track for language '{languageCode}' already exists: '{outputPath}'.");
        }

        var temporaryPath = Path.Combine(directory, $".jellyfin-vot-{Guid.NewGuid():N}.tmp");
        try
        {
            var output = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using (output.ConfigureAwait(false))
            {
                await translatedAudio.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                if (output.Length == 0)
                {
                    throw new InvalidDataException("The translated audio stream is empty.");
                }

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, outputPath);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static string NormalizeLanguageCode(string targetLanguage)
    {
        if (string.IsNullOrWhiteSpace(targetLanguage))
        {
            throw new ArgumentException("A target language code is required.", nameof(targetLanguage));
        }

        var normalized = targetLanguage.Trim().Replace('_', '-');
        if (normalized.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
        {
            throw new ArgumentException("The target language code contains invalid characters.", nameof(targetLanguage));
        }

        if (normalized[0] == '-' || normalized[^1] == '-')
        {
            throw new ArgumentException("The target language code is invalid.", nameof(targetLanguage));
        }

        return normalized.ToLowerInvariant();
    }
}
