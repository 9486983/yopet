using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using yopet.Core.Models;
using yopet.ViewModels;

namespace yopet.Views;

/// <summary>
/// 宠物窗口上的文件拖放处理：
/// 拖入时按扩展名/类型筛选匹配的文件动作并弹出径向菜单；松手时先走插件文件管线，
/// 没人认领再执行已激活的默认文件动作。
/// 从 PetWindow.axaml.cs 抽出的独立流程。
/// </summary>
internal sealed class PetFileDropHandler
{
    private readonly Window _owner;
    private readonly Control _petBody;
    private readonly Func<PetViewModel?> _vm;

    public PetFileDropHandler(Window owner, Control petBody, Func<PetViewModel?> vm)
    {
        _owner = owner;
        _petBody = petBody;
        _vm = vm;
    }

    public void OnDragEnter(DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.Copy;
        var vm = _vm();
        if (vm == null) return;
        if (vm.IsActivated) return;
        if (vm.FileActions.Count == 0) return;

        var (exts, tp) = TryGetDropInfo(e);
        var actions = vm.FileActions.Where(a => a.Matches(exts, tp)).ToList();
        if (actions.Count == 0) return;
        var b = _petBody.Bounds;
        var pt = _owner.PointToScreen(new Point(b.X + b.Width / 2, b.Y + b.Height / 2));
        FileRadialMenu.ShowDuringDrag(_owner, actions, pt, act => vm.ActivateAction(act));
    }

    public void OnDragOver(DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.Copy;
    }

    public void OnDragLeave(DragEventArgs e)
    {
        _vm()?.ShowReaction("\U0001f44b");
    }

    public async Task OnDropAsync(DragEventArgs e)
    {
        var vm = _vm();
        if (vm == null) return;

        var files = ReadFilesSync(e);
        if (files.Length == 0) return;

        // 先交给插件文件管线（Chain of Responsibility）；没人认领再回退到原来的激活动作
        var (_, itemType) = TryGetDropInfo(e);
        try
        {
            if (await vm.TryHandleDropAsync(files, itemType)) return;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[FilePipeline] {ex}");
        }

        if (!vm.IsActivated || vm.ActivatedFileAction?.ActionCallback == null) return;
        vm.ShowReaction("\U0001f4cc");
        // 插件回调有独立异常边界：插件炸了不能把宠物一起带走
        yopet.UI.PluginCallbacks.Fire(() => vm.ActivatedFileAction.ActionCallback(files),
            vm.ActivatedFileAction.Name);
    }

    private static (HashSet<string>, ItemType) TryGetDropInfo(DragEventArgs e)
    {
        try
        {
            var items = e.DataTransfer?.TryGetFiles();
            if (items == null || !items.Any()) return ([], ItemType.Both);
            var isDir = items[0] is IStorageFolder;
            var exts = new HashSet<string>();
            foreach (var item in items)
            {
                var ext = Path.GetExtension(item.Path.LocalPath)?.ToLowerInvariant();
                if (!string.IsNullOrEmpty(ext)) exts.Add(ext);
            }
            return (exts, isDir ? ItemType.Folder : ItemType.File);
        }
        catch { return ([], ItemType.Both); }
    }

    private static string[] ReadFilesSync(DragEventArgs e)
    {
        try
        {
            var items = e.DataTransfer?.TryGetFiles();
            if (items != null) return items.Select(i => i.Path.LocalPath).ToArray();
        }
        catch { }
        return [];
    }
}
