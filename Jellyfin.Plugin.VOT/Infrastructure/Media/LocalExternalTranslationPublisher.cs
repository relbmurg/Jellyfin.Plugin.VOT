using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.VOT.Infrastructure.Media;

/// <summary>
/// Publishes translated audio and optional subtitles beside their library item as sidecar files.
/// </summary>
public sealed class LocalExternalTranslationPublisher : IExternalTranslationPublisher
{
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalExternalTranslationPublisher"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides access to library items.</param>
    public LocalExternalTranslationPublisher(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
    }

    /// <inheritdoc />
    public async Task PublishAsync(
        Guid itemId,
        string targetLanguage,
        Stream translatedAudio,
        Stream? translatedSubtitles,
        CancellationToken cancellationToken)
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
        var sourceName = Path.GetFileNameWithoutExtension(sourcePath);
        var audioOutputPath = Path.Combine(directory, $"{sourceName}.{languageCode}.mp3");
        var subtitlesOutputPath = Path.Combine(directory, $"{sourceName}.{languageCode}.srt");
        if (string.Equals(sourcePath, audioOutputPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(sourcePath, subtitlesOutputPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The translated sidecar paths must not be the original media path.");
        }

        if (File.Exists(audioOutputPath))
        {
            throw new IOException($"An external audio track for language '{languageCode}' already exists: '{audioOutputPath}'.");
        }

        if (translatedSubtitles is not null && !translatedSubtitles.CanRead)
        {
            throw new ArgumentException("The translated subtitle stream must be readable.", nameof(translatedSubtitles));
        }

        if (translatedSubtitles is not null && File.Exists(subtitlesOutputPath))
        {
            throw new IOException($"External subtitles for language '{languageCode}' already exist: '{subtitlesOutputPath}'.");
        }

        var temporaryAudioPath = Path.Combine(directory, $".jellyfin-vot-{Guid.NewGuid():N}.audio.tmp");
        var temporarySubtitlesPath = Path.Combine(directory, $".jellyfin-vot-{Guid.NewGuid():N}.subtitles.tmp");
        try
        {
            await CopyToTemporaryFileAsync(translatedAudio, temporaryAudioPath, "translated audio", cancellationToken)
                .ConfigureAwait(false);
            if (translatedSubtitles is not null)
            {
                await CopyToTemporaryFileAsync(translatedSubtitles, temporarySubtitlesPath, "translated subtitles", cancellationToken)
                    .ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryAudioPath, audioOutputPath);
            if (translatedSubtitles is not null)
            {
                try
                {
                    File.Move(temporarySubtitlesPath, subtitlesOutputPath);
                }
                catch (Exception publicationException)
                {
                    try
                    {
                        File.Delete(audioOutputPath);
                    }
                    catch (Exception rollbackException)
                    {
                        throw new AggregateException(
                            "Subtitle publication failed and the translated audio sidecar could not be rolled back.",
                            publicationException,
                            rollbackException);
                    }

                    throw;
                }
            }
        }
        finally
        {
            if (File.Exists(temporaryAudioPath))
            {
                File.Delete(temporaryAudioPath);
            }

            if (File.Exists(temporarySubtitlesPath))
            {
                File.Delete(temporarySubtitlesPath);
            }
        }
    }

    private static async Task CopyToTemporaryFileAsync(
        Stream source,
        string temporaryPath,
        string artifactName,
        CancellationToken cancellationToken)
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
            await source.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            if (output.Length == 0)
            {
                throw new InvalidDataException($"The {artifactName} stream is empty.");
            }

            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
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
