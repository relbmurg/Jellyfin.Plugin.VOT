using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;
using MediaBrowser.Common.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class YandexDiskOAuthServiceTests
{
    [Test]
    public async Task RefreshAccessTokenIfNeededAsync_RefreshesTokenOlderThanThreeMonths()
    {
        var configurationPath = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-yandex-refresh-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(configurationPath);
        var applicationPaths = Substitute.For<IApplicationPaths>();
        applicationPaths.PluginConfigurationsPath.Returns(configurationPath);
        using var vault = new YandexOAuthVault(applicationPaths, new TestDataProtectionProvider());
        await vault.SaveCredentialsAsync(new YandexOAuthCredentials("client-id", "client-secret"), CancellationToken.None);
        var oldRefreshTime = DateTimeOffset.UtcNow.AddDays(-91);
        await vault.SaveTokenAsync(
            new YandexOAuthToken("old-access-token", "old-refresh-token", DateTimeOffset.UtcNow.AddYears(1))
            {
                LastRefreshedAtUtc = oldRefreshTime
            },
            CancellationToken.None);
        var handler = new RefreshResponseHandler();
        using var httpClient = new HttpClient(handler);
        var httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(httpClient);
        await using var service = new YandexDiskOAuthService(
            httpClientFactory,
            vault,
            NullLogger<YandexDiskOAuthService>.Instance);

        try
        {
            await service.RefreshAccessTokenIfNeededAsync(CancellationToken.None);

            var refreshedToken = await vault.GetTokenAsync(CancellationToken.None);
            await Assert.That(handler.TokenRequest).Contains("grant_type=refresh_token");
            await Assert.That(handler.TokenRequest).Contains("refresh_token=old-refresh-token");
            await Assert.That(refreshedToken!.AccessToken).IsEqualTo("new-access-token");
            await Assert.That(refreshedToken.RefreshToken).IsEqualTo("new-refresh-token");
            await Assert.That(refreshedToken.LastRefreshedAtUtc > oldRefreshTime).IsTrue();
        }
        finally
        {
            if (Directory.Exists(configurationPath))
            {
                Directory.Delete(configurationPath, recursive: true);
            }
        }
    }

    [Test]
    public async Task DeviceFlow_StoresTokenAfterUserAuthorization()
    {
        var configurationPath = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-yandex-oauth-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(configurationPath);
        var applicationPaths = Substitute.For<IApplicationPaths>();
        applicationPaths.PluginConfigurationsPath.Returns(configurationPath);
        using var vault = new YandexOAuthVault(applicationPaths, new TestDataProtectionProvider());
        await vault.SaveCredentialsAsync(new YandexOAuthCredentials("client-id", "client-secret"), CancellationToken.None);
        var handler = new OAuthResponseHandler();
        using var httpClient = new HttpClient(handler);
        var httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(httpClient);
        await using var service = new YandexDiskOAuthService(
            httpClientFactory,
            vault,
            NullLogger<YandexDiskOAuthService>.Instance);

        try
        {
            var started = await service.StartDeviceAuthorizationAsync(CancellationToken.None);
            await Assert.That(started.IsPending).IsTrue();
            await Assert.That(started.UserCode).IsEqualTo("user-code");
            await Assert.That(started.VerificationUrl).IsEqualTo("https://oauth.yandex.com/device");

            YandexDeviceAuthorizationStatus status = started;
            for (var attempt = 0; attempt < 30 && status.IsPending; attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100));
                status = await service.GetStatusAsync(CancellationToken.None);
            }

            await Assert.That(status.IsAuthorized).IsTrue();
            await Assert.That(handler.DeviceCodeRequest).Contains("client_id=client-id");
            await Assert.That(handler.DeviceCodeRequest).Contains("device_name=Jellyfin+VOT");
            await Assert.That(handler.TokenRequest).Contains("grant_type=device_code");
            await Assert.That(handler.TokenRequest).Contains("code=device-code");
            await Assert.That(handler.TokenRequest).Contains("client_secret=client-secret");
            await Assert.That(await service.GetAccessTokenAsync(CancellationToken.None)).IsEqualTo("access-token");
        }
        finally
        {
            if (Directory.Exists(configurationPath))
            {
                Directory.Delete(configurationPath, recursive: true);
            }
        }
    }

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

    private sealed class RefreshResponseHandler : HttpMessageHandler
    {
        public string? TokenRequest { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri ?? throw new InvalidOperationException("Request URL is missing.");
            if (request.Method == HttpMethod.Post && uri.AbsolutePath == "/token")
            {
                TokenRequest = await request.Content!.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        "{\"access_token\":\"new-access-token\",\"refresh_token\":\"new-refresh-token\",\"expires_in\":3600}",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            throw new InvalidOperationException($"Unexpected Yandex OAuth request: {request.Method} {uri}");
        }
    }

    private sealed class OAuthResponseHandler : HttpMessageHandler
    {
        public string? DeviceCodeRequest { get; private set; }

        public string? TokenRequest { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri ?? throw new InvalidOperationException("Request URL is missing.");
            if (request.Method == HttpMethod.Post && uri.AbsolutePath == "/device/code")
            {
                DeviceCodeRequest = await request.Content!.ReadAsStringAsync(cancellationToken);
                return JsonResponse("{\"device_code\":\"device-code\",\"user_code\":\"user-code\",\"verification_url\":\"https://oauth.yandex.com/device\",\"interval\":1,\"expires_in\":300}");
            }

            if (request.Method == HttpMethod.Post && uri.AbsolutePath == "/token")
            {
                TokenRequest = await request.Content!.ReadAsStringAsync(cancellationToken);
                return JsonResponse("{\"access_token\":\"access-token\",\"refresh_token\":\"refresh-token\",\"expires_in\":3600}");
            }

            throw new InvalidOperationException($"Unexpected Yandex OAuth request: {request.Method} {uri}");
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
