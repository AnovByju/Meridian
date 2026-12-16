using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using StorageFile = Windows.Storage.StorageFile;
using IStorageItem = Windows.Storage.IStorageItem;

namespace Meridian.Shell;

internal static class FindingsWindowsIntegration
{
    internal enum AppChoice { VisualStudioCode, Cursor, SublimeText }

    internal static IReadOnlyList<(AppChoice App, string Label)> GetInstalledEditors()
    {
        var editors = new List<(AppChoice, string)>();
        foreach (var app in Enum.GetValues<AppChoice>())
            if (FindEditor(app) is not null)
                editors.Add((app, app switch
                {
                    AppChoice.VisualStudioCode => "Visual Studio Code",
                    AppChoice.Cursor => "Cursor",
                    _ => "Sublime Text"
                }));
        return editors;
    }

    internal static void OpenInEditor(AppChoice app, string source)
    {
        var item = ValidateExistingPath(source);
        var executable = FindEditor(app)
            ?? throw new FileNotFoundException("The editor is not installed in a supported Windows location.");
        var launch = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        launch.ArgumentList.Add(item);
        using var process = Process.Start(launch)
            ?? throw new InvalidOperationException("Windows could not launch the selected editor.");
    }

    private static string? FindEditor(AppChoice app)
    {
        var candidates = app switch
        {
            AppChoice.VisualStudioCode => new[]
            {
                (Environment.SpecialFolder.LocalApplicationData, @"Programs\Microsoft VS Code\Code.exe"),
                (Environment.SpecialFolder.ProgramFiles, @"Microsoft VS Code\Code.exe"),
                (Environment.SpecialFolder.ProgramFilesX86, @"Microsoft VS Code\Code.exe")
            },
            AppChoice.Cursor => new[]
            {
                (Environment.SpecialFolder.LocalApplicationData, @"Programs\cursor\Cursor.exe"),
                (Environment.SpecialFolder.ProgramFiles, @"Cursor\Cursor.exe")
            },
            AppChoice.SublimeText => new[]
            {
                (Environment.SpecialFolder.ProgramFiles, @"Sublime Text\sublime_text.exe"),
                (Environment.SpecialFolder.ProgramFiles, @"Sublime Text 3\sublime_text.exe"),
                (Environment.SpecialFolder.ProgramFilesX86, @"Sublime Text\sublime_text.exe")
            },
            _ => throw new ArgumentOutOfRangeException(nameof(app))
        };
        foreach (var (location, relative) in candidates)
        {
            var root = Environment.GetFolderPath(location);
            if (root.Length == 0) continue;
            try { return ValidateExistingPath(Path.Combine(root, relative), directory: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
        return null;
    }

    // The destination must be explicitly chosen by the caller. A shortcut is first
    // persisted as a randomly named sibling, then installed with a non-overwriting move.
    internal static string CreateAlias(string source, string writableFolder)
    {
        var item = ValidateExistingPath(source);
        var folder = ValidateExistingPath(writableFolder, directory: true);
        var leaf = Path.GetFileName(item);
        if (string.IsNullOrWhiteSpace(leaf))
            throw new NotSupportedException("Choose a file or folder, not a Windows volume root.");
        var result = Path.Combine(folder, leaf + ".lnk");
        ValidateLocalSyntax(result);
        if (File.Exists(result) || Directory.Exists(result))
            throw new IOException("A shortcut with that name already exists in the destination.");

        var temporary = Path.Combine(folder, $".meridian-{Guid.NewGuid():N}.lnk");
        ValidateLocalSyntax(temporary);
        var type = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), throwOnError: true)!;
        var instance = Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("Windows could not create a Shell Link.");
        var ownsTemporary = false;
        try
        {
            var link = (IShellLinkW)instance;
            link.SetPath(ValidateExistingPath(item));
            if (Path.GetDirectoryName(item) is { } parent)
                link.SetWorkingDirectory(parent);
            ValidateExistingPath(folder, directory: true);
            if (File.Exists(temporary) || Directory.Exists(temporary))
                throw new IOException("The reserved temporary shortcut name is unavailable.");
            ownsTemporary = true;
            ((IPersistFile)instance).Save(temporary, true);
            ValidateExistingPath(folder, directory: true);
            ValidateExistingPath(temporary, directory: false);
            File.Move(temporary, result, overwrite: false);
            ownsTemporary = false;
            return result;
        }
        finally
        {
            if (ownsTemporary)
            {
                try
                {
                    // Do not clean up through a destination that has become a redirect.
                    ValidateExistingPath(folder, directory: true);
                    ValidateExistingPath(temporary, directory: false);
                    File.Delete(temporary);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
            }
            Marshal.FinalReleaseComObject(instance);
        }
    }

    internal static void ShowInExplorer(string source)
    {
        var item = ValidateExistingPath(source);
        Marshal.ThrowExceptionForHR(SHParseDisplayName(item, 0, out var pidl, 0, out _));
        try
        {
            // With no child array the fully-qualified item is selected in its parent.
            Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(pidl, 0, 0, 0));
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    internal static void OpenWith(nint hwnd, string source)
    {
        var item = ValidateExistingPath(source, directory: false);
        var info = new OpenAsInfo { File = item, Flags = 0x0004 }; // OAIF_EXEC: Windows presents its chooser.
        var result = SHOpenWithDialog(hwnd, ref info);
        if (result != unchecked((int)0x800704C7)) // ERROR_CANCELLED
            Marshal.ThrowExceptionForHR(result);
    }

    private static readonly Dictionary<nint, (DataTransferManager Manager,
        TypedEventHandler<DataTransferManager, DataRequestedEventArgs> Handler)> PendingShares = new();

    private static readonly Dictionary<nint, object> SharesBeingPrepared = new();

    // Called on the owning window's UI thread. Only Windows chooses a recipient.
    // This schedules the native chooser; it does not report whether a send occurred.
    internal static async Task ShareAsync(nint hwnd, string source)
    {
        var item = ValidateExistingPath(source, directory: false);
        CancelPendingShare(hwnd);
        var attempt = new object();
        SharesBeingPrepared[hwnd] = attempt;
        StorageFile file;
        try
        {
            file = await StorageFile.GetFileFromPathAsync(item);
            ValidateExistingPath(item, directory: false);
            if (!SharesBeingPrepared.TryGetValue(hwnd, out var current) || !ReferenceEquals(current, attempt))
                return; // A newer chooser or window close superseded this file.
        }
        finally
        {
            if (SharesBeingPrepared.TryGetValue(hwnd, out var current) && ReferenceEquals(current, attempt))
                SharesBeingPrepared.Remove(hwnd);
        }
        var manager = DataTransferManagerInterop.GetForWindow(hwnd);
        TypedEventHandler<DataTransferManager, DataRequestedEventArgs> handler = (_, args) =>
        {
            CancelPendingShare(hwnd);
            try
            {
                ValidateExistingPath(item, directory: false);
                args.Request.Data.Properties.Title = Path.GetFileName(item);
                args.Request.Data.SetStorageItems(new IStorageItem[] { file }, readOnly: true);
            }
            catch
            {
                args.Request.FailWithDisplayText("That local file is no longer available to share.");
            }
        };
        PendingShares[hwnd] = (manager, handler);
        try
        {
            manager.DataRequested += handler;
            DataTransferManagerInterop.ShowShareUIForWindow(hwnd);
        }
        catch
        {
            CancelPendingShare(hwnd);
            throw;
        }
    }

    internal static void CancelPendingShare(nint hwnd)
    {
        SharesBeingPrepared.Remove(hwnd);
        if (PendingShares.Remove(hwnd, out var pending))
            pending.Manager.DataRequested -= pending.Handler;
    }

    internal static string ValidateExistingPath(string source, bool? directory = null)
    {
        var full = ValidateLocalSyntax(source);
        var root = Path.GetPathRoot(full)!;
        if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram))
            throw new NotSupportedException("Choose an item on a local Windows volume.");
        var current = root;
        var components = full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var attributes = File.GetAttributes(current);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new NotSupportedException("Redirected volumes and paths are not supported.");
        foreach (var component in components)
        {
            current = Path.Combine(current, component);
            attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new NotSupportedException("Symbolic links, junctions, and redirected cloud placeholders are not supported.");
        }
        if (directory is { } required && required != ((attributes & FileAttributes.Directory) != 0))
            throw new NotSupportedException(required ? "Choose an existing local folder." : "Choose a single local file.");
        return full;
    }

    private static string ValidateLocalSyntax(string source)
    {
        if (string.IsNullOrWhiteSpace(source) || !Path.IsPathFullyQualified(source))
            throw new ArgumentException("Choose an absolute local Windows path.", nameof(source));
        var canonicalSeparators = source.Replace('/', '\\');
        var root = Path.GetPathRoot(canonicalSeparators);
        if (root is not { Length: 3 } || !char.IsAsciiLetter(root[0]) || root[1] != ':' || root[2] != '\\')
            throw new NotSupportedException("Network and device paths are not supported.");
        foreach (var part in canonicalSeparators[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "." || part == ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new NotSupportedException("Ambiguous or redirected path syntax is not supported.");
        }
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(canonicalSeparators));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] internal string File;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? Class;
        internal uint Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHOpenWithDialog(nint parent, ref OpenAsInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, nint bindContext, out nint pidl,
        uint attributes, out uint actualAttributes);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(nint folder, uint itemCount, nint items, uint flags);

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int count, nint findData, uint flags);
        void GetIDList(out nint item);
        void SetIDList(nint item);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder description, int count);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int count);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, out int iconIndex);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int iconIndex);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
