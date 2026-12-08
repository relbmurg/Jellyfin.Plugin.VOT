using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Infrastructure.Yandex;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class YandexVoiceOverClientTests
{
    [Test]
    public async Task TranslateAsync_RejectsNonHttpsSourceBeforeMakingRequests()
    {
        var httpClientFactory = Substitute.For<IHttpClientFactory>();
        var client = new YandexVoiceOverClient(httpClientFactory);

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await client.TranslateAsync(
                new Uri("http://example.invalid/audio.wav"),
                TimeSpan.FromMinutes(2),
                "en",
                "ru",
                CancellationToken.None));

        httpClientFactory.DidNotReceive().CreateClient(Arg.Any<string>());
    }

    [Test]
    public async Task TranslateAsync_RejectsMediaLongerThanFourHoursBeforeMakingRequests()
    {
        var httpClientFactory = Substitute.For<IHttpClientFactory>();
        var client = new YandexVoiceOverClient(httpClientFactory);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await client.TranslateAsync(
                new Uri("https://example.invalid/audio.wav"),
                TimeSpan.FromHours(4) + TimeSpan.FromSeconds(1),
                "en",
                "ru",
                CancellationToken.None));

        httpClientFactory.DidNotReceive().CreateClient(Arg.Any<string>());
    }
}
