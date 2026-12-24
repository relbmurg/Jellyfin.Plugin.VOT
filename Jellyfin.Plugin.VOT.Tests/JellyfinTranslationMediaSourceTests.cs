using System;
using Jellyfin.Plugin.VOT.Infrastructure.Media;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class JellyfinTranslationMediaSourceTests
{
    [Test]
    public async Task GetAudioTracksAsync_UsesAudioOrdinalsWhenOtherStreamsArePresent()
    {
        var itemId = Guid.NewGuid();
        var item = Substitute.For<Movie>();
        item.GetMediaStreams().Returns(
        [
            new MediaStream { Index = 0, Type = MediaStreamType.Video },
            new MediaStream { Index = 1, Type = MediaStreamType.Audio, Language = "en", IsDefault = true, Channels = 8, ChannelLayout = "7.1" },
            new MediaStream { Index = 2, Type = MediaStreamType.Subtitle, IsExternal = true },
            new MediaStream { Index = 3, Type = MediaStreamType.Audio, Language = "fr" },
            new MediaStream { Index = 4, Type = MediaStreamType.Audio, Language = "de", IsExternal = true }
        ]);
        var libraryManager = Substitute.For<ILibraryManager>();
        libraryManager.GetItemById(itemId).Returns(item);
        var mediaSource = new JellyfinTranslationMediaSource(libraryManager, Substitute.For<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>());

        var tracks = await mediaSource.GetAudioTracksAsync(itemId, default);

        await Assert.That(tracks.Select(track => track.Index).ToArray()).IsEquivalentTo([0, 1, 2]);
        await Assert.That(tracks.Select(track => track.Language ?? string.Empty).ToArray()).IsEquivalentTo(["en", "fr", "de"]);
        await Assert.That(tracks[0].Channels).IsEqualTo(8);
        await Assert.That(tracks[0].ChannelLayout).IsEqualTo("7.1");
    }
}
