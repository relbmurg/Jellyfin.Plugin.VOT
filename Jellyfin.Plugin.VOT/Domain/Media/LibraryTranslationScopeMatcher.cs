using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.VOT.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.VOT.Domain.Media;

/// <summary>
/// Matches media items against per-library allowed directories.
/// </summary>
public static class LibraryTranslationScopeMatcher
{
    /// <summary>
    /// Determines whether an item belongs to an enabled library directory.
    /// </summary>
    /// <param name="libraryManager">Provides library and item data.</param>
    /// <param name="configuration">Contains the per-library directory scopes.</param>
    /// <param name="itemId">The media item identifier.</param>
    /// <returns>True when translation is allowed for the item; otherwise false.</returns>
    public static bool IsAllowed(ILibraryManager libraryManager, PluginConfiguration configuration, Guid itemId)
    {
        ArgumentNullException.ThrowIfNull(libraryManager);
        ArgumentNullException.ThrowIfNull(configuration);

        var item = libraryManager.GetItemById(itemId);
        return item is not null && GetAllowedLibrary(libraryManager, configuration, item) is not null;
    }

    /// <summary>
    /// Gets the supported library whose configured directory contains an item.
    /// </summary>
    /// <param name="libraryManager">Provides library and item data.</param>
    /// <param name="configuration">Contains the per-library directory scopes.</param>
    /// <param name="item">The media item to match.</param>
    /// <returns>The matching library, or null when the item is outside enabled directories.</returns>
    public static VirtualFolderInfo? GetAllowedLibrary(
        ILibraryManager libraryManager,
        PluginConfiguration configuration,
        BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(libraryManager);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(item);

        return GetAllowedLibrary(libraryManager.GetVirtualFolders(), configuration, item);
    }

    /// <summary>
    /// Gets the supported library containing an item using an already retrieved set of virtual folders.
    /// </summary>
    /// <param name="folders">The virtual folders to search.</param>
    /// <param name="configuration">Contains the per-library directory scopes.</param>
    /// <param name="item">The media item to match.</param>
    /// <returns>The matching library, or null when the item is outside enabled directories.</returns>
    public static VirtualFolderInfo? GetAllowedLibrary(
        IEnumerable<VirtualFolderInfo> folders,
        PluginConfiguration configuration,
        BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(item);

        var itemDirectoryResolved = false;
        string? itemDirectory = null;

        foreach (var folder in folders)
        {
            if (!ContainsItem(folder, item, ResolveItemDirectory))
            {
                continue;
            }

            return GetAllowedLibraryFromScope(folder, configuration, ResolveItemDirectory);
        }

        return null;

        string? ResolveItemDirectory()
        {
            if (itemDirectoryResolved)
            {
                return itemDirectory;
            }

            itemDirectory = GetItemDirectory(item.Path);
            itemDirectoryResolved = true;

            return itemDirectory;
        }
    }

    /// <summary>
    /// Determines whether a Jellyfin library contains movies or television episodes.
    /// </summary>
    /// <param name="folder">The library to check.</param>
    /// <returns>True for movie, TV show, and mixed movie/TV libraries.</returns>
    public static bool IsSupportedLibrary(VirtualFolderInfo folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return folder.CollectionType is CollectionTypeOptions.movies
            or CollectionTypeOptions.tvshows
            or CollectionTypeOptions.mixed;
    }

    private static VirtualFolderInfo? GetAllowedLibraryFromScope(
        VirtualFolderInfo folder,
        PluginConfiguration configuration,
        Func<string?> resolveItemDirectory)
    {
        if (!IsSupportedLibrary(folder))
        {
            return null;
        }

        var scope = configuration.LibraryScopes?.FirstOrDefault(
            candidate => string.Equals(candidate.LibraryId, folder.ItemId, StringComparison.OrdinalIgnoreCase));
        if (scope?.AllowedDirectories is null || scope.AllowedDirectories.Count == 0)
        {
            return null;
        }

        var itemDirectory = resolveItemDirectory();
        return itemDirectory is not null
            && scope.AllowedDirectories.Any(allowedDirectory => IsWithinDirectory(itemDirectory, allowedDirectory))
                ? folder
                : null;
    }

    private static bool ContainsItem(VirtualFolderInfo folder, BaseItem item, Func<string?> resolveItemDirectory)
    {
        if (!string.IsNullOrWhiteSpace(folder.ItemId))
        {
            try
            {
                if (item.GetParents().Any(parent => string.Equals(parent.Id.ToString(), folder.ItemId, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            catch (NotSupportedException)
            {
            }
        }

        var itemDirectory = resolveItemDirectory();
        return itemDirectory is not null
            && folder.Locations is not null
            && folder.Locations.Any(location => IsWithinDirectory(itemDirectory, location));
    }

    private static string? GetItemDirectory(string? itemPath)
    {
        if (string.IsNullOrWhiteSpace(itemPath))
        {
            return null;
        }

        try
        {
            var fullItemPath = Path.GetFullPath(itemPath);
            var itemDirectory = Directory.Exists(fullItemPath)
                ? fullItemPath
                : Path.GetDirectoryName(fullItemPath);
            return string.IsNullOrEmpty(itemDirectory) ? fullItemPath : itemDirectory;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsWithinDirectory(string itemDirectory, string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        try
        {
            var fullDirectoryPath = Path.GetFullPath(directoryPath);
            var relativePath = Path.GetRelativePath(fullDirectoryPath, itemDirectory);
            return relativePath == "."
                || (!relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    && !relativePath.Equals("..", StringComparison.Ordinal)
                    && !Path.IsPathFullyQualified(relativePath));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
