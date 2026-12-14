using Jellyfin.Plugin.VOT.Application;
using Jellyfin.Plugin.VOT.Contracts;
using Jellyfin.Plugin.VOT.Domain.Jobs;
using Jellyfin.Plugin.VOT.Domain.Media;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class TranslationJobHandlerTests
{
    [Test]
    public async Task ExecuteAsync_UsesDefaultTrackMatchingConfiguredLanguage()
    {
        var mediaSource = new FakeMediaSource(
        [
            new MediaAudioTrack(0, "en-US", false, TimeSpan.FromMinutes(2)),
            new MediaAudioTrack(1, "fr", true, TimeSpan.FromMinutes(2)),
            new MediaAudioTrack(2, "en-GB", true, TimeSpan.FromMinutes(2))
        ]);
        var voiceOverClient = new FakeVoiceOverClient();
        var publisher = new FakeAudioTrackPublisher();
        var handler = CreateHandler(mediaSource, voiceOverClient, publisher);

        await handler.ExecuteAsync(CreateJob("en-GB", "ru-RU", 35), CancellationToken.None);

        await Assert.That(mediaSource.OpenedTrackIndex).IsEqualTo(2);
        await Assert.That(mediaSource.MixedTrackIndex).IsEqualTo(2);
        await Assert.That(mediaSource.OriginalVolumeDuringTranslationPercent).IsEqualTo(35);
        await Assert.That(voiceOverClient.SourceLanguage).IsEqualTo("en-GB");
        await Assert.That(voiceOverClient.TargetLanguage).IsEqualTo("ru-RU");
        await Assert.That(voiceOverClient.MediaDuration).IsEqualTo(TimeSpan.FromMinutes(2));
        await Assert.That(publisher.TargetLanguage).IsEqualTo("ru-RU");
        await Assert.That(Convert.ToHexString(publisher.PublishedBytes ?? [])).IsEqualTo("040506");
        await Assert.That(publisher.PublishedSubtitleBytes).IsNotNull();
    }

    [Test]
    public async Task ExecuteAsync_UsesFirstSourceTrackWhenNoneIsDefault()
    {
        var mediaSource = new FakeMediaSource(
        [
            new MediaAudioTrack(4, "fr", true, TimeSpan.FromMinutes(2)),
            new MediaAudioTrack(7, "en", false, TimeSpan.FromMinutes(2)),
            new MediaAudioTrack(9, "en", false, TimeSpan.FromMinutes(2))
        ]);
        var publisher = new FakeAudioTrackPublisher();
        var handler = CreateHandler(mediaSource, new FakeVoiceOverClient(), publisher);

        await handler.ExecuteAsync(CreateJob("en", "ru"), CancellationToken.None);

        await Assert.That(mediaSource.OpenedTrackIndex).IsEqualTo(7);
        await Assert.That(publisher.PublishCount).IsEqualTo(1);
    }

    [Test]
    public async Task ExecuteAsync_AutomaticSourceUsesSupportedDefaultTrack()
    {
        var mediaSource = new FakeMediaSource(
        [
            new MediaAudioTrack(0, "en", false, TimeSpan.FromMinutes(2)),
            new MediaAudioTrack(1, "es", true, TimeSpan.FromMinutes(2)),
            new MediaAudioTrack(2, "ru", true, TimeSpan.FromMinutes(2))
        ]);
        var voiceOverClient = new FakeVoiceOverClient();
        var handler = CreateHandler(mediaSource, voiceOverClient, new FakeAudioTrackPublisher());

        await handler.ExecuteAsync(CreateJob("auto", "ru"), CancellationToken.None);

        await Assert.That(mediaSource.OpenedTrackIndex).IsEqualTo(1);
        await Assert.That(voiceOverClient.SourceLanguage).IsEqualTo("es");
    }

    [Test]
    public async Task ExecuteAsync_AutomaticSourceFallsBackToFirstSupportedWhenDefaultIsUnsupported()
    {
        var mediaSource = new FakeMediaSource(
        [
            new MediaAudioTrack(0, "ru", true, TimeSpan.FromMinutes(2)),
            new MediaAudioTrack(1, "zh-CN", false, TimeSpan.FromMinutes(2)),
            new MediaAudioTrack(2, "en", false, TimeSpan.FromMinutes(2))
        ]);
        var voiceOverClient = new FakeVoiceOverClient();
        var handler = CreateHandler(mediaSource, voiceOverClient, new FakeAudioTrackPublisher());

        await handler.ExecuteAsync(CreateJob("auto", "ru"), CancellationToken.None);

        await Assert.That(mediaSource.OpenedTrackIndex).IsEqualTo(1);
        await Assert.That(voiceOverClient.SourceLanguage).IsEqualTo("zh-CN");
    }

    [Test]
    public async Task ExecuteAsync_SkipsAutomaticTranslationWhenTargetLanguageTrackAlreadyExists()
    {
        var mediaSource = new FakeMediaSource([new MediaAudioTrack(0, "ru-RU", true)]);
        var publisher = new FakeAudioTrackPublisher();
        var handler = CreateHandler(mediaSource, new FakeVoiceOverClient(), publisher);

        await handler.ExecuteAsync(CreateJob("en", "ru", trigger: TranslationTrigger.LibraryAdded), CancellationToken.None);

        await Assert.That(mediaSource.OpenedTrackIndex).IsNull();
        await Assert.That(publisher.PublishCount).IsEqualTo(0);
    }

    [Test]
    public async Task ExecuteAsync_SkipsLibraryScanTranslationWhenTargetLanguageTrackAlreadyExists()
    {
        var mediaSource = new FakeMediaSource([new MediaAudioTrack(0, "ru-RU", true)]);
        var publisher = new FakeAudioTrackPublisher();
        var handler = CreateHandler(mediaSource, new FakeVoiceOverClient(), publisher);

        await handler.ExecuteAsync(CreateJob("en", "ru", trigger: TranslationTrigger.LibraryScan), CancellationToken.None);

        await Assert.That(mediaSource.OpenedTrackIndex).IsNull();
        await Assert.That(publisher.PublishCount).IsEqualTo(0);
    }

    [Test]
    public async Task ExecuteAsync_ReprocessesManualTranslationWhenTargetLanguageTrackAlreadyExists()
    {
        var mediaSource = new FakeMediaSource(
        [
            new MediaAudioTrack(0, "en", true, TimeSpan.FromMinutes(2)),
            new MediaAudioTrack(1, "ru", false, TimeSpan.FromMinutes(2))
        ]);
        var publisher = new FakeAudioTrackPublisher();
        var handler = CreateHandler(mediaSource, new FakeVoiceOverClient(), publisher);

        await handler.ExecuteAsync(CreateJob("en", "ru"), CancellationToken.None);

        await Assert.That(mediaSource.OpenedTrackIndex).IsEqualTo(0);
        await Assert.That(mediaSource.MixedTrackIndex).IsEqualTo(0);
        await Assert.That(publisher.PublishCount).IsEqualTo(1);
    }

    [Test]
    public async Task ExecuteAsync_RejectsJobWhenCurrentPreconditionsFail()
    {
        var mediaSource = new FakeMediaSource([new MediaAudioTrack(0, "en", true, TimeSpan.FromMinutes(2))]);
        var precondition = Substitute.For<ITranslationJobPrecondition>();
        precondition.EnsureCanProcessAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("The media path is no longer enabled.")));
        var handler = CreateHandler(mediaSource, new FakeVoiceOverClient(), new FakeAudioTrackPublisher(), precondition);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await handler.ExecuteAsync(CreateJob("en", "ru"), CancellationToken.None));

        await Assert.That(mediaSource.GetAudioTracksCallCount).IsEqualTo(0);
    }

    [Test]
    public async Task ExecuteAsync_PublishesAudioWhenYandexReturnsNoSubtitles()
    {
        var mediaSource = new FakeMediaSource([new MediaAudioTrack(0, "en", true, TimeSpan.FromMinutes(2))]);
        var publisher = new FakeAudioTrackPublisher();
        var handler = CreateHandler(mediaSource, new FakeVoiceOverClient(includeSubtitles: false), publisher);

        await handler.ExecuteAsync(CreateJob("en", "ru"), CancellationToken.None);

        await Assert.That(publisher.PublishCount).IsEqualTo(1);
        await Assert.That(publisher.PublishedBytes).IsNotNull();
        await Assert.That(publisher.PublishedSubtitleBytes).IsNull();
    }

    private static TranslationJobHandler CreateHandler(
        FakeMediaSource mediaSource,
        FakeVoiceOverClient voiceOverClient,
        FakeAudioTrackPublisher publisher,
        ITranslationJobPrecondition? jobPrecondition = null)
    {
        if (jobPrecondition is null)
        {
            jobPrecondition = Substitute.For<ITranslationJobPrecondition>();
            jobPrecondition.EnsureCanProcessAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        }

        return new TranslationJobHandler(
            mediaSource,
            new FakeTemporaryMediaShare(),
            voiceOverClient,
            publisher,
            jobPrecondition,
            NullLogger<TranslationJobHandler>.Instance);
    }

    private static TranslationJob CreateJob(
        string sourceLanguage,
        string targetLanguage,
        int originalVolume = 20,
        TranslationTrigger trigger = TranslationTrigger.UserRequested)
    {
        return new TranslationJob(
            Guid.NewGuid(),
            new TranslationRequest(Guid.NewGuid(), sourceLanguage, targetLanguage, trigger, originalVolume),
            TranslationJobState.Processing);
    }

    private sealed class FakeMediaSource(IReadOnlyList<MediaAudioTrack> tracks) : ITranslationMediaSource
    {
        public int GetAudioTracksCallCount { get; private set; }

        public int? OpenedTrackIndex { get; private set; }

        public int? MixedTrackIndex { get; private set; }

        public int? OriginalVolumeDuringTranslationPercent { get; private set; }

        public Task<IReadOnlyList<MediaAudioTrack>> GetAudioTracksAsync(Guid itemId, CancellationToken cancellationToken)
        {
            GetAudioTracksCallCount++;
            return Task.FromResult(tracks);
        }

        public Task<Stream> OpenLightweightVideoCopyAsync(Guid itemId, int trackIndex, CancellationToken cancellationToken)
        {
            OpenedTrackIndex = trackIndex;
            return Task.FromResult<Stream>(new MemoryStream([1, 2, 3]));
        }

        public Task<Stream> MixTranslatedAudioAsync(
            Guid itemId,
            int trackIndex,
            Stream translatedAudio,
            int originalVolumeDuringTranslationPercent,
            CancellationToken cancellationToken)
        {
            MixedTrackIndex = trackIndex;
            OriginalVolumeDuringTranslationPercent = originalVolumeDuringTranslationPercent;
            return Task.FromResult<Stream>(new MemoryStream([4, 5, 6]));
        }
    }

    private sealed class FakeTemporaryMediaShare : ITemporaryMediaShare
    {
        public Task<TranslationResult> ProcessWithTemporaryShareAsync(
            Stream media,
            Func<Uri, CancellationToken, Task<TranslationResult>> processSharedMediaAsync,
            CancellationToken cancellationToken)
        {
            return processSharedMediaAsync(new Uri("https://example.invalid/video.mp4"), cancellationToken);
        }
    }

    private sealed class FakeVoiceOverClient(bool includeSubtitles = true) : IYandexVoiceOverClient
    {
        public string? SourceLanguage { get; private set; }

        public string? TargetLanguage { get; private set; }

        public TimeSpan MediaDuration { get; private set; }

        public Task<TranslationResult> TranslateAsync(
            Uri sourceVideoUrl,
            TimeSpan mediaDuration,
            string sourceLanguage,
            string targetLanguage,
            CancellationToken cancellationToken)
        {
            SourceLanguage = sourceLanguage;
            TargetLanguage = targetLanguage;
            MediaDuration = mediaDuration;
            Stream? subtitles = includeSubtitles ? new MemoryStream(System.Text.Encoding.UTF8.GetBytes("1\r\n00:00:00,000 --> 00:00:01,000\r\nText\r\n\r\n")) : null;
            return Task.FromResult(new TranslationResult(new MemoryStream([4, 5, 6]), subtitles));
        }
    }

    private sealed class FakeAudioTrackPublisher : IExternalTranslationPublisher
    {
        public string? TargetLanguage { get; private set; }

        public byte[]? PublishedBytes { get; private set; }

        public byte[]? PublishedSubtitleBytes { get; private set; }

        public int PublishCount { get; private set; }

        public async Task PublishAsync(
            Guid itemId,
            string targetLanguage,
            Stream translatedAudio,
            Stream? translatedSubtitles,
            CancellationToken cancellationToken)
        {
            TargetLanguage = targetLanguage;
            PublishCount++;
            using var contents = new MemoryStream();
            await translatedAudio.CopyToAsync(contents, cancellationToken);
            PublishedBytes = contents.ToArray();
            if (translatedSubtitles is not null)
            {
                using var subtitleContents = new MemoryStream();
                await translatedSubtitles.CopyToAsync(subtitleContents, cancellationToken);
                PublishedSubtitleBytes = subtitleContents.ToArray();
            }
        }

    }
}
