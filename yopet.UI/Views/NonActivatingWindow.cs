using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace yopet.Views;

/// <summary>
/// Win32 窗口样式辅助：让气泡窗口永不抢焦点（无边框全屏游戏下也不会被踢出全屏）。
/// 从 PetWindow.axaml.cs 抽出的平台互操作细节。
/// </summary>
internal static class NonActivatingWindow
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    /// <summary>给气泡所在窗口加上 NOACTIVATE + TOOLWINDOW 样式（仅 Windows 生效，失败静默忽略）。</summary>
    public static void Apply(Control? visual)
    {
        if (!OperatingSystem.IsWindows() || visual is null) return;

        try
        {
            var handle = (TopLevel.GetTopLevel(visual))?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) return;

            var ex = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
            var target = ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            if (target != ex) SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(target));
        }
        catch
        {
            // 拿不到句柄就算了，别因为这个小功能把气泡弄挂
        }
    }
}
