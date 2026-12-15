namespace Meridian.Shell;

/// <summary>Gates writes and recycling of a physical Vault folder across regular windows.</summary>
internal static class VaultFolderLease
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, int> Writes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Recycling = new(StringComparer.OrdinalIgnoreCase);

    internal static IDisposable StartWrite(string folder)
    {
        folder = Path.GetFullPath(folder);
        lock (Gate)
        {
            if (Recycling.Contains(folder)) throw new IOException("This Vault folder is being recycled.");
            Writes[folder] = Writes.GetValueOrDefault(folder) + 1;
            return new Token(folder, false);
        }
    }

    internal static IDisposable? TryStartRecycle(string folder)
    {
        folder = Path.GetFullPath(folder);
        lock (Gate)
        {
            if (Writes.ContainsKey(folder) || !Recycling.Add(folder)) return null;
            return new Token(folder, true);
        }
    }

    private sealed class Token(string folder, bool recycling) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (Gate)
            {
                if (recycling) Recycling.Remove(folder);
                else if (Writes[folder] == 1) Writes.Remove(folder);
                else Writes[folder]--;
            }
        }
    }
}
