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
        if (item is null)
        {
            return false;
        }

        foreach (var folder in libraryManager.GetVirtualFolders())
        {
            if (!ContainsItem(folder, item))
            {
                continue;
            }

            if (!IsSupportedLibrary(folder))
            {
                return false;
            }

            var scope = configuration.LibraryScopes?.FirstOrDefault(
                candidate => string.Equals(candidate.LibraryId, folder.ItemId, StringComparison.OrdinalIgnoreCase));
            if (scope?.AllowedDirectories is null || scope.AllowedDirectories.Count == 0)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(item.Path))
            {
                return false;
            }

            foreach (var allowedDirectory in scope.AllowedDirectories)
            {
                if (IsWithinDirectory(item.Path, allowedDirectory))
                {
                    return true;
                }
            }

            return false;
        }

        return false;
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

    private static bool ContainsItem(VirtualFolderInfo folder, BaseItem item)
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

        if (string.IsNullOrWhiteSpace(item.Path) || folder.Locations is null)
        {
            return false;
        }

        return folder.Locations.Any(location => IsWithinDirectory(item.Path, location));
    }

    private static bool IsWithinDirectory(string itemPath, string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        try
        {
            var fullItemPath = Path.GetFullPath(itemPath);
            var fullDirectoryPath = Path.GetFullPath(directoryPath);
            var itemDirectory = Directory.Exists(fullItemPath)
                ? fullItemPath
                : Path.GetDirectoryName(fullItemPath);
            if (string.IsNullOrEmpty(itemDirectory))
            {
                itemDirectory = fullItemPath;
            }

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
