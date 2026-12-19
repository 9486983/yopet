using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using yopet.ViewModels;

namespace yopet.Views;

/// <summary>
/// 宠物窗口的手动拖拽：按下记录起点 → 移动时同步窗口位置并按水平位移切换跑动方向 → 松手回到待机。
/// 同时记录「本次按下期间是否真的拖动过」，供单击判定排除拖拽。
/// 从 PetWindow.axaml.cs 抽出的纯输入状态机，不依赖窗口控件细节。
/// </summary>
internal sealed class PetDragController
{
    private const double DragThreshold = 4; // 拖拽判定阈值（屏幕像素）

    private readonly Window _window;
    private readonly Func<PetViewModel?> _vm;

    private bool _isDragging;
    private bool _dragMoved; // 本次按下期间是否发生了拖拽位移
    private PixelPoint _dragStartWinPos; // 按下时的窗口 Position
    private PixelPoint _dragStartScreenMouse; // 按下时鼠标屏幕坐标
    private int _lastScreenX; // 上一帧鼠标屏幕 X 坐标

    public PetDragController(Window window, Func<PetViewModel?> vm)
    {
        _window = window;
        _vm = vm;
    }

    /// <summary>本次按下期间是否发生了拖拽位移。</summary>
    public bool DragMoved => _dragMoved;

    public void ResetMoved() => _dragMoved = false;

    public void OnPointerPressed(PointerPressedEventArgs e)
    {
        try
        {
            if (!e.GetCurrentPoint(_window).Properties.IsLeftButtonPressed) return;
            _isDragging = true;
            _dragMoved = false;
            _dragStartWinPos = _window.Position;
            _dragStartScreenMouse = _window.PointToScreen(e.GetCurrentPoint(_window).Position);
            _lastScreenX = _dragStartScreenMouse.X;
            e.Pointer.Capture(_window);
        }
        catch
        {
            // 弹窗/切换时控件可能短暂脱离视觉树，PointToScreen 会抛异常
            _isDragging = false;
        }
    }

    public void OnPointerMoved(PointerEventArgs e)
    {
        var vm = _vm();
        if (!_isDragging || vm == null) return;

        var curPt = e.GetCurrentPoint(_window);
        if (!curPt.Properties.IsLeftButtonPressed)
        {
            EndDrag();
            return;
        }

        // 窗口位置 = 起始窗口位置 + (当前鼠标屏幕坐标 - 起始鼠标屏幕坐标)
        var curScreen = _window.PointToScreen(curPt.Position);
        if (Math.Abs(curScreen.X - _dragStartScreenMouse.X) > DragThreshold ||
            Math.Abs(curScreen.Y - _dragStartScreenMouse.Y) > DragThreshold)
        {
            _dragMoved = true;
        }
        _window.Position = new PixelPoint(
            _dragStartWinPos.X + (curScreen.X - _dragStartScreenMouse.X),
            _dragStartWinPos.Y + (curScreen.Y - _dragStartScreenMouse.Y));

        // 根据鼠标屏幕坐标增量判断方向
        var dScreenX = curScreen.X - _lastScreenX;
        _lastScreenX = curScreen.X;
        if (Math.Abs(dScreenX) > 1)
            vm.AnimCurrentRow = dScreenX > 0 ? 1 : 2;
    }

    public void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (!_isDragging) return;

        // 兜底：即使没有收到 PointerMoved，松手位置明显偏离也视为拖拽
        try
        {
            var cur = _window.PointToScreen(e.GetCurrentPoint(_window).Position);
            if (Math.Abs(cur.X - _dragStartScreenMouse.X) > DragThreshold ||
                Math.Abs(cur.Y - _dragStartScreenMouse.Y) > DragThreshold)
            {
                _dragMoved = true;
            }
        }
        catch { }

        EndDrag();
    }

    private void EndDrag()
    {
        _isDragging = false;
        _lastScreenX = 0;
        _vm()?.ScheduleIdleAfterDrag();
    }
}
