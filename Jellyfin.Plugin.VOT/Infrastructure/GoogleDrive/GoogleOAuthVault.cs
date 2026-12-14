using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using Microsoft.AspNetCore.DataProtection;

namespace Jellyfin.Plugin.VOT.Infrastructure.GoogleDrive;

/// <summary>
/// Stores Google OAuth credentials and tokens encrypted using the Jellyfin Data Protection key ring.
/// </summary>
public sealed class GoogleOAuthVault : IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly string _filePath;
    private readonly IDataProtector _protector;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="GoogleOAuthVault"/> class.
    /// </summary>
    /// <param name="applicationPaths">The Jellyfin application paths.</param>
    /// <param name="dataProtectionProvider">The Jellyfin Data Protection provider.</param>
    public GoogleOAuthVault(IApplicationPaths applicationPaths, IDataProtectionProvider dataProtectionProvider)
    {
        ArgumentNullException.ThrowIfNull(applicationPaths);
        ArgumentNullException.ThrowIfNull(dataProtectionProvider);
        _filePath = Path.Combine(applicationPaths.PluginConfigurationsPath, "Jellyfin.Plugin.VOT", "google-oauth.bin");
        _protector = dataProtectionProvider.CreateProtector("Jellyfin.Plugin.VOT.GoogleOAuth.v1");
    }

    /// <summary>
    /// Gets the saved OAuth credentials.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The credentials, or <see langword="null"/> if none are configured.</returns>
    public async Task<GoogleOAuthCredentials?> GetCredentialsAsync(CancellationToken cancellationToken)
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
    /// Saves OAuth credentials while preserving any stored token. If the existing store cannot be
    /// decrypted with the current Jellyfin key ring, replaces it and discards the inaccessible token.
    /// </summary>
    /// <param name="credentials">The credentials to save.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>True if the inaccessible store was replaced and Google authorization must be renewed.</returns>
    public async Task<bool> SaveCredentialsAsync(GoogleOAuthCredentials credentials, CancellationToken cancellationToken)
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
    /// <returns>The token, or <see langword="null"/> if no authorization is stored.</returns>
    public async Task<GoogleOAuthToken?> GetTokenAsync(CancellationToken cancellationToken)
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
    /// Saves an OAuth token while preserving configured credentials.
    /// </summary>
    /// <param name="token">The token to save.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task SaveTokenAsync(GoogleOAuthToken token, CancellationToken cancellationToken)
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

    /// <summary>
    /// Removes the stored credentials and token.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task ClearAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(_filePath))
            {
                File.Delete(_filePath);
            }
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
        GC.SuppressFinalize(this);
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
            ?? throw new InvalidDataException("The encrypted Google OAuth store contains invalid data.");
    }

    private async Task WriteAsync(VaultData data, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_filePath)
            ?? throw new InvalidOperationException("The Google OAuth store path has no parent directory.");
        Directory.CreateDirectory(directory);

        var protectedContents = _protector.Protect(JsonSerializer.Serialize(data, SerializerOptions));
        var temporaryPath = _filePath + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, protectedContents, cancellationToken).ConfigureAwait(false);
        File.Move(temporaryPath, _filePath, overwrite: true);
    }

    private sealed record VaultData(GoogleOAuthCredentials? Credentials, GoogleOAuthToken? Token);
}
