using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Contracts;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.VOT.Infrastructure.Media;

/// <summary>
/// Publishes translated audio and optional subtitles beside their library item as sidecar files.
/// </summary>
public sealed class LocalExternalTranslationPublisher : IExternalTranslationPublisher
{
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<LocalExternalTranslationPublisher> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalExternalTranslationPublisher"/> class.
    /// </summary>
    /// <param name="libraryManager">Provides access to library items.</param>
    /// <param name="logger">Logs sidecar publication progress.</param>
    public LocalExternalTranslationPublisher(
        ILibraryManager libraryManager,
        ILogger<LocalExternalTranslationPublisher> logger)
    {
        _libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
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
        var standardSubtitlesPath = Path.Combine(directory, $"{sourceName}.{languageCode}.srt");
        var markedSubtitlesPath = Path.Combine(directory, $"{sourceName}.{languageCode}.vot.srt");
        if (string.Equals(sourcePath, audioOutputPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(sourcePath, standardSubtitlesPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(sourcePath, markedSubtitlesPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The translated sidecar paths must not be the original media path.");
        }

        if (translatedSubtitles is not null && !translatedSubtitles.CanRead)
        {
            throw new ArgumentException("The translated subtitle stream must be readable.", nameof(translatedSubtitles));
        }

        var subtitlesOutputPath = File.Exists(markedSubtitlesPath) || File.Exists(standardSubtitlesPath)
            ? markedSubtitlesPath
            : standardSubtitlesPath;
        _logger.LogInformation(
            "Publishing translated sidecars for item {ItemId}: audio {AudioPath}, subtitles {SubtitlesPath}.",
            itemId,
            audioOutputPath,
            translatedSubtitles is null ? "not requested" : subtitlesOutputPath);
        var temporaryAudioPath = Path.Combine(directory, $".jellyfin-vot-{Guid.NewGuid():N}.audio.tmp");
        var temporarySubtitlesPath = Path.Combine(directory, $".jellyfin-vot-{Guid.NewGuid():N}.subtitles.tmp");
        var audioExisted = File.Exists(audioOutputPath);
        var subtitlesExisted = File.Exists(subtitlesOutputPath);
        var audioPublicationAttempted = false;
        var subtitlesPublicationAttempted = false;
        var backupAudioPath = Path.Combine(directory, $".jellyfin-vot-{Guid.NewGuid():N}.audio.bak");
        var backupSubtitlesPath = Path.Combine(directory, $".jellyfin-vot-{Guid.NewGuid():N}.subtitles.bak");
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
            if (audioExisted)
            {
                File.Copy(audioOutputPath, backupAudioPath);
            }

            if (translatedSubtitles is not null && subtitlesExisted)
            {
                File.Copy(subtitlesOutputPath, backupSubtitlesPath);
            }

            audioPublicationAttempted = true;
            File.Move(temporaryAudioPath, audioOutputPath, overwrite: true);
            if (translatedSubtitles is not null)
            {
                subtitlesPublicationAttempted = true;
                File.Move(temporarySubtitlesPath, subtitlesOutputPath, overwrite: true);
            }

            _logger.LogInformation("Translated sidecar publication completed for item {ItemId}.", itemId);
        }
        catch (Exception publicationException) when (audioPublicationAttempted || subtitlesPublicationAttempted)
        {
            try
            {
                if (subtitlesPublicationAttempted)
                {
                    RestorePublishedFile(subtitlesOutputPath, backupSubtitlesPath, subtitlesExisted);
                }

                if (audioPublicationAttempted)
                {
                    RestorePublishedFile(audioOutputPath, backupAudioPath, audioExisted);
                }
            }
            catch (Exception rollbackException)
            {
                throw new AggregateException(
                    "Sidecar publication failed and the previous sidecar files could not be restored.",
                    publicationException,
                    rollbackException);
            }

            throw;
        }
        finally
        {
            DeleteTemporaryFile(temporaryAudioPath);
            DeleteTemporaryFile(temporarySubtitlesPath);
            DeleteTemporaryFile(backupAudioPath);
            DeleteTemporaryFile(backupSubtitlesPath);
        }
    }

    private static void RestorePublishedFile(string outputPath, string backupPath, bool existed)
    {
        if (existed)
        {
            File.Copy(backupPath, outputPath, overwrite: true);
        }
        else if (File.Exists(outputPath))
        {
            File.Delete(outputPath);
        }
    }

    private static void DeleteTemporaryFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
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
