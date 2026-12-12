using System.Runtime.InteropServices;

namespace yopet.Core.Platform;

/// <summary>
/// 全屏前台检测。
/// 当有独占全屏应用（游戏、D3D 全屏播放器等）在前台时，绝不能弹出自己的窗口：
/// 一旦有窗口出现，系统会把这个应用的独占全屏踢掉，游戏直接最小化回桌面。
/// 所以气泡在这类场景下干脆不弹。
/// </summary>
public static class FullscreenGuard
{
    // SHQueryUserNotificationState 的返回值
    private const int QUNS_BUSY = 2;
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    private const int QUNS_PRESENTATION_MODE = 4;

    private const int MONITOR_DEFAULTTONEAREST = 2;

    private static long _lastCheckTicks = -100000;
    private static bool _lastResult;
    private const long CacheMs = 1000;

    /// <summary>前台是否有全屏应用在跑（结果缓存 1 秒，属性会被数据绑定频繁读取）。</summary>
    public static bool IsForegroundFullscreen
    {
        get
        {
            var now = Environment.TickCount64;
            if (now - _lastCheckTicks < CacheMs) return _lastResult;

            _lastCheckTicks = now;
            try
            {
                _lastResult = Detect();
            }
            catch
            {
                _lastResult = false;
            }

            return _lastResult;
        }
    }

    private static bool Detect()
    {
        if (!OperatingSystem.IsWindows()) return false;

        // 1) 系统自己知道有 D3D 独占全屏 / 演示模式，这个最准
        try
        {
            if (SHQueryUserNotificationState(out var state) == 0)
            {
                if (state is QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE or QUNS_BUSY)
                    return true;
            }
        }
        catch
        {
            // shell32 不可用时继续走几何判断
        }

        // 2) 兜底：前台窗口的矩形铺满了它所在显示器的整块屏幕（无边框全屏也吃这条）
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;

        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == (uint)Environment.ProcessId) return false; // 自己弹出的窗口不算

        if (!GetWindowRect(hwnd, out var rect)) return false;

        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return false;

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return false;

        var win = rect.ToRect();
        var scr = info.rcMonitor.ToRect();
        const int tolerance = 2;

        return win.Left <= scr.Left + tolerance
               && win.Top <= scr.Top + tolerance
               && win.Right >= scr.Right - tolerance
               && win.Bottom >= scr.Bottom - tolerance;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;

        public readonly (int Left, int Top, int Right, int Bottom) ToRect()
            => (Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);
}
