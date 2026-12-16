using System.Runtime.InteropServices;

namespace Meridian.Shell;

/// <summary>Boundary for explicit, confirmed Vault-only Recycle Bin operations.</summary>
public static class VaultRecycle
{
    private const int MaximumEntries = 10_000;
    private const int MaximumDepth = 64;
    private const FileAttributes UnsafeAttributes =
        FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline;
    private static readonly Guid FileOperationClass = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private static readonly Guid ShellItemInterface = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    internal static string GetSafePath(string vaultRoot, string candidatePath, bool directory)
    {
        string root = NormalizeLocal(vaultRoot);
        string candidate = NormalizeLocal(candidatePath);
        if (root.Length == 3 || !candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException("Only items inside the Vault can be recycled.");
        string relative = candidate[(root.Length + 1)..];
        string firstComponent = relative.Split(Path.DirectorySeparatorChar, 2)[0];
        if (firstComponent.Equals(".incoming", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Vault incoming files cannot be recycled.");

        VerifyLocalPathChain(candidate, directory);
        if (directory) VerifyDescendants(candidate);
        return candidate;
    }

    internal static string GetSafeExistingLocalPath(string path, bool directory)
    {
        var canonical = NormalizeLocal(path);
        VerifyLocalPathChain(canonical, directory);
        return canonical;
    }

    private static void VerifyLocalPathChain(string candidate, bool directory)
    {
        var chain = new Stack<string>();
        for (string? current = candidate; current is not null; current = Path.GetDirectoryName(current))
            chain.Push(current);
        foreach (string component in chain)
        {
            var attributes = SafeAttributes(component);
            if (component != candidate && !attributes.HasFlag(FileAttributes.Directory))
                throw new IOException("A Vault path parent is not a directory.");
        }

        if (SafeAttributes(candidate).HasFlag(FileAttributes.Directory) != directory)
            throw new IOException("The item changed type.");
    }

    internal static bool MoveToRecycleBin(string vaultRoot, string candidatePath, bool directory)
    {
        // IFileOperation requires an STA. Callers should run this method off their UI thread.
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            bool recycled = false;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
            var thread = new Thread(() =>
            {
                try { recycled = MoveToRecycleBin(vaultRoot, candidatePath, directory); }
                catch (Exception ex) { failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            failure?.Throw();
            return recycled;
        }

        string path = GetSafePath(vaultRoot, candidatePath, directory);
        IFileOperation? operation = null;
        IntPtr item = IntPtr.Zero;
        IntPtr callback = IntPtr.Zero;
        try
        {
            var cls = Type.GetTypeFromCLSID(FileOperationClass, throwOnError: true)!;
            operation = (IFileOperation)Activator.CreateInstance(cls)!;
            var iid = ShellItemInterface;
            ThrowIfFailed(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item));
            var sink = new RecycleOnlySink(() => GetSafePath(vaultRoot, path, directory));

            // Request the actual bin, stop on errors, and do not auto-answer Yes to dialogs.
            // Keep Windows' warning for actions it cannot recycle.
            const uint flags = 0x0004 | 0x0040 | 0x0400 | 0x2000 | 0x4000 |
                0x00080000 | 0x00100000 | 0x20000000;
            ThrowIfFailed(operation.SetOperationFlags(flags));
            callback = Marshal.GetComInterfaceForObject(sink, typeof(IFileOperationProgressSink));
            ThrowIfFailed(operation.DeleteItem(item, callback));
            ThrowIfFailed(operation.PerformOperations());
            ThrowIfFailed(operation.GetAnyOperationsAborted(out bool aborted));
            GC.KeepAlive(sink);
            if (aborted || !sink.Recycled || ExistsAtPath(path))
                throw new IOException("Windows could not verify that the item moved to the Recycle Bin.");
            return true;
        }
        finally
        {
            if (callback != IntPtr.Zero) Marshal.Release(callback);
            if (item != IntPtr.Zero) Marshal.Release(item);
            if (operation is not null && Marshal.IsComObject(operation)) Marshal.ReleaseComObject(operation);
        }
    }

    private static string NormalizeLocal(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            (path[2] != '\\' && path[2] != '/') || path.AsSpan(2).IndexOf(':') >= 0)
            throw new IOException("Vault recycling requires a local drive-letter path.");

        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.GetPathRoot(full)!;
        if (new DriveInfo(root).DriveType != DriveType.Fixed)
            throw new IOException("Only fixed local volumes can be recycled through Vault.");

        foreach (string name in full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (name.EndsWith(' ') || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new IOException("The Vault path contains an unsupported name.");
            string stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                 "123456789¹²³".Contains(stem[3])))
                throw new IOException("The Vault path identifies a Windows device.");
        }
        return full;
    }

    private static FileAttributes SafeAttributes(string path)
    {
        var attrs = File.GetAttributes(path);
        if ((attrs & UnsafeAttributes) != 0)
            throw new IOException("Vault cannot recycle links, devices or offline items.");
        return attrs;
    }

    private static void VerifyDescendants(string root)
    {
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        int entries = 0;
        while (pending.TryPop(out var directory))
        {
            if (directory.Depth >= MaximumDepth) throw new IOException("The Vault folder is too deeply nested.");
            foreach (string child in Directory.EnumerateFileSystemEntries(directory.Path))
            {
                if (++entries > MaximumEntries) throw new IOException("The Vault folder contains too many items.");
                if (SafeAttributes(child).HasFlag(FileAttributes.Directory))
                    pending.Push((child, directory.Depth + 1));
            }
        }
    }

    private static bool ExistsAtPath(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void ThrowIfFailed(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid,
        out IntPtr item);

    // Unused slots still appear in native vtable order. Only the named operation slots below are invoked.
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int AdviseSlot();
        [PreserveSig] int UnadviseSlot();
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessageSlot();
        [PreserveSig] int SetProgressDialogSlot();
        [PreserveSig] int SetPropertiesSlot();
        [PreserveSig] int SetOwnerWindowSlot();
        [PreserveSig] int ApplyPropertiesToItemSlot();
        [PreserveSig] int ApplyPropertiesToItemsSlot();
        [PreserveSig] int RenameItemSlot();
        [PreserveSig] int RenameItemsSlot();
        [PreserveSig] int MoveItemSlot();
        [PreserveSig] int MoveItemsSlot();
        [PreserveSig] int CopyItemSlot();
        [PreserveSig] int CopyItemsSlot();
        [PreserveSig] int DeleteItem(IntPtr item, IntPtr sink);
        [PreserveSig] int DeleteItemsSlot();
        [PreserveSig] int NewItemSlot();
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true), Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hr);
        [PreserveSig] int PreRenameItem(uint flags, IntPtr item, IntPtr newName);
        [PreserveSig] int PostRenameItem(uint flags, IntPtr item, IntPtr newName, int hr, IntPtr newItem);
        [PreserveSig] int PreMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName);
        [PreserveSig] int PostMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName, int hr, IntPtr newItem);
        [PreserveSig] int PreCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName);
        [PreserveSig] int PostCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName, int hr, IntPtr newItem);
        [PreserveSig] int PreDeleteItem(uint flags, IntPtr item);
        [PreserveSig] int PostDeleteItem(uint flags, IntPtr item, int hr, IntPtr newItem);
        [PreserveSig] int PreNewItem(uint flags, IntPtr destination, IntPtr name);
        [PreserveSig] int PostNewItem(uint flags, IntPtr destination, IntPtr name, IntPtr template, uint attributes, int hr, IntPtr newItem);
        [PreserveSig] int UpdateProgress(uint total, uint completed);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class RecycleOnlySink(Func<string> verify) : IFileOperationProgressSink
    {
        private const int Abort = unchecked((int)0x80004004);
        internal bool Recycled { get; private set; }

        public int PreDeleteItem(uint flags, IntPtr item)
        {
            if ((flags & 0x80) == 0) return Abort; // TSF_DELETE_RECYCLE_IF_POSSIBLE
            try { _ = verify(); return 0; }
            catch (Exception) { return Abort; }
        }

        public int PostDeleteItem(uint flags, IntPtr item, int hr, IntPtr newItem)
        {
            Recycled = hr >= 0 && newItem != IntPtr.Zero; // Shell returns null for a permanent delete.
            return Recycled ? 0 : Abort;
        }

        public int StartOperations() => 0;
        public int FinishOperations(int hr) => 0;
        public int PreRenameItem(uint flags, IntPtr item, IntPtr newName) => Abort;
        public int PostRenameItem(uint flags, IntPtr item, IntPtr newName, int hr, IntPtr newItem) => Abort;
        public int PreMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName) => Abort;
        public int PostMoveItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName, int hr, IntPtr newItem) => Abort;
        public int PreCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName) => Abort;
        public int PostCopyItem(uint flags, IntPtr item, IntPtr destination, IntPtr newName, int hr, IntPtr newItem) => Abort;
        public int PreNewItem(uint flags, IntPtr destination, IntPtr name) => Abort;
        public int PostNewItem(uint flags, IntPtr destination, IntPtr name, IntPtr template, uint attributes, int hr, IntPtr newItem) => Abort;
        public int UpdateProgress(uint total, uint completed) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}
