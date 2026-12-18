using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using Microsoft.AspNetCore.DataProtection;

namespace Jellyfin.Plugin.VOT.Infrastructure.YandexDisk;

/// <summary>
/// Stores Yandex OAuth credentials and tokens encrypted using the Jellyfin Data Protection key ring.
/// </summary>
public sealed class YandexOAuthVault : IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly string _filePath;
    private readonly IDataProtector _protector;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="YandexOAuthVault"/> class.
    /// </summary>
    /// <param name="applicationPaths">The Jellyfin application paths.</param>
    /// <param name="dataProtectionProvider">The Jellyfin Data Protection provider.</param>
    public YandexOAuthVault(IApplicationPaths applicationPaths, IDataProtectionProvider dataProtectionProvider)
    {
        ArgumentNullException.ThrowIfNull(applicationPaths);
        ArgumentNullException.ThrowIfNull(dataProtectionProvider);
        _filePath = Path.Combine(applicationPaths.PluginConfigurationsPath, "Jellyfin.Plugin.VOT", "yandex-oauth.bin");
        _protector = dataProtectionProvider.CreateProtector("Jellyfin.Plugin.VOT.YandexOAuth.v1");
    }

    /// <summary>
    /// Gets the saved OAuth credentials.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The credentials, or <see langword="null"/> if none are configured.</returns>
    public async Task<YandexOAuthCredentials?> GetCredentialsAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return (await ReadAsync(cancellationToken).ConfigureAwait(false))?.Credentials;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Saves credentials and discards a token belonging to different credentials.
    /// </summary>
    /// <param name="credentials">The credentials to save.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>True if the old store could not be decrypted and was replaced.</returns>
    public async Task<bool> SaveCredentialsAsync(YandexOAuthCredentials credentials, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            VaultData data;
            var keyUnavailable = false;
            try
            {
                data = await ReadAsync(cancellationToken).ConfigureAwait(false) ?? new VaultData(null, null);
            }
            catch (CryptographicException)
            {
                data = new VaultData(null, null);
                keyUnavailable = true;
            }

            var matchingCredentials = data.Credentials == credentials;
            await WriteAsync(data with { Credentials = credentials, Token = matchingCredentials ? data.Token : null }, cancellationToken)
                .ConfigureAwait(false);
            return keyUnavailable;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Gets the saved OAuth token.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The token, or <see langword="null"/> if none is stored.</returns>
    public async Task<YandexOAuthToken?> GetTokenAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return (await ReadAsync(cancellationToken).ConfigureAwait(false))?.Token;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Saves a token while preserving configured credentials.
    /// </summary>
    /// <param name="token">The token to save.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task SaveTokenAsync(YandexOAuthToken token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var data = await ReadAsync(cancellationToken).ConfigureAwait(false) ?? new VaultData(null, null);
            await WriteAsync(data with { Token = token }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _gate.Dispose();
    }

    private async Task<VaultData?> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_filePath))
        {
            return null;
        }

        var protectedContents = await File.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);
        var contents = _protector.Unprotect(protectedContents);
        return JsonSerializer.Deserialize<VaultData>(contents, SerializerOptions)
            ?? throw new InvalidDataException("The encrypted Yandex OAuth store contains invalid data.");
    }

    private async Task WriteAsync(VaultData data, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_filePath)
            ?? throw new InvalidOperationException("The Yandex OAuth store path has no parent directory.");
        Directory.CreateDirectory(directory);
        var protectedContents = _protector.Protect(JsonSerializer.Serialize(data, SerializerOptions));
        var temporaryPath = _filePath + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, protectedContents, cancellationToken).ConfigureAwait(false);
        File.Move(temporaryPath, _filePath, overwrite: true);
    }

    private sealed record VaultData(YandexOAuthCredentials? Credentials, YandexOAuthToken? Token);
}
