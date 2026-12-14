using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;
using MediaBrowser.Common.Configuration;
using Microsoft.AspNetCore.DataProtection;
using NSubstitute;
using TUnit.Assertions;
using TUnit.Core;

namespace Jellyfin.Plugin.VOT.Tests;

public sealed class GoogleOAuthVaultTests
{
    [Test]
    public async Task SaveCredentialsAsync_WhenKeyIsUnavailable_ReplacesStoreAndRequiresReauthorization()
    {
        var configurationPath = Path.Combine(Path.GetTempPath(), $"jellyfin-vot-oauth-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(configurationPath);
        var applicationPaths = Substitute.For<IApplicationPaths>();
        applicationPaths.PluginConfigurationsPath.Returns(configurationPath);

        try
        {
            using (var originalVault = new GoogleOAuthVault(applicationPaths, new TestDataProtectionProvider()))
            {
                await originalVault.SaveCredentialsAsync(new GoogleOAuthCredentials("old-client", "old-secret"), CancellationToken.None);
                await originalVault.SaveTokenAsync(
                    new GoogleOAuthToken("access", "refresh", DateTimeOffset.UtcNow.AddHours(1), "scope"),
                    CancellationToken.None);
            }

            using var recoveringVault = new GoogleOAuthVault(applicationPaths, new FailingOnceDataProtectionProvider());
            var recovered = await recoveringVault.SaveCredentialsAsync(
                new GoogleOAuthCredentials("new-client", "new-secret"),
                CancellationToken.None);

            await Assert.That(recovered).IsTrue();
            await Assert.That(await recoveringVault.GetCredentialsAsync(CancellationToken.None))
                .IsEqualTo(new GoogleOAuthCredentials("new-client", "new-secret"));
            await Assert.That(await recoveringVault.GetTokenAsync(CancellationToken.None)).IsNull();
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

    private sealed class FailingOnceDataProtectionProvider : IDataProtectionProvider
    {
        private bool _failNextUnprotect = true;

        public IDataProtector CreateProtector(string purpose) => new FailingOnceDataProtector(this);

        private sealed class FailingOnceDataProtector(FailingOnceDataProtectionProvider provider) : IDataProtector
        {
            public IDataProtector CreateProtector(string purpose) => this;

            public byte[] Protect(byte[] userData) => Encoding.UTF8.GetBytes(Convert.ToBase64String(userData));

            public byte[] Unprotect(byte[] protectedData)
            {
                if (provider._failNextUnprotect)
                {
                    provider._failNextUnprotect = false;
                    throw new CryptographicException("The original key is unavailable.");
                }

                return Convert.FromBase64String(Encoding.UTF8.GetString(protectedData));
            }
        }
    }

    private sealed class TestDataProtector : IDataProtector
    {
        public IDataProtector CreateProtector(string purpose) => this;

        public byte[] Protect(byte[] userData) => Encoding.UTF8.GetBytes(Convert.ToBase64String(userData));

        public byte[] Unprotect(byte[] protectedData)
            => Convert.FromBase64String(Encoding.UTF8.GetString(protectedData));
    }
}
