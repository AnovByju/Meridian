namespace Meridian.Shell;

internal enum HistorySwipeDirection { None, Back, Forward }

// Classify parallel two-finger motion from a single foreground HID contact stream.
// Thresholds are relative to initial finger spacing, independent of raw HID units.
internal sealed class PrecisionHistorySwipeRecognizer
{
    private bool _paired, _blocked;
    private uint _low, _high;
    private double _x, _y, _startX, _startY, _spacing, _cross, _maxStretch, _furthest;
    private long _startTime;
    internal bool NeedsTarget => !_paired && !_blocked;

    internal void Update(uint id1, uint id2, double x1, double y1, double x2, double y2, long time, bool eligible)
    {
        if (_blocked) return;
        var spacing = Math.Sqrt(Math.Pow(x1 - x2, 2) + Math.Pow(y1 - y2, 2));
        var low = Math.Min(id1, id2);
        var high = Math.Max(id1, id2);
        _x = (x1 + x2) * 0.5;
        _y = (y1 + y2) * 0.5;
        if (!_paired)
        {
            if (!eligible || low == high || spacing < 100)
            {
                Cancel();
                return;
            }
            _paired = true;
            _low = low;
            _high = high;
            _spacing = spacing;
            _startX = _x;
            _startY = _y;
            _startTime = time;
            _cross = _maxStretch = _furthest = 0;
            return;
        }
        if (_low != low || _high != high || time - _startTime > 800)
        {
            Cancel();
            return;
        }
        _cross = Math.Max(_cross, Math.Abs(_y - _startY));
        _maxStretch = Math.Max(_maxStretch, Math.Abs(spacing - _spacing));
        _furthest = Math.Max(_furthest, Math.Abs(_x - _startX));
    }

    internal HistorySwipeDirection ContactCountChanged(int active, long time)
    {
        var direction = HistorySwipeDirection.None;
        if (active > 2) Cancel();
        else if (_paired)
        {
            var dx = _x - _startX;
            var distance = Math.Abs(dx);
            var duration = time - _startTime;
            if (duration is >= 30 and <= 850 &&
                distance >= Math.Max(150, _spacing * 0.54) &&
                distance >= _cross * 2.6 &&
                _maxStretch <= _spacing * 0.20 &&
                distance >= _maxStretch * 2.6 &&
                distance >= _furthest * 0.83)
                direction = dx > 0 ? HistorySwipeDirection.Back : HistorySwipeDirection.Forward;
            Cancel();
        }
        if (active == 0) _blocked = false;
        return direction;
    }

    internal void Cancel() { _paired = false; _blocked = true; }

    internal static bool VerifyFixture()
    {
        var r = new PrecisionHistorySwipeRecognizer();
        void Start(bool target = true) => r.Update(1, 2, 100, 0, 1100, 0, 10, target);
        void Sample(int x1, int y1, int x2, int y2, long time = 130) =>
            r.Update(1, 2, x1, y1, x2, y2, time, false);
        HistorySwipeDirection End(int active = 0) => r.ContactCountChanged(active, 180);

        Start(); Sample(800, 50, 1800, 50);
        if (End(1) != HistorySwipeDirection.Back || End() != HistorySwipeDirection.None) return false;
        Start(); Sample(-600, 50, 400, 50);
        if (End() != HistorySwipeDirection.Forward) return false;
        Start(); Sample(150, 700, 1150, 700);
        if (End() != HistorySwipeDirection.None) return false;
        Start(); Sample(700, 470, 1700, 470);
        if (End() != HistorySwipeDirection.None) return false;
        Start(); Sample(410, 0, 790, 0);
        if (End() != HistorySwipeDirection.None) return false;
        Start(); Sample(800, 0, 1800, 0); r.ContactCountChanged(3, 145);
        if (End() != HistorySwipeDirection.None) return false;
        Start(false); Sample(800, 0, 1800, 0);
        if (End() != HistorySwipeDirection.None) return false;
        Start(); Sample(1200, 0, 2200, 0); Sample(660, 0, 1660, 0, 159);
        if (End() != HistorySwipeDirection.None) return false;
        Start(); Sample(800, 0, 1800, 0, 850);
        return End() == HistorySwipeDirection.None;
    }
}
