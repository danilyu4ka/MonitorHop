namespace MonitorHop;

internal enum Direction { Left, Up, Down, Right }

internal static class MonitorMover
{
    private const int PositionTolerance = 8;
    private static readonly TimeSpan HistoryLifetime = TimeSpan.FromMinutes(30);
    private static readonly Dictionary<IntPtr, PreviousMove> PreviousMoves = new();

    private readonly record struct PreviousMove(
        uint ProcessId, string SourceDevice, string TargetDevice,
        Rectangle SourceRect, Rectangle TargetRect, DateTime MovedAtUtc);

    public static Screen? FindNeighbor(Screen source, Direction direction)
    {
        var sourceCenter = Center(source.Bounds);
        return Screen.AllScreens
            .Where(screen => screen.DeviceName != source.DeviceName)
            .Select(screen => (screen, center: Center(screen.Bounds)))
            .Where(item => direction switch
            {
                Direction.Left => item.center.X < sourceCenter.X,
                Direction.Right => item.center.X > sourceCenter.X,
                Direction.Up => item.center.Y < sourceCenter.Y,
                Direction.Down => item.center.Y > sourceCenter.Y,
                _ => false
            })
            .OrderBy(item => direction is Direction.Left or Direction.Right
                ? Math.Abs(item.center.X - sourceCenter.X) +
                  Math.Abs(item.center.Y - sourceCenter.Y) * 0.4
                : Math.Abs(item.center.Y - sourceCenter.Y) +
                  Math.Abs(item.center.X - sourceCenter.X) * 0.4)
            .Select(item => item.screen)
            .FirstOrDefault();
    }

    public static Rectangle MapWindow(Rectangle window, Rectangle source, Rectangle target) =>
        MapWindow(window, source, target, window.Size);

    internal static Rectangle MapWindow(Rectangle window, Rectangle source, Rectangle target, Size targetSize)
    {
        int width = Math.Clamp(targetSize.Width, 1, target.Width);
        int height = Math.Clamp(targetSize.Height, 1, target.Height);

        double availableSourceX = Math.Max(1, source.Width - window.Width);
        double availableSourceY = Math.Max(1, source.Height - window.Height);
        double relativeX = Math.Clamp((window.Left - source.Left) / availableSourceX, 0, 1);
        double relativeY = Math.Clamp((window.Top - source.Top) / availableSourceY, 0, 1);

        int x = target.Left + (int)Math.Round(relativeX * Math.Max(0, target.Width - width));
        int y = target.Top + (int)Math.Round(relativeY * Math.Max(0, target.Height - height));
        return new Rectangle(x, y, width, height);
    }

    internal static Size ScaleForDpi(Size size, uint sourceDpi, uint targetDpi, Size limit)
    {
        double ratio = sourceDpi == 0 || targetDpi == 0 ? 1 : targetDpi / (double)sourceDpi;
        return new Size(
            (int)Math.Clamp(Math.Round(size.Width * ratio), 1, limit.Width),
            (int)Math.Clamp(Math.Round(size.Height * ratio), 1, limit.Height));
    }

    internal static bool MatchesPreviousPosition(Rectangle current, Rectangle previous) =>
        Math.Abs(current.Left - previous.Left) <= PositionTolerance &&
        Math.Abs(current.Top - previous.Top) <= PositionTolerance &&
        Math.Abs(current.Width - previous.Width) <= PositionTolerance &&
        Math.Abs(current.Height - previous.Height) <= PositionTolerance;

    public static bool Move(IntPtr hwnd, Direction direction)
    {
        if (!Native.IsWindow(hwnd)) return false;
        var source = Screen.FromHandle(hwnd);
        var target = FindNeighbor(source, direction);
        return target is not null && MoveTo(hwnd, target);
    }

