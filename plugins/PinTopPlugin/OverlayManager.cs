using static PinTopPlugin.Win32Native;
using static PinTopPlugin.Win32Const;

namespace PinTopPlugin;

/// <summary>Overlay 管理器 —— 协调策略选择、生命周期、事件响应</summary>
internal class OverlayManager
{
    private readonly object _gate = new();
    private IOverlayStyle _style = new BorderStyle();
    private string _styleName = "border";
    private OverlayConfig _cfg = new();
    private readonly HashSet<IntPtr> _pinned;
    private readonly Dictionary<IntPtr, IntPtr[]> _overlays = new();
    private IntPtr _msgWnd;

    // ── 事件钩子引用 ──
    public WinEventDelegate? DestroyHandler { get; private set; }
    public WinEventDelegate? LocationHandler { get; private set; }
    public WinEventDelegate? ShowHideHandler { get; private set; }
    public IntPtr DestroyHook { get; set; }
    public IntPtr LocationHook { get; set; }
    public IntPtr ShowHideHook { get; set; }

    public string OverlayClassName { get; set; } = "";

    public OverlayManager(HashSet<IntPtr> pinned)
    {
        _pinned = pinned;
    }

    public void RegisterEventHandlers()
    {
        lock (_gate)
        {
            DestroyHandler = OnWindowDestroyed;
            LocationHandler = OnLocationChanged;
            ShowHideHandler = OnWindowShowHide;

            DestroyHook = SetWinEventHook(EVENT_OBJECT_DESTROY, EVENT_OBJECT_DESTROY,
                IntPtr.Zero, DestroyHandler, 0, 0, WINEVENT_OUTOFCONTEXT);
            LocationHook = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE,
                IntPtr.Zero, LocationHandler, 0, 0, WINEVENT_OUTOFCONTEXT);
            ShowHideHook = SetWinEventHook(EVENT_OBJECT_HIDE, EVENT_OBJECT_SHOW,
                IntPtr.Zero, ShowHideHandler, 0, 0, WINEVENT_OUTOFCONTEXT);
        }
    }

    public void RefreshAll(OverlayConfig cfg, string styleName, IntPtr msgWnd)
    {
        lock (_gate)
        {
            _cfg = cfg;
            _styleName = styleName;
            _msgWnd = msgWnd;

            if (_cfg.Brush != IntPtr.Zero)
            {
                DeleteObject(_cfg.Brush);
                _cfg.Brush = IntPtr.Zero;
            }
            _cfg.Brush = CreateSolidBrush(_cfg.ColorBgr);

            _style = styleName switch
            {
                "corner" => new CornerStyle(),
                "flash" => new FlashStyle(),
                _ => new BorderStyle(),
            };

            List<IntPtr> snapshot;
            lock (_pinned) snapshot = _pinned.ToList();
            foreach (var h in snapshot)
            {
                Remove(h);
                Create(h);
            }
        }
    }

    public void Create(IntPtr targetHwnd)
    {
        lock (_gate)
        {
            if (_overlays.ContainsKey(targetHwnd)) return;

            var overlays = _style.Apply(targetHwnd, _cfg);
            if (_style.IsPersistent && overlays != null)
            {
                _overlays[targetHwnd] = overlays;
                _style.Update(targetHwnd, overlays, _cfg);
            }
        }
    }

    public void Update(IntPtr targetHwnd)
    {
        lock (_gate)
        {
            if (_overlays.TryGetValue(targetHwnd, out var overlays))
                _style.Update(targetHwnd, overlays, _cfg);
        }
    }

    public void Remove(IntPtr targetHwnd)
    {
        lock (_gate)
        {
            if (!_overlays.Remove(targetHwnd, out var overlays)) return;
            _style.Remove(overlays);
        }
    }

    public void HideOverlay(IntPtr targetHwnd)
    {
        lock (_gate)
        {
            if (_overlays.TryGetValue(targetHwnd, out var overlays))
                foreach (var h in overlays)
                    if (h != IntPtr.Zero) ShowWindow(h, 0);
        }
    }

    public void ShowOverlay(IntPtr targetHwnd)
    {
        lock (_gate)
        {
            if (_overlays.TryGetValue(targetHwnd, out var overlays))
            {
                foreach (var h in overlays)
                    if (h != IntPtr.Zero) ShowWindow(h, 8);
                _style.Update(targetHwnd, overlays, _cfg);
            }
        }
    }

    public void Cleanup()
    {
        lock (_gate)
        {
            if (DestroyHook != IntPtr.Zero) { UnhookWinEvent(DestroyHook); DestroyHook = IntPtr.Zero; }
            if (LocationHook != IntPtr.Zero) { UnhookWinEvent(LocationHook); LocationHook = IntPtr.Zero; }
            if (ShowHideHook != IntPtr.Zero) { UnhookWinEvent(ShowHideHook); ShowHideHook = IntPtr.Zero; }

            foreach (var kv in _overlays.ToList())
            {
                _style.Remove(kv.Value);
                _overlays.Remove(kv.Key);
            }
            if (_cfg.Brush != IntPtr.Zero) { DeleteObject(_cfg.Brush); _cfg.Brush = IntPtr.Zero; }
            _msgWnd = IntPtr.Zero;
        }
    }

    // ── 事件回调（由 Windows 在消息泵线程上调用，异常绝不能越过 native 回调边界）──

    private void OnLocationChanged(IntPtr hHook, uint evt, IntPtr hwnd, int idObj, int idChild, uint dwThread, uint dwTime)
    {
        try
        {
            if (idObj != 0) return;
            Update(hwnd);
        }
        catch { }
    }

    private void OnWindowDestroyed(IntPtr hHook, uint evt, IntPtr hwnd, int idObj, int idChild, uint dwThread, uint dwTime)
    {
        try
        {
            if (idObj != 0) return;

            bool wasPinned;
            lock (_pinned) wasPinned = _pinned.Remove(hwnd);
            if (!wasPinned) return;

            Remove(hwnd);
            if (_msgWnd != IntPtr.Zero)
                PostMessage(_msgWnd, WM_REMOVE_OVERLAY, hwnd, IntPtr.Zero);
        }
        catch { }
    }

    private void OnWindowShowHide(IntPtr hHook, uint evt, IntPtr hwnd, int idObj, int idChild, uint dwThread, uint dwTime)
    {
        try
        {
            if (idObj != 0) return;

            bool pinned;
            lock (_pinned) pinned = _pinned.Contains(hwnd);
            if (!pinned) return;

            if (evt == EVENT_OBJECT_HIDE)
                HideOverlay(hwnd);
            else if (evt == EVENT_OBJECT_SHOW)
                ShowOverlay(hwnd);
        }
        catch { }
    }
}
