// SPDX-License-Identifier: GPL-3.0-or-later

namespace Keepassity.ViewModels;

/// <summary>
/// Pure drop-target decisions for the window and the group navigation. The
/// shell keeps the WinUI plumbing (DragEventArgs, NavigationViewItem, brushes);
/// what counts as a valid target, which file a drop selects and whether a move
/// would be a no-op all live here so they can be tested headless (ADR-0035).
/// </summary>
public static class DropTargetResolver
{
    public const string TopLevelTag = "all";

    /// <summary>A dropped file only opens as a database when it is a .kdbx.</summary>
    public static bool IsKdbxFile(string? fileName)
    {
        return fileName is not null &&
               fileName.EndsWith(".kdbx", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Picks the first dropped file that names a database; a drop that
    /// carries no .kdbx file selects nothing.</summary>
    public static string? FirstDatabaseFile(IEnumerable<string> fileNames)
    {
        return fileNames.FirstOrDefault(IsKdbxFile);
    }

    /// <summary>The synthetic "all entries" row resolves to the root group; a
    /// row without a usable tag is not a drop target.</summary>
    public static string? ResolveGroupUuid(string? itemTag, string? rootGroupUuid)
    {
        if (string.IsNullOrEmpty(itemTag))
        {
            return null;
        }
        if (itemTag == TopLevelTag)
        {
            return string.IsNullOrEmpty(rootGroupUuid) ? null : rootGroupUuid;
        }
        return itemTag;
    }

    /// <summary>The "all entries" row means the root group, i.e. the top level.</summary>
    public static bool IsTopLevelTarget(string? itemTag)
    {
        return itemTag == TopLevelTag;
    }

    /// <summary>A move onto the group the row already lives in would eject the
    /// row from the list without changing anything, so the drop is refused.</summary>
    public static bool IsSameGroupMove(string? sourceGroupUuid, string? targetGroupUuid)
    {
        return sourceGroupUuid is not null && sourceGroupUuid == targetGroupUuid;
    }
}
