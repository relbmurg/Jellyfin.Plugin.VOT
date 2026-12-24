using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Infrastructure.Yandex;
using Microsoft.Extensions.Logging.Abstractions;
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
        var client = new YandexVoiceOverClient(httpClientFactory, NullLogger<YandexVoiceOverClient>.Instance);

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await client.TranslateAsync(
                new Uri("http://example.invalid/video.mp4"),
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
        var client = new YandexVoiceOverClient(httpClientFactory, NullLogger<YandexVoiceOverClient>.Instance);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await client.TranslateAsync(
                new Uri("https://example.invalid/video.mp4"),
                TimeSpan.FromHours(4) + TimeSpan.FromSeconds(1),
                "en",
                "ru",
                CancellationToken.None));

        httpClientFactory.DidNotReceive().CreateClient(Arg.Any<string>());
    }

    [Test]
    public async Task TranslateAsync_ReturnsTranslatedAudioAndSrtSubtitles()
    {
        using var httpClient = new HttpClient(new YandexResponseHandler(includeSubtitleCue: true));
        var httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(httpClient);
        var client = new YandexVoiceOverClient(httpClientFactory, NullLogger<YandexVoiceOverClient>.Instance);

        using var result = await client.TranslateAsync(
            new Uri("https://example.invalid/video.mp4"),
            TimeSpan.FromMinutes(2),
            "en",
            "ru",
            CancellationToken.None);

        await Assert.That(result.Audio.Length).IsGreaterThan(1024);
        await Assert.That(result.Subtitles).IsNotNull();
        using var subtitles = new StreamReader(result.Subtitles!);
        await Assert.That(await subtitles.ReadToEndAsync()).IsEqualTo("1\r\n00:00:01,000 --> 00:00:02,500\r\nHello\r\n\r\n");
    }

    [Test]
    public async Task TranslateAsync_FormatsFractionalSubtitleTimestampsAsSrt()
    {
        using var httpClient = new HttpClient(new YandexResponseHandler(includeSubtitleCue: true, fractionalSubtitleCue: true));
        var httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(httpClient);
        var client = new YandexVoiceOverClient(httpClientFactory, NullLogger<YandexVoiceOverClient>.Instance);

        using var result = await client.TranslateAsync(
            new Uri("https://example.invalid/video.mp4"),
            TimeSpan.FromMinutes(2),
            "en",
            "ru",
            CancellationToken.None);

        await Assert.That(result.Subtitles).IsNotNull();
        using var subtitles = new StreamReader(result.Subtitles!);
        await Assert.That(await subtitles.ReadToEndAsync()).IsEqualTo("1\r\n00:00:32,820 --> 00:00:34,560\r\nЯ тут подумала.\r\n\r\n");
    }

    [Test]
    public async Task TranslateAsync_ReturnsAudioWhenSubtitlesHaveNoCues()
    {
        using var httpClient = new HttpClient(new YandexResponseHandler(includeSubtitleCue: false));
        var httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(httpClient);
        var client = new YandexVoiceOverClient(httpClientFactory, NullLogger<YandexVoiceOverClient>.Instance);

        using var result = await client.TranslateAsync(
            new Uri("https://example.invalid/video.mp4"),
            TimeSpan.FromMinutes(2),
            "en",
            "ru",
            CancellationToken.None);

        await Assert.That(result.Audio.Length).IsGreaterThan(1024);
        await Assert.That(result.Subtitles).IsNull();
    }

    private sealed class YandexResponseHandler(bool includeSubtitleCue, bool fractionalSubtitleCue = false) : HttpMessageHandler
    {
        private static readonly byte[] Audio = CreateAudio();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath;
            var content = path switch
            {
                "/session/create" => CreateContent([0x0a, 0x06, .. Encoding.UTF8.GetBytes("secret"), 0x10, 0x90, 0x1c]),
                "/video-translation/translate" => CreateContent(EncodeTranslationResponse()),
                "/video-subtitles/get-subtitles" => CreateContent(EncodeSubtitleResponse()),
                "/audio.mp3" => new ByteArrayContent(Audio),
                "/subtitles.json" => new ByteArrayContent(Encoding.UTF8.GetBytes(includeSubtitleCue
                    ? fractionalSubtitleCue
                        ? """{"subtitles":[{"text":"Я тут подумала.","startMs":32820.0,"durationMs":1740.0,"speakerId":"1"}]}"""
                        : """{"subtitles":[{"startMs":1000,"durationMs":1500,"text":"Hello"}]}"""
                    : """{"subtitles":[]}""")),
                _ => new ByteArrayContent([])
            };

            if (path == "/audio.mp3")
            {
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/mpeg");
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = content,
                RequestMessage = request
            });
        }

        private static byte[] CreateAudio()
        {
            var audio = new byte[1200];
            "ID3"u8.CopyTo(audio);
            return audio;
        }

        private static ByteArrayContent CreateContent(byte[] bytes) => new(bytes);

        private static byte[] EncodeTranslationResponse()
        {
            using var stream = new MemoryStream();
            WriteString(stream, 1, "https://example.invalid/audio.mp3");
            WriteVarInt(stream, 4 << 3);
            WriteVarInt(stream, 1);
            return stream.ToArray();
        }

        private static byte[] EncodeSubtitleResponse()
        {
            using var subtitle = new MemoryStream();
            WriteString(subtitle, 1, "en");
            WriteString(subtitle, 2, "https://example.invalid/original.json");
            WriteString(subtitle, 4, "ru");
            WriteString(subtitle, 5, "https://example.invalid/subtitles.json");
            var entry = subtitle.ToArray();
            using var response = new MemoryStream();
            WriteVarInt(response, (2 << 3) | 2);
            WriteVarInt(response, (ulong)entry.Length);
            response.Write(entry);
            return response.ToArray();
        }

        private static void WriteString(Stream stream, int field, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            WriteVarInt(stream, (ulong)((field << 3) | 2));
            WriteVarInt(stream, (ulong)bytes.Length);
            stream.Write(bytes);
        }

        private static void WriteVarInt(Stream stream, ulong value)
        {
            while (value >= 0x80)
            {
                stream.WriteByte((byte)(value | 0x80));
                value >>= 7;
            }

            stream.WriteByte((byte)value);
        }
    }
}
