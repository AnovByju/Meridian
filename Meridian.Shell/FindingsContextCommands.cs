using System.Runtime.CompilerServices;
using Meridian.Core.Data;
using Microsoft.UI.Xaml.Controls;

namespace Meridian.Shell;

internal enum FindingsAction
{
    OpenInNewTab, GetInfo, QuickLook, Rename, BatchRename, Duplicate, Compress, Alias,
    Copy, Share, CopyPath, CopyName, Cut, PasteMove, MoveTo, MoveOut, CopyTo, CopyWithin, Backup,
    SetTag, UndoCreated, ShowInExplorer, OpenWith, OpenInEditor
}

internal sealed record FindingsTarget(VaultDownloadEntry? File, VaultDeskProjectCard? Folder)
{
    internal bool IsFolder => Folder is not null;
    internal bool IsNamedFolder => Folder?.ProjectId is not null;
}

internal static class FindingsContextCommands
{
    private static readonly ConditionalWeakTable<MenuFlyout, List<MenuFlyoutItemBase>> AddedItems = new();

    internal static void Replace(MenuFlyout menu, int at, FindingsTarget? target,
        Func<FindingsTarget, FindingsAction, string?, Task>? invoke,
        IReadOnlyList<(string Label, string Id)> destinations, bool canUndo, bool canPaste,
        IReadOnlyList<(string Label, string Id)> editors, string? selectedTag = null)
    {
        var added = AddedItems.GetOrCreateValue(menu);
        foreach (var previous in added) menu.Items.Remove(previous);
        added.Clear();
        if (target is null || invoke is null) return;

        MenuFlyoutItem Action(string title, string glyph, FindingsAction verb, string? value = null)
        {
            var item = new MenuFlyoutItem { Text = title, Icon = new FontIcon { Glyph = glyph } };
            item.Click += async (_, _) => await invoke(target, verb, value);
            return item;
        }

        if (target.IsFolder && !target.IsNamedFolder)
        {
            // Unsorted is a shared physical downloads folder. Do not offer
            // folder-wide copy/archive/share actions that traverse it.
            added.Add(Action("Open in New Tab", "\uE8A7", FindingsAction.OpenInNewTab));
            if (canPaste) added.Add(Action("Paste Moved File…", "\uE77F", FindingsAction.PasteMove));
            at = Math.Clamp(at, 0, menu.Items.Count);
            foreach (var entry in added) menu.Items.Insert(at++, entry);
            return;
        }

        if (target.IsFolder)
            added.Add(Action("Open in New Tab", "\uE8A7", FindingsAction.OpenInNewTab));
        else
            added.Add(Action("Quick Look", "\uE890", FindingsAction.QuickLook));
        added.Add(Action("Get Info", "\uE946", FindingsAction.GetInfo));
        if (!target.IsFolder || target.IsNamedFolder)
            added.Add(Action("Rename…", "\uE70F", FindingsAction.Rename));
        added.Add(Action("Compress as ZIP", "\uE7B8", FindingsAction.Compress));
        added.Add(Action("Duplicate", "\uE8C8", FindingsAction.Duplicate));
        added.Add(Action("Make Shortcut…", "\uE8A7", FindingsAction.Alias));
        added.Add(new MenuFlyoutSeparator());
        added.Add(Action("Copy", "\uE8C8", FindingsAction.Copy));
        if (!target.IsFolder)
            added.Add(Action("Share…", "\uE72D", FindingsAction.Share));
        if (target.IsNamedFolder)
        {
            var tags = new MenuFlyoutSubItem { Text = "Customize Folder" };
            foreach (var color in new[] { "Red", "Orange", "Yellow", "Green", "Blue", "Purple", "Gray", "None" })
            {
                var entry = new ToggleMenuFlyoutItem { Text = color,
                    IsChecked = color == selectedTag || (color == "None" && string.IsNullOrEmpty(selectedTag)) };
                entry.Click += async (_, _) => await invoke(target, FindingsAction.SetTag, color);
                tags.Items.Add(entry);
            }
            added.Add(tags);
        }

        var quick = new MenuFlyoutSubItem { Text = "Quick Actions" };
        if (canUndo) quick.Items.Add(Action("Undo Created…", "\uE7A7", FindingsAction.UndoCreated));
        quick.Items.Add(Action("Copy Path", "\uE8C8", FindingsAction.CopyPath));
        quick.Items.Add(Action("Copy File Name", "\uE8C8", FindingsAction.CopyName));
        if (target.IsNamedFolder) quick.Items.Add(Action("Batch Rename…", "\uE70F", FindingsAction.BatchRename));
        if (!target.IsFolder)
        {
            quick.Items.Add(Action("Cut for Move", "\uE8C6", FindingsAction.Cut));
            var move = new MenuFlyoutSubItem { Text = "Move To" };
            foreach (var destination in destinations)
                move.Items.Add(Action(destination.Label, "\uE8B7", FindingsAction.MoveTo, destination.Id));
            move.Items.Add(new MenuFlyoutSeparator());
            foreach (var (label, key) in new[] { ("Desktop", "Desktop"), ("Documents", "Documents"), ("Downloads", "Downloads") })
                move.Items.Add(Action(label, "\uE8B7", FindingsAction.MoveOut, key));
            move.Items.Add(Action("Choose Folder…", "\uE8B7", FindingsAction.MoveOut));
            quick.Items.Add(move);
        }
        else if (canPaste)
            quick.Items.Add(Action("Paste Moved File…", "\uE77F", FindingsAction.PasteMove));

        var copy = new MenuFlyoutSubItem { Text = "Copy To" };
        foreach (var (label, key) in new[] { ("Desktop", "Desktop"), ("Documents", "Documents"), ("Downloads", "Downloads") })
            copy.Items.Add(Action(label, "\uE8B7", FindingsAction.CopyTo, key));
        copy.Items.Add(Action("Choose Folder…", "\uE8B7", FindingsAction.CopyTo));
        if (!target.IsFolder && destinations.Count > 0)
        {
            var favorites = new MenuFlyoutSubItem { Text = "Findings Folders" };
            foreach (var destination in destinations)
                favorites.Items.Add(Action(destination.Label, "\uE8B7", FindingsAction.CopyWithin, destination.Id));
            copy.Items.Add(favorites);
        }
        quick.Items.Add(copy);
        quick.Items.Add(Action("Back Up To Folder…", "\uE8B7", FindingsAction.Backup));
        added.Add(quick);

        var services = new MenuFlyoutSubItem { Text = "Windows Actions" };
        services.Items.Add(Action("Show in File Explorer", "\uE8B7", FindingsAction.ShowInExplorer));
        if (!target.IsFolder) services.Items.Add(Action("Open With…", "\uE8A7", FindingsAction.OpenWith));
        foreach (var editor in editors)
            services.Items.Add(Action(editor.Label, "\uE943", FindingsAction.OpenInEditor, editor.Id));
        added.Add(services);

        at = Math.Clamp(at, 0, menu.Items.Count);
        foreach (var entry in added) menu.Items.Insert(at++, entry);
    }