    public static bool MoveTo(IntPtr hwnd, Screen target)
    {
        if (!Native.IsWindow(hwnd) || !Native.GetWindowRect(hwnd, out _) ||
            !Screen.AllScreens.Any(screen => screen.DeviceName == target.DeviceName))
            return false;

        var source = Screen.FromHandle(hwnd);
        if (source.DeviceName == target.DeviceName) return false;

        var sourceWork = source.WorkingArea;
        var targetWork = target.WorkingArea;
        if (sourceWork.Width < 1 || sourceWork.Height < 1 ||
            targetWork.Width < 1 || targetWork.Height < 1)
            return false;

        bool maximized = Native.IsZoomed(hwnd);
        if (maximized) Native.ShowWindow(hwnd, Native.SwRestore);
        if (!Native.GetWindowRect(hwnd, out var current))
        {
            if (maximized) Native.ShowWindow(hwnd, Native.SwMaximize);
            return false;
        }

        var original = current.ToRectangle();
        uint sourceDpi = Native.GetDpiForWindow(hwnd);
        Native.GetWindowThreadProcessId(hwnd, out uint processId);
        PruneHistory();
        PreviousMove previous = default;
        bool returnTrip = !maximized && processId != 0 &&
            PreviousMoves.TryGetValue(hwnd, out previous) &&
            previous.ProcessId == processId &&
            previous.SourceDevice == target.DeviceName &&
            previous.TargetDevice == source.DeviceName &&
            MatchesPreviousPosition(original, previous.TargetRect);

        // First move the window, then let its own DPI-change handler choose a size.
        var destination = returnTrip
            ? FitToWorkArea(previous.SourceRect, targetWork)
            : MapWindow(original, sourceWork, targetWork);
        bool moved = Native.SetWindowPos(hwnd, IntPtr.Zero,
            destination.Left, destination.Top, destination.Width, destination.Height,
            Native.SwpNoZOrder | Native.SwpNoActivate);

        // Keep the same logical (DPI-adjusted) size when possible. A wide window
        // fills a smaller display instead of becoming a narrow strip on it.
        if (moved && Native.GetWindowRect(hwnd, out var actualRect) &&
            Screen.FromHandle(hwnd).DeviceName == target.DeviceName)
        {
            var actual = actualRect.ToRectangle();
            uint targetDpi = Native.GetDpiForWindow(hwnd);
            Size scaled = ScaleForDpi(original.Size, sourceDpi, targetDpi, targetWork.Size);
            var preferredSize = new Size(
                Math.Min(targetWork.Width, Math.Max(scaled.Width, actual.Width)),
                Math.Min(targetWork.Height, Math.Max(scaled.Height, actual.Height)));
            var aligned = returnTrip
                ? FitToWorkArea(previous.SourceRect, targetWork)
                : MapWindow(original, sourceWork, targetWork, preferredSize);
            if (Math.Abs(actual.Left - aligned.Left) > 2 || Math.Abs(actual.Top - aligned.Top) > 2 ||
                Math.Abs(actual.Width - aligned.Width) > 2 || Math.Abs(actual.Height - aligned.Height) > 2)
                Native.SetWindowPos(hwnd, IntPtr.Zero,
                    aligned.Left, aligned.Top, aligned.Width, aligned.Height,
                    Native.SwpNoZOrder | Native.SwpNoActivate);

            if (!maximized && processId != 0 && Native.GetWindowRect(hwnd, out var finalRect))
            {
                if (returnTrip) PreviousMoves.Remove(hwnd);
                else RememberMove(hwnd, new PreviousMove(processId, source.DeviceName,
                    target.DeviceName, original, finalRect.ToRectangle(), DateTime.UtcNow));
            }
        }
        if (maximized) Native.ShowWindow(hwnd, Native.SwMaximize);
        return moved;
    }

    private static Rectangle FitToWorkArea(Rectangle window, Rectangle work)
    {
        int width = Math.Clamp(window.Width, 1, work.Width);
        int height = Math.Clamp(window.Height, 1, work.Height);
        int x = Math.Clamp(window.Left, work.Left, work.Right - width);
        int y = Math.Clamp(window.Top, work.Top, work.Bottom - height);
        return new Rectangle(x, y, width, height);
    }

    private static void RememberMove(IntPtr hwnd, PreviousMove move)
    {
        if (PreviousMoves.Count >= 64 && !PreviousMoves.ContainsKey(hwnd))
        {
            var oldest = PreviousMoves.MinBy(entry => entry.Value.MovedAtUtc);
            PreviousMoves.Remove(oldest.Key);
        }
        PreviousMoves[hwnd] = move;
    }

    private static void PruneHistory()
    {
        var cutoff = DateTime.UtcNow - HistoryLifetime;
        foreach (var hwnd in PreviousMoves
            .Where(entry => entry.Value.MovedAtUtc < cutoff || !Native.IsWindow(entry.Key))
            .Select(entry => entry.Key).ToArray())
            PreviousMoves.Remove(hwnd);
    }

    private static Point Center(Rectangle rectangle) =>
        new(rectangle.Left + rectangle.Width / 2, rectangle.Top + rectangle.Height / 2);
}
