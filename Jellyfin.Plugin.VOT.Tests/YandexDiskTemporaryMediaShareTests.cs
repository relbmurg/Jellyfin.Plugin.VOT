using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Domain.Media;
using Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;
using MediaBrowser.Common.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class YandexDiskTemporaryMediaShareTests
{
    [Test]
    public async Task ProcessWithTemporaryShareAsync_UploadsPublishesAndCleansUpTemporaryMedia()
    {
        var fixture = await CreateFixtureAsync();
        try
        {
            using var source = new MemoryStream([1, 2, 3, 4]);
            using var result = await fixture.Share.ProcessWithTemporaryShareAsync(
                source,
                (url, _) =>
                {
                    if (url.AbsoluteUri != "https://disk.yandex.ru/d/shared-file")
                    {
                        throw new InvalidOperationException("The temporary public link was not passed to the processor.");
                    }

                    return Task.FromResult(new TranslationResult(new MemoryStream([5, 6]), null));
                },
                CancellationToken.None);

            await Assert.That(fixture.Handler.UploadedBytes).IsEquivalentTo(new byte[] { 1, 2, 3, 4 });
            await Assert.That(fixture.Handler.UploadContentType).IsEqualTo("video/mp4");
            await Assert.That(fixture.Handler.UploadAuthorization).IsNull();
            await Assert.That(fixture.Handler.Operations).IsEquivalentTo(new[]
            {
                "GET upload-url",
                "PUT upload",
                "PUT publish",
                "GET public-url",
                "PUT unpublish",
                "DELETE file"
            });
            await Assert.That(result.Audio.CanRead).IsTrue();
            await Assert.That(source.CanRead).IsTrue();
        }
        finally
        {
            await DisposeFixtureAsync(fixture);
        }
    }

    [Test]
    public async Task ProcessWithTemporaryShareAsync_CleansUpWhenCallbackFails()
    {
        var fixture = await CreateFixtureAsync();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await fixture.Share.ProcessWithTemporaryShareAsync(
                    new MemoryStream([1, 2, 3]),
                    (_, _) => throw new InvalidOperationException("Yandex translation failed."),
                    CancellationToken.None));

            await Assert.That(fixture.Handler.Operations.Contains("PUT unpublish")).IsTrue();
            await Assert.That(fixture.Handler.Operations.Contains("DELETE file")).IsTrue();
        }
        finally
        {
            await DisposeFixtureAsync(fixture);
        }
    }

    private static async Task<Fixture> CreateFixtureAsync()
    {
        var configurationPath = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-yandex-disk-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(configurationPath);
        var applicationPaths = Substitute.For<IApplicationPaths>();
        applicationPaths.PluginConfigurationsPath.Returns(configurationPath);
        var vault = new YandexOAuthVault(applicationPaths, new TestDataProtectionProvider());
        await vault.SaveCredentialsAsync(new YandexOAuthCredentials("client", "secret"), CancellationToken.None);
        await vault.SaveTokenAsync(
            new YandexOAuthToken("access", "refresh", DateTimeOffset.UtcNow.AddHours(1)),
            CancellationToken.None);

        var handler = new DiskResponseHandler();
        var httpClient = new HttpClient(handler);
        var httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(httpClient);
        var oauthService = new YandexDiskOAuthService(
            httpClientFactory,
            vault,
            NullLogger<YandexDiskOAuthService>.Instance);
        var share = new YandexDiskTemporaryMediaShare(
            httpClientFactory,
            oauthService,
            NullLogger<YandexDiskTemporaryMediaShare>.Instance);
        return new Fixture(configurationPath, vault, oauthService, httpClient, handler, share);
    }

    private static async Task DisposeFixtureAsync(Fixture fixture)
    {
        await fixture.OAuthService.DisposeAsync();
        fixture.Vault.Dispose();
        fixture.HttpClient.Dispose();
        if (Directory.Exists(fixture.ConfigurationPath))
        {
            Directory.Delete(fixture.ConfigurationPath, recursive: true);
        }
    }

    private sealed record Fixture(
        string ConfigurationPath,
        YandexOAuthVault Vault,
        YandexDiskOAuthService OAuthService,
        HttpClient HttpClient,
        DiskResponseHandler Handler,
        YandexDiskTemporaryMediaShare Share);

    private sealed class TestDataProtectionProvider : IDataProtectionProvider
    {
        public IDataProtector CreateProtector(string purpose) => new TestDataProtector();
    }

    private sealed class TestDataProtector : IDataProtector
    {
        public IDataProtector CreateProtector(string purpose) => this;

        public byte[] Protect(byte[] userData) => Encoding.UTF8.GetBytes(Convert.ToBase64String(userData));

        public byte[] Unprotect(byte[] protectedData)
            => Convert.FromBase64String(Encoding.UTF8.GetString(protectedData));
    }

    private sealed class DiskResponseHandler : HttpMessageHandler
    {
        public List<string> Operations { get; } = [];

        public byte[]? UploadedBytes { get; private set; }

        public string? UploadContentType { get; private set; }

        public string? UploadAuthorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri ?? throw new InvalidOperationException("Request URL is missing.");
            if (request.Method == HttpMethod.Get && uri.AbsolutePath == "/v1/disk/resources/upload")
            {
                Operations.Add("GET upload-url");
                return JsonResponse("{\"href\":\"https://upload.yandex.net/upload\"}");
            }

            if (request.Method == HttpMethod.Put && uri.Host == "upload.yandex.net")
            {
                UploadAuthorization = request.Headers.Authorization?.ToString();
                UploadContentType = request.Content?.Headers.ContentType?.MediaType;
                UploadedBytes = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
                Operations.Add("PUT upload");
                return new HttpResponseMessage(HttpStatusCode.Created);
            }

            if (request.Method == HttpMethod.Put && uri.AbsolutePath == "/v1/disk/resources/publish")
            {
                Operations.Add("PUT publish");
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            if (request.Method == HttpMethod.Get && uri.AbsolutePath == "/v1/disk/resources")
            {
                Operations.Add("GET public-url");
                return JsonResponse("{\"public_url\":\"https://disk.yandex.ru/d/shared-file\"}");
            }

            if (request.Method == HttpMethod.Put && uri.AbsolutePath == "/v1/disk/resources/unpublish")
            {
                Operations.Add("PUT unpublish");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (request.Method == HttpMethod.Delete && uri.AbsolutePath == "/v1/disk/resources")
            {
                Operations.Add("DELETE file");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected Yandex Disk API request: {request.Method} {uri}");
        }

        private static HttpResponseMessage JsonResponse(string json)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }
}
