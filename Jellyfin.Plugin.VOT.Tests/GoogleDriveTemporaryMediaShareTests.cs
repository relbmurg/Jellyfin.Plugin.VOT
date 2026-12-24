using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Domain.Media;
using Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;
using MediaBrowser.Common.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class GoogleDriveTemporaryMediaShareTests
{
    [Test]
    public async Task ProcessWithTemporaryShareAsync_UploadsMp4AndCleansUpAfterCallback()
    {
        var fixture = await CreateFixtureAsync();
        try
        {
            using var source = new MemoryStream([1, 2, 3, 4]);
            using var result = await fixture.Share.ProcessWithTemporaryShareAsync(
                source,
                (url, _) =>
                {
                    if (url.AbsoluteUri != "https://drive.google.com/uc?export=download&id=file-123")
                    {
                        throw new InvalidOperationException("The temporary file URL was not passed to the processor.");
                    }

                    return Task.FromResult(new TranslationResult(new MemoryStream([5, 6]), null));
                },
                CancellationToken.None);

            await Assert.That(fixture.Handler.UploadedMimeType).IsEqualTo("video/mp4");
            await Assert.That(fixture.Handler.UploadedBytes).IsEquivalentTo(new byte[] { 1, 2, 3, 4 });
            await Assert.That(fixture.Handler.FileMimeType).IsEqualTo("video/mp4");
            await Assert.That(fixture.Handler.Operations.Count(operation => operation == "DELETE permission")).IsEqualTo(1);
            await Assert.That(fixture.Handler.Operations.Count(operation => operation == "DELETE file")).IsEqualTo(1);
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

            await Assert.That(fixture.Handler.Operations.Count(operation => operation == "DELETE permission")).IsEqualTo(1);
            await Assert.That(fixture.Handler.Operations.Count(operation => operation == "DELETE file")).IsEqualTo(1);
        }
        finally
        {
            await DisposeFixtureAsync(fixture);
        }
    }

    [Test]
    public async Task ProcessWithTemporaryShareAsync_CleansUpWhenCallbackIsCancelled()
    {
        var fixture = await CreateFixtureAsync();
        using var cancellation = new CancellationTokenSource();
        try
        {
            await Assert.ThrowsAsync<OperationCanceledException>(async () =>
                await fixture.Share.ProcessWithTemporaryShareAsync(
                    new MemoryStream([1, 2, 3]),
                    async (_, _) =>
                    {
                        await cancellation.CancelAsync();
                        throw new OperationCanceledException(cancellation.Token);
                    },
                    CancellationToken.None));

            await Assert.That(fixture.Handler.Operations.Count(operation => operation == "DELETE permission")).IsEqualTo(1);
            await Assert.That(fixture.Handler.Operations.Count(operation => operation == "DELETE file")).IsEqualTo(1);
        }
        finally
        {
            await DisposeFixtureAsync(fixture);
        }
    }

    private static async Task<Fixture> CreateFixtureAsync()
    {
        var configurationPath = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-drive-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(configurationPath);
        var applicationPaths = Substitute.For<IApplicationPaths>();
        applicationPaths.PluginConfigurationsPath.Returns(configurationPath);
        var vault = new GoogleOAuthVault(applicationPaths, new TestDataProtectionProvider());
        await vault.SaveCredentialsAsync(new GoogleOAuthCredentials("client", "secret"), CancellationToken.None);
        await vault.SaveTokenAsync(
            new GoogleOAuthToken(
                "access",
                "refresh",
                DateTimeOffset.UtcNow.AddHours(1),
                "https://www.googleapis.com/auth/drive.file"),
            CancellationToken.None);

        var handler = new DriveResponseHandler();
        var httpClient = new HttpClient(handler);
        var httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(httpClient);
        var oauthService = new GoogleDriveOAuthService(
            httpClientFactory,
            vault,
            NullLogger<GoogleDriveOAuthService>.Instance);
        return new Fixture(configurationPath, vault, oauthService, httpClient, handler, new GoogleDriveTemporaryMediaShare(httpClientFactory, oauthService));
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
        GoogleOAuthVault Vault,
        GoogleDriveOAuthService OAuthService,
        HttpClient HttpClient,
        DriveResponseHandler Handler,
        GoogleDriveTemporaryMediaShare Share);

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

    private sealed class DriveResponseHandler : HttpMessageHandler
    {
        public List<string> Operations { get; } = [];

        public byte[]? UploadedBytes { get; private set; }

        public string? UploadedMimeType { get; private set; }

        public string? FileMimeType { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? throw new InvalidOperationException("Request URL is missing.");
            if (request.Method == HttpMethod.Post && path == "/drive/v3/files")
            {
                var metadata = await request.Content!.ReadAsStringAsync(cancellationToken);
                using var document = JsonDocument.Parse(metadata);
                FileMimeType = document.RootElement.GetProperty("mimeType").GetString();
                Operations.Add("POST file");
                return JsonResponse("{\"id\":\"file-123\"}");
            }

            if (request.Method == HttpMethod.Patch && path == "/upload/drive/v3/files/file-123")
            {
                UploadedMimeType = request.Content?.Headers.ContentType?.MediaType;
                UploadedBytes = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
                Operations.Add("PATCH upload");
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            if (request.Method == HttpMethod.Post && path == "/drive/v3/files/file-123/permissions")
            {
                Operations.Add("POST permission");
                return JsonResponse("{\"id\":\"permission-456\"}");
            }

            if (request.Method == HttpMethod.Delete && path == "/drive/v3/files/file-123/permissions/permission-456")
            {
                Operations.Add("DELETE permission");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (request.Method == HttpMethod.Delete && path == "/drive/v3/files/file-123")
            {
                Operations.Add("DELETE file");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected Drive API request: {request.Method} {path}");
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
