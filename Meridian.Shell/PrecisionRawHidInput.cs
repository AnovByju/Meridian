using System.Runtime.InteropServices;

namespace Meridian.Shell;

// Read only foreground WM_INPUT reports from the Precision Touchpad's
// standard digitizer collection. No device handle is opened and no
// background input, unprocessed coordinates or reports are retained.
internal sealed class PrecisionRawHidInput : IDisposable
{
    private const uint RidInput = 0x10000003, RidiPreparsedData = 0x20000005, HidType = 2;
    private const int Success = 0x00110000;
    private const ushort Digitizer = 0x0d, Touchpad = 0x05, Finger = 0x22;
    private static PrecisionRawHidInput? _active;
    private readonly nint _hwnd;
    private readonly Func<TouchpadOverviewMode> _target;
    private readonly Action<TouchpadOverviewMode> _dispatch;
    private readonly PrecisionPinchRecognizer _recognizer = new();
    private readonly PrecisionHistorySwipeRecognizer _swipe = new();
    private readonly Func<Action<HistorySwipeDirection>?> _newSwipe;
    private Action<HistorySwipeDirection>? _finishSwipe;
    private readonly Dictionary<uint, (uint X, uint Y, bool Tip)> _contacts = new(5);
    private readonly ushort[] _usages = new ushort[16];
    private readonly byte[] _buffer = new byte[8192];
    private nint _device, _descriptor;
    private ushort[] _fingers = [];
    private int _expected;
    private long _lastReport;
    private bool _logged;

    internal PrecisionRawHidInput(nint hwnd, Func<TouchpadOverviewMode> target, Action<TouchpadOverviewMode> dispatch, Func<Action<HistorySwipeDirection>?> newSwipe)
    {
        _hwnd = hwnd;
        _target = target;
        _dispatch = dispatch;
        _newSwipe = newSwipe;
    }

    internal void Activate()
    {
        if (_active == this) return;
        if (RegisterRawInputDevices([new() { Page = Digitizer, Usage = Touchpad, Target = _hwnd }],
                1, (uint)Marshal.SizeOf<RawRegistration>()))
        {
            _active?.Reset();
            _active = this;
            Diagnostics.Log("INFO", "Precision touchpad foreground contact route registered");
        }
    }

    internal void Deactivate()
    {
        if (_active != this) return;
        RegisterRawInputDevices([new() { Page = Digitizer, Usage = Touchpad, Flags = 1 }],
            1, (uint)Marshal.SizeOf<RawRegistration>());
        _active = null;
        Reset();
    }

    private void Reset()
    {
        _recognizer.ContactCountChanged(0);
        _swipe.Cancel();
        _swipe.ContactCountChanged(0, Environment.TickCount64);
        _finishSwipe = null;
        _contacts.Clear();
        _expected = 0;
        _lastReport = 0;
    }

    internal void Observe(nint input)
    {
        if (_active != this) return;
        var headerSize = (uint)Marshal.SizeOf<RawHeader>();
        var size = (uint)_buffer.Length;
        var read = GetRawInputData(input, RidInput, _buffer, ref size, headerSize);
        if (read == uint.MaxValue || read < headerSize + 8 || read > _buffer.Length) return;
        var data = _buffer.AsSpan(0, (int)read);
        var header = MemoryMarshal.Read<RawHeader>(data);
        if (header.Type != HidType || !PrepareDevice(header.Device)) return;
        var length = MemoryMarshal.Read<uint>(data[(int)headerSize..]);
        var count = MemoryMarshal.Read<uint>(data[((int)headerSize + 4)..]);
        if (length == 0 || length > 1024 || count > 64 ||
            (ulong)length * count > (ulong)read - headerSize - 8) return;

        var now = Environment.TickCount64;
        if (now - _lastReport > 250) Reset();
        _lastReport = now;

        var pinned = GCHandle.Alloc(_buffer, GCHandleType.Pinned);
        try
        {
            var first = pinned.AddrOfPinnedObject() + (int)headerSize + 8;
            for (var i = 0; i < count; i++) ObserveReport(first + i * (int)length, length);
        }
        finally { pinned.Free(); }
    }

    private bool PrepareDevice(nint device)
    {
        if (device == _device) return _descriptor != 0 && _fingers.Length != 0;
        FreeDescriptor();
        Reset();
        _device = device;
        if (device == 0) return false;

        uint length = 0;
        if (GetRawInputDeviceInfo(device, RidiPreparsedData, 0, ref length) == uint.MaxValue ||
            length is < 32 or > 65536) return false;
        _descriptor = Marshal.AllocHGlobal((int)length);
        if (GetRawInputDeviceInfo(device, RidiPreparsedData, _descriptor, ref length) == uint.MaxValue ||
            HidP_GetCaps(_descriptor, out var caps) != Success || caps.UsagePage != Digitizer || caps.Usage != Touchpad ||
            caps.LinkCount is < 1 or > 64)
        {
            FreeDescriptor();
            return false;
        }

        uint count = caps.LinkCount;
        var nodes = new LinkNode[count];
        if (HidP_GetLinkCollectionNodes(nodes, ref count, _descriptor) != Success || count > nodes.Length)
        {
            FreeDescriptor();
            return false;
        }

        _fingers = Enumerable.Range(1, (int)count - 1)
            .Where(i => nodes[i].Page == Digitizer && nodes[i].Usage == Finger)
            .Select(i => (ushort)i).Take(12).ToArray();
        return _fingers.Length != 0;
    }

