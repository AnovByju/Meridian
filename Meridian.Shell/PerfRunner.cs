using System.Diagnostics;
using Microsoft.UI.Xaml.Media;

namespace Meridian.Shell;

internal static class PerfRunner
{
    public static async Task<int> RunAsync(MainWindow window)
    {
        await Task.Delay(800);
        var frameTimesMs = new List<double>();
        var sw = Stopwatch.StartNew();
        long lastTicks = sw.ElapsedTicks;

        void OnRendering(object? s, object e)
        {
            long now = sw.ElapsedTicks;
            double ms = (now - lastTicks) * 1000.0 / Stopwatch.Frequency;
            lastTicks = now;
            if (ms > 0 && ms < 1000)
                frameTimesMs.Add(ms);
        }

        CompositionTarget.Rendering += OnRendering;
        var proc = Process.GetCurrentProcess();
        long memBefore = proc.WorkingSet64;

        for (int i = 0; i < 20; i++)
        {
            var tab = await window.OpenTabAsync(window.StartPageUri, activate: true);
            await Task.Delay(60);
            await window.CloseTabAsync(tab);
            await Task.Delay(40);
        }

        proc.Refresh();
        long memAfter = proc.WorkingSet64;
        CompositionTarget.Rendering -= OnRendering;

        frameTimesMs.Sort();
        double p95 = frameTimesMs.Count > 0
            ? frameTimesMs[(int)Math.Clamp(Math.Ceiling(frameTimesMs.Count * 0.95) - 1, 0, frameTimesMs.Count - 1)]
            : 0;
        double avg = frameTimesMs.Count > 0 ? frameTimesMs.Average() : 0;
        double memDeltaMb = (memAfter - memBefore) / (1024.0 * 1024.0);

        var perfPath = @"c:\379\theSafariProject\spec\perf.txt";
        Directory.CreateDirectory(Path.GetDirectoryName(perfPath)!);
        File.WriteAllText(perfPath,
            $"Meridian --perf (20 tab open/close cycles)\n" +
            $"Frames: {frameTimesMs.Count}\n" +
            $"AvgFrameMs: {avg:F2}\n" +
            $"P95FrameMs: {p95:F2}\n" +
            $"MemoryBeforeMB: {memBefore / (1024.0 * 1024.0):F1}\n" +
            $"MemoryAfterMB: {memAfter / (1024.0 * 1024.0):F1}\n" +
            $"MemoryDeltaMB: {memDeltaMb:+0.0;-0.0;0.0}\n");

        return 0;
    }
}
