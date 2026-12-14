using System;
using System.IO;
using System.Xml.Serialization;
using Jellyfin.Plugin.VOT.Configuration;
using Jellyfin.Plugin.VOT.Domain.Media;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class LibraryTranslationScopeMatcherTests
{
    [Test]
    public async Task PluginConfiguration_SerializesAndDeserializesLibraryScopes()
    {
        var configuration = CreateConfiguration("library-id", "C:\\Media\\Movies", "D:\\Films");
        var serializer = new XmlSerializer(typeof(PluginConfiguration));
        using var writer = new StringWriter();
        serializer.Serialize(writer, configuration);

        using var reader = new StringReader(writer.ToString());
        var restored = (PluginConfiguration)serializer.Deserialize(reader)!;

        await Assert.That(restored.LibraryScopes).Count().IsEqualTo(1);
        await Assert.That(restored.LibraryScopes[0].AllowedDirectories).Count().IsEqualTo(2);
        await Assert.That(restored.TranslateWhenMediaAdded).IsTrue();
        await Assert.That(restored.AutomaticallyScanLibrary).IsFalse();
    }

    [Test]
    public async Task IsAllowed_AcceptsItemInOneOfMultipleAllowedDirectories()
    {
        var root = CreateTemporaryDirectory();
        var first = Path.Combine(root, "first");
        var second = Path.Combine(root, "second");
        var itemPath = Path.Combine(second, "movie.mkv");
        var libraryId = Guid.NewGuid();
        var (manager, itemId) = CreateManager(itemPath, libraryId, root);
        var configuration = CreateConfiguration(libraryId.ToString(), first, second);

        await Assert.That(LibraryTranslationScopeMatcher.IsAllowed(manager, configuration, itemId)).IsTrue();

        Directory.Delete(root, recursive: true);
    }

    [Test]
    public async Task IsAllowed_RejectsSiblingWithSharedPrefix()
    {
        var root = CreateTemporaryDirectory();
        var allowed = Path.Combine(root, "Movies");
        var rejected = Path.Combine(root, "MoviesArchive");
        var itemPath = Path.Combine(rejected, "movie.mkv");
        var libraryId = Guid.NewGuid();
        var (manager, itemId) = CreateManager(itemPath, libraryId, root);
        var configuration = CreateConfiguration(libraryId.ToString(), allowed);

        await Assert.That(LibraryTranslationScopeMatcher.IsAllowed(manager, configuration, itemId)).IsFalse();

        Directory.Delete(root, recursive: true);
    }

    [Test]
    public async Task IsAllowed_RejectsUnsupportedLibraryTypeEvenWhenDirectoryIsEnabled()
    {
        var root = CreateTemporaryDirectory();
        var libraryId = Guid.NewGuid();
        var (manager, itemId) = CreateManager(Path.Combine(root, "video.mkv"), libraryId, root, CollectionTypeOptions.music);
        var configuration = CreateConfiguration(libraryId.ToString(), root);

        await Assert.That(LibraryTranslationScopeMatcher.IsAllowed(manager, configuration, itemId)).IsFalse();

        Directory.Delete(root, recursive: true);
    }

    [Test]
    public async Task IsSupportedLibrary_AcceptsMoviesTvShowsAndMixedLibraries()
    {
        foreach (var collectionType in new[]
        {
            CollectionTypeOptions.movies,
            CollectionTypeOptions.tvshows,
            CollectionTypeOptions.mixed
        })
        {
            await Assert.That(LibraryTranslationScopeMatcher.IsSupportedLibrary(new VirtualFolderInfo { CollectionType = collectionType }))
                .IsTrue();
        }
    }

    [Test]
    public async Task IsAllowed_UsesLibrarySpecificScope()
    {
        var root = CreateTemporaryDirectory();
        var itemPath = Path.Combine(root, "movie.mkv");
        var firstLibraryId = Guid.NewGuid();
        var secondLibraryId = Guid.NewGuid();
        var (manager, itemId) = CreateManager(itemPath, firstLibraryId, root);
        var configuration = CreateConfiguration(secondLibraryId.ToString(), root);

        await Assert.That(LibraryTranslationScopeMatcher.IsAllowed(manager, configuration, itemId)).IsFalse();

        Directory.Delete(root, recursive: true);
    }

    private static (ILibraryManager Manager, Guid ItemId) CreateManager(
        string itemPath,
        Guid libraryId,
        string libraryRoot,
        CollectionTypeOptions collectionType = CollectionTypeOptions.movies)
    {
        var itemId = Guid.NewGuid();
        var item = Substitute.For<Movie>();
        item.Path.Returns(itemPath);

        var folder = new VirtualFolderInfo
        {
            ItemId = libraryId.ToString(),
            Name = "Test library",
            Locations = [libraryRoot],
            CollectionType = collectionType
        };

        var manager = Substitute.For<ILibraryManager>();
        manager.GetItemById(itemId).Returns(item);
        manager.GetVirtualFolders().Returns([folder]);
        return (manager, itemId);
    }

    private static PluginConfiguration CreateConfiguration(string libraryId, params string[] allowedDirectories)
    {
        return new PluginConfiguration
        {
            LibraryScopes =
            [
                new LibraryTranslationScope
                {
                    LibraryId = libraryId,
                    AllowedDirectories = [.. allowedDirectories]
                }
            ]
        };
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-scope-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
