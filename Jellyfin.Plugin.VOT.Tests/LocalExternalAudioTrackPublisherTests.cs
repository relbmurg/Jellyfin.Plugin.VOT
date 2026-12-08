using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Infrastructure.Media;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class LocalExternalAudioTrackPublisherTests
{
    [Test]
    public async Task PublishAsync_CreatesExternalTrackWithoutChangingSource()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var sourcePath = Path.Combine(directory, "movie.mkv");
            await File.WriteAllBytesAsync(sourcePath, [1, 2, 3]);
            var itemId = Guid.NewGuid();
            var libraryManager = CreateLibraryManager(itemId, sourcePath);
            var publisher = new LocalExternalAudioTrackPublisher(libraryManager);

            await publisher.PublishAsync(itemId, "ru-RU", new MemoryStream([4, 5, 6]), CancellationToken.None);

            await Assert.That(await File.ReadAllBytesAsync(sourcePath)).IsEquivalentTo(new byte[] { 1, 2, 3 });
            await Assert.That(await File.ReadAllBytesAsync(Path.Combine(directory, "movie.ru-ru.mp3"))).IsEquivalentTo(new byte[] { 4, 5, 6 });
            await Assert.That(Directory.GetFiles(directory, ".jellyfin-vot-*.tmp").Length).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task PublishAsync_RefusesToOverwriteExistingExternalTrack()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var sourcePath = Path.Combine(directory, "movie.mkv");
            var outputPath = Path.Combine(directory, "movie.ru.mp3");
            await File.WriteAllBytesAsync(sourcePath, [1, 2, 3]);
            await File.WriteAllBytesAsync(outputPath, [7, 8, 9]);
            var itemId = Guid.NewGuid();
            var publisher = new LocalExternalAudioTrackPublisher(CreateLibraryManager(itemId, sourcePath));

            await Assert.ThrowsAsync<IOException>(async () =>
                await publisher.PublishAsync(itemId, "ru", new MemoryStream([4, 5, 6]), CancellationToken.None));

            await Assert.That(await File.ReadAllBytesAsync(outputPath)).IsEquivalentTo(new byte[] { 7, 8, 9 });
            await Assert.That(Directory.GetFiles(directory, ".jellyfin-vot-*.tmp").Length).IsEqualTo(0);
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