    private void ObserveReport(nint report, uint length)
    {
        if (!Value(Digitizer, 0, 0x54, report, length, out var reported) || reported > 12) return;
        if (reported != 0)
        {
            _contacts.Clear();
            _expected = (int)reported;
        }
        else if (_expected == 0)
        {
            // A zero count without a pending hybrid frame means contacts lifted.
            FinishFrame(0);
            return;
        }

        foreach (var finger in _fingers)
        {
            if (_contacts.Count >= _expected) break;
            if (!Value(Digitizer, finger, 0x51, report, length, out var id) ||
                !Value(1, finger, 0x30, report, length, out var x) ||
                !Value(1, finger, 0x31, report, length, out var y)) continue;
            uint usageCount = (uint)_usages.Length;
            if (HidP_GetUsages(0, Digitizer, finger, _usages, ref usageCount, _descriptor, report, length) != Success ||
                usageCount > _usages.Length) continue;
            var tip = Array.IndexOf(_usages, (ushort)0x42, 0, (int)usageCount) >= 0;
            _contacts.TryAdd(id, (x, y, tip));
        }
        if (_contacts.Count < _expected) return;
        var active = _contacts.Where(pair => pair.Value.Tip).ToArray();
        _expected = 0;
        _contacts.Clear();
        if (!_logged)
        {
            _logged = true;
            Diagnostics.Log("INFO", "Precision touchpad foreground HID contact frame received");
        }
        if (active.Length != 2)
        {
            FinishFrame(active.Length);
            return;
        }

        var a = active[0]; var b = active[1];
        _recognizer.Update(a.Key, b.Key, a.Value.X, a.Value.Y, b.Value.X, b.Value.Y,
            _recognizer.NeedsTarget ? _target() : TouchpadOverviewMode.None);

        var first = _swipe.NeedsTarget;
        if (first) _finishSwipe = _newSwipe();
        _swipe.Update(a.Key, b.Key, a.Value.X, a.Value.Y, b.Value.X, b.Value.Y,
            _lastReport, first && _finishSwipe is not null);
    }

    private bool Value(ushort page, ushort link, ushort usage, nint report, uint length, out uint value) =>
        HidP_GetUsageValue(0, page, link, usage, out value, _descriptor, report, length) == Success;

    private void FinishFrame(int active)
    {
        var action = _recognizer.ContactCountChanged(active);
        var direction = _swipe.ContactCountChanged(active, _lastReport);
        var finish = _finishSwipe;
        _finishSwipe = null;
        if (action == TouchpadOverviewMode.None && direction != HistorySwipeDirection.None)
            finish?.Invoke(direction);
        if (action != TouchpadOverviewMode.None)
        {
            Diagnostics.Log("INFO", "Precision touchpad recognized foreground HID pinch");
            _dispatch(action);
        }
    }

    private void FreeDescriptor()
    {
        if (_descriptor != 0) Marshal.FreeHGlobal(_descriptor);
        _descriptor = 0;
        _fingers = [];
    }

    public void Dispose()
    {
        Deactivate();
        FreeDescriptor();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawRegistration { public ushort Page, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RawHeader { public uint Type, Size; public nint Device, Param; }
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct HidCaps
    {
        [FieldOffset(0)] public ushort Usage;
        [FieldOffset(2)] public ushort UsagePage;
        [FieldOffset(44)] public ushort LinkCount;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct LinkNode
    {
        public ushort Usage, Page, Parent, Children, NextSibling, FirstChild;
        public uint CollectionBits;
        public nint UserContext;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool RegisterRawInputDevices([In] RawRegistration[] devices, uint count, uint size);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetRawInputData(nint input, uint command, [Out] byte[] buffer, ref uint size, uint headerSize);
    [DllImport("user32.dll", EntryPoint="GetRawInputDeviceInfoW", ExactSpelling = true)]
    private static extern uint GetRawInputDeviceInfo(nint device, uint command, nint data, ref uint size);
    [DllImport("hid.dll", ExactSpelling = true)]
    private static extern int HidP_GetCaps(nint preparsed, out HidCaps caps);
    [DllImport("hid.dll", ExactSpelling = true)]
    private static extern int HidP_GetLinkCollectionNodes([Out] LinkNode[] nodes, ref uint count, nint preparsed);
    [DllImport("hid.dll", ExactSpelling = true)]
    private static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage,
        out uint value, nint preparsed, nint report, uint length);
    [DllImport("hid.dll", ExactSpelling = true)]
    private static extern int HidP_GetUsages(int type, ushort page, ushort link, [Out] ushort[] usages,
        ref uint count, nint preparsed, nint report, uint length);
}