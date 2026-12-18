using System.Runtime.InteropServices;

namespace Meridian.Shell;

public partial class App
{
    internal static bool TryParseLaunchUrl(string[] args, out Uri? uri)
    {
        uri = null;
        for (var i = 0; i < args.Length; i++)
        {
            var value = args[i];
            if (value.Equals("--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                i++;
                continue;
            }

            if (value.StartsWith("--", StringComparison.Ordinal)) continue;
            if (Uri.TryCreate(value, UriKind.Absolute, out var candidate) &&
                candidate.Scheme is "http" or "https")
            {
                uri = candidate;
                return true;
            }

            var path = candidate is { IsFile: true, IsLoopback: true, IsUnc: false } &&
                       value.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                ? candidate.LocalPath
                : value;
            // Only launch intended local web documents. In particular, do not
            // resolve a network path (including UNC or device paths) or an ADS.
            if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
                path[2] is not ('\\' or '/') || path.AsSpan(2).Contains(':'))
                continue;
            if (Path.GetExtension(path).ToLowerInvariant() is not
                (".pdf" or ".htm" or ".html" or ".shtml" or ".xht" or ".xhtml"))
                continue;
            if (!File.Exists(path)) continue;
            // Use a URI builder so a literal #, %, or space in a file name
            // cannot turn into a URL fragment or percent escape.
            var file = new UriBuilder(Uri.UriSchemeFile, "")
            {
                Path = Path.GetFullPath(path).Replace("%", "%25", StringComparison.Ordinal)
            }.Uri;
            uri = file;
            return true;
        }

        return false;
    }

    internal static string[] SplitRedirectedLaunchArguments(string arguments)
    {
        // argv[0] follows different quote rules. Supply a dummy executable so
        // the actual arguments are parsed with the normal Windows rules.
        var argv = CommandLineToArgvW("meridian.exe " + arguments, out var count);
        if (argv == 0) return [];
        try
        {
            var values = new string[Math.Max(0, count - 1)];
            for (var i = 1; i < count; i++)
                values[i - 1] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
            return values;
        }
        finally { _ = LocalFree(argv); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LocalFree(nint buffer);
}
