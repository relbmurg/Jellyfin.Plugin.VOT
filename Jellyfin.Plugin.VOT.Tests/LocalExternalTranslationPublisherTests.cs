using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Infrastructure.Media;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class LocalExternalTranslationPublisherTests
{
    [Test]
    public async Task PublishAsync_CreatesAudioAndSubtitleSidecarsWithoutChangingSource()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var sourcePath = Path.Combine(directory, "movie.mkv");
            await File.WriteAllBytesAsync(sourcePath, [1, 2, 3]);
            var itemId = Guid.NewGuid();
            var libraryManager = CreateLibraryManager(itemId, sourcePath);
            var publisher = new LocalExternalTranslationPublisher(libraryManager, NullLogger<LocalExternalTranslationPublisher>.Instance);

            var subtitles = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("1\r\n00:00:00,000 --> 00:00:01,000\r\nHello\r\n\r\n"));
            await publisher.PublishAsync(itemId, "ru-RU", new MemoryStream([4, 5, 6]), subtitles, CancellationToken.None);

            await Assert.That(await File.ReadAllBytesAsync(sourcePath)).IsEquivalentTo(new byte[] { 1, 2, 3 });
            await Assert.That(await File.ReadAllBytesAsync(Path.Combine(directory, "movie.ru-ru.VoiceOver.mka"))).IsEquivalentTo(new byte[] { 4, 5, 6 });
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(directory, "movie.ru-ru.VoiceOver.srt"))).IsEqualTo("1\r\n00:00:00,000 --> 00:00:01,000\r\nHello\r\n\r\n");
            await Assert.That(Directory.GetFiles(directory, ".jellyfin-vot-*.tmp").Length).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task PublishAsync_OverwritesExistingTranslatedAudio()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var sourcePath = Path.Combine(directory, "movie.mkv");
            var audioPath = Path.Combine(directory, "movie.ru.VoiceOver.mka");
            await File.WriteAllBytesAsync(sourcePath, [1, 2, 3]);
            await File.WriteAllBytesAsync(audioPath, [7, 8, 9]);
            var itemId = Guid.NewGuid();
            var publisher = new LocalExternalTranslationPublisher(CreateLibraryManager(itemId, sourcePath), NullLogger<LocalExternalTranslationPublisher>.Instance);

            await publisher.PublishAsync(itemId, "ru", new MemoryStream([4, 5, 6]), null, CancellationToken.None);

            await Assert.That(await File.ReadAllBytesAsync(audioPath)).IsEquivalentTo(new byte[] { 4, 5, 6 });
            await Assert.That(Directory.GetFiles(directory, ".jellyfin-vot-*").Length).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task PublishAsync_UsesVoiceOverSubtitleSuffixAndOverwritesExistingSubtitle()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var sourcePath = Path.Combine(directory, "movie.mkv");
            var subtitlesPath = Path.Combine(directory, "movie.ru.srt");
            var voiceOverSubtitlesPath = Path.Combine(directory, "movie.ru.VoiceOver.srt");
            var audioPath = Path.Combine(directory, "movie.ru.VoiceOver.mka");
            await File.WriteAllBytesAsync(sourcePath, [1, 2, 3]);
            await File.WriteAllTextAsync(subtitlesPath, "existing subtitles");
            await File.WriteAllBytesAsync(audioPath, [7, 8, 9]);
            var itemId = Guid.NewGuid();
            var publisher = new LocalExternalTranslationPublisher(CreateLibraryManager(itemId, sourcePath), NullLogger<LocalExternalTranslationPublisher>.Instance);

            await publisher.PublishAsync(
                itemId,
                "ru",
                new MemoryStream([4, 5, 6]),
                new MemoryStream(System.Text.Encoding.UTF8.GetBytes("first translated subtitles")),
                CancellationToken.None);

            await Assert.That(await File.ReadAllTextAsync(subtitlesPath)).IsEqualTo("existing subtitles");
            await Assert.That(await File.ReadAllTextAsync(voiceOverSubtitlesPath)).IsEqualTo("first translated subtitles");
            await Assert.That(await File.ReadAllBytesAsync(audioPath)).IsEquivalentTo(new byte[] { 4, 5, 6 });

            await publisher.PublishAsync(
                itemId,
                "ru",
                new MemoryStream([7, 8, 9]),
                new MemoryStream(System.Text.Encoding.UTF8.GetBytes("updated translated subtitles")),
                CancellationToken.None);

            await Assert.That(await File.ReadAllTextAsync(subtitlesPath)).IsEqualTo("existing subtitles");
            await Assert.That(await File.ReadAllTextAsync(voiceOverSubtitlesPath)).IsEqualTo("updated translated subtitles");
            await Assert.That(await File.ReadAllBytesAsync(audioPath)).IsEquivalentTo(new byte[] { 7, 8, 9 });
            await Assert.That(Directory.GetFiles(directory, ".jellyfin-vot-*").Length).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static ILibraryManager CreateLibraryManager(Guid itemId, string path)
    {
        var item = Substitute.For<Movie>();
        item.Path.Returns(path);
        var libraryManager = Substitute.For<ILibraryManager>();
        libraryManager.GetItemById(itemId).Returns(item);
        return libraryManager;
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-publisher-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