    internal static bool VerifyMenuGroupsForTest()
    {
        var menu = new MenuFlyout();
        menu.Items.Add(new MenuFlyoutItem { Text = "Existing command" });
        var entry = new VaultDownloadEntry(@"C:\fixture\report.txt", null, DateTimeOffset.UtcNow, VaultFileType.Document, "Fixture");
        var file = new FindingsTarget(entry, null);
        var folder = new FindingsTarget(null, new VaultDeskProjectCard("Fixture", 1, false, "fixture-id"));
        var protectedFolder = new FindingsTarget(null, new VaultDeskProjectCard("Unsorted", 1, false));
        static Task Ignore(FindingsTarget a, FindingsAction b, string? c) => Task.CompletedTask;
        static IEnumerable<string> Labels(IEnumerable<MenuFlyoutItemBase> items) =>
            items.SelectMany(item => item switch
            {
                MenuFlyoutSubItem group => new[] { group.Text }.Concat(Labels(group.Items)),
                MenuFlyoutItem action => new[] { action.Text },
                _ => Array.Empty<string>()
            });

        Replace(menu, 1, file, Ignore, [("Unsorted", "")], true, false, []);
        var fileCommands = Labels(menu.Items).ToList();
        Replace(menu, 1, folder, Ignore, [], false, true, []);
        var folderCommands = Labels(menu.Items).ToList();
        Replace(menu, 1, protectedFolder, Ignore, [], false, false, []);
        var protectedCommands = Labels(menu.Items).ToList();
        return new[] { "Existing command", "Get Info", "Rename…", "Duplicate", "Compress as ZIP", "Quick Look",
                "Copy Path", "Move To", "Copy To", "Back Up To Folder…", "Undo Created…", "Share…" }.All(fileCommands.Contains)
            && new[] { "Open in New Tab", "Customize Folder", "Paste Moved File…", "Make Shortcut…" }.All(folderCommands.Contains)
            && !folderCommands.Contains("Share…")
            && protectedCommands.SequenceEqual(new[] { "Existing command", "Open in New Tab" });
    }
}