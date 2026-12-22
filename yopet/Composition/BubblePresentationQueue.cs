using System.ComponentModel;
using Avalonia.Controls;
using yopet.Core.Interfaces;
using yopet.UI;
using yopet.ViewModels;

namespace yopet.Composition;

/// <summary>
/// 非交互式气泡的统一表现协调器：
///   - 文本气泡与自定义气泡共用同一个显示槽位，自定义内容占用时文本消息暂存为待显示；
///   - 自定义内容被清空后自动补显最近一条待显示文本，避免脚本结果、提示语被卡片盖住后丢失；
///   - 为排队消息（Agent hooks 等）提供「等待气泡槽位可用」的门闩，避免和卡片互相覆盖。
/// 必须在 UI 线程操作控件；跨线程调用会投递到 UI 线程。
/// </summary>
internal sealed class BubblePresentationQueue : IDisposable
{
    private readonly PetWindow _window;
    private readonly PetViewModel _vm;
    private readonly IDispatcherService _dispatcher;
    private readonly Func<bool> _hasInteractiveBubble;
    private readonly List<TaskCompletionSource<bool>> _slotWaiters = [];

    private (string Title, string Text)? _pendingText;
    private bool _pendingTextPriority;
    private bool _disposed;

    public BubblePresentationQueue(
        PetWindow window,
        PetViewModel vm,
        IDispatcherService dispatcher,
        Func<bool> hasInteractiveBubble)
    {
        _window = window;
        _vm = vm;
        _dispatcher = dispatcher;
        _hasInteractiveBubble = hasInteractiveBubble;
        _vm.PropertyChanged += OnVmPropertyChanged;
    }

    /// <summary>
    /// 显示文本气泡；若自定义内容正占用气泡则暂存最新一条，等自定义内容结束后显示。
    /// <paramref name="prioritize"/> 为 true 时插队：立即打断非交互自定义气泡并优先展示（不会打断审批等交互气泡）。
    /// </summary>
    public void ShowThought(string title, string text, bool prioritize = false)
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            if (_vm.IsBubbleContentActive || _hasInteractiveBubble())
            {
                // 运行中 → 完成这类连续提示只保留最新一条；已有待显示的插队消息时不被普通消息覆盖
                if (prioritize || !_pendingTextPriority)
                {
                    _pendingText = (title, text);
                    _pendingTextPriority = prioritize;
                }

                if (prioritize && !_hasInteractiveBubble())
                    _window.InterruptBubbleContentForPriority();
                return;
            }

            _pendingText = null;
            _pendingTextPriority = false;
            _vm.ShowFileDropInfo(title, text);
        });
    }

    /// <summary>显示自定义气泡内容；会取消当前文本气泡，避免文本在自定义内容结束后重新冒出来。</summary>
    public void ShowBubbleContent(Control content, string? title, TimeSpan? duration)
    {
        RunOnUi(() =>
        {
            if (_disposed || _hasInteractiveBubble()) return;
            _window.ShowBubbleContent(content, title, duration: duration);
        });
    }

    /// <summary>等待气泡槽位空闲（无自定义内容/交互气泡）后完成，供排队消息串行展示。</summary>
    public Task WaitForSlotAsync()
    {
        if (_disposed) return Task.CompletedTask;

        var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUi(() =>
        {
            if (_disposed || (!_vm.IsBubbleContentActive && !_hasInteractiveBubble()))
            {
                waiter.TrySetResult(true);
                return;
            }
            _slotWaiters.Add(waiter);
        });
        return waiter.Task;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.Equals(e.PropertyName, nameof(PetViewModel.IsBubbleContentActive), StringComparison.Ordinal))
            return;
        if (_vm.IsBubbleContentActive) return;

        // 等当前属性通知/自定义内容清理完成后再补显，避免与动画/布局同帧竞争
        _dispatcher.Post(OnCustomContentCleared);
    }

    private void OnCustomContentCleared()
    {
        if (_disposed) return;

        if (!_vm.IsBubbleContentActive && !_hasInteractiveBubble())
            ReleaseSlotWaiters();

        FlushPendingText();
    }

    private void FlushPendingText()
    {
        if (_disposed || _vm.IsBubbleContentActive || _hasInteractiveBubble()) return;
        if (_pendingText is not { } pending) return;

        _pendingText = null;
        _pendingTextPriority = false;
        _vm.ShowFileDropInfo(pending.Title, pending.Text);
    }

    private void ReleaseSlotWaiters()
    {
        if (_slotWaiters.Count == 0) return;
        var waiters = _slotWaiters.ToArray();
        _slotWaiters.Clear();
        foreach (var waiter in waiters)
            waiter.TrySetResult(true);
    }

    private void RunOnUi(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.Post(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _pendingText = null;
        _pendingTextPriority = false;
        ReleaseSlotWaiters();
    }
}
