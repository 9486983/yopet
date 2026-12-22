using System.ComponentModel;
using Avalonia.Controls;
using yopet.Core.Interfaces;
using yopet.UI;
using yopet.ViewModels;

namespace yopet.Composition;

/// <summary>
/// 非交互式气泡的统一表现协调器：
///   - 文本气泡、自定义气泡与排队消息共用同一个显示槽位；
///   - <c>prioritize=true</c> 的通知插队立即显示（不打断审批等交互气泡）；
///   - <c>prioritize=false</c> 的自定义气泡进入队列，等当前气泡（含 Hooks 排队消息）结束后再展示；
///   - 自定义内容占用时文本消息暂存为待显示，结束后自动补显；
///   - 为排队消息（Agent hooks 等）提供「等待气泡槽位空闲」的门闩，保证队列顺序不互相覆盖。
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
    private (Control Content, string? Title, TimeSpan? Duration)? _pendingCustom;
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

    private bool IsSlotBusy =>
        _vm.IsBubbleContentActive || _vm.IsShowingThought || _vm.IsReacting || _hasInteractiveBubble();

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

    /// <summary>
    /// 显示自定义气泡内容。
    /// <paramref name="prioritize"/> 为 true 时立即插队展示（替换当前非交互气泡）；
    /// 为 false 时若气泡正忙则排队，等当前气泡/排队消息结束后再展示。
    /// </summary>
    public void ShowBubbleContent(Control content, string? title, TimeSpan? duration, bool prioritize = false)
    {
        RunOnUi(() =>
        {
            if (_disposed || _hasInteractiveBubble()) return;

            // 同一份卡片刷新（如悬浮模式周期刷新）：直接让 PetWindow 延长展示时间，不重新排队/重播动画
            if (_vm.IsBubbleContentActive && ReferenceEquals(_window.CurrentBubbleContent, content))
            {
                _window.ShowBubbleContent(content, title, duration: duration);
                return;
            }

            if (prioritize)
            {
                _window.ShowBubbleContent(content, title, duration: duration);
                return;
            }

            if (!IsSlotBusy && _pendingText == null && _pendingCustom == null)
            {
                _window.ShowBubbleContent(content, title, duration: duration);
                return;
            }

            // 被动通知（例如定时额度查询）：保留最新一条等待当前气泡结束后展示
            _pendingCustom = (content, title, duration);
        });
    }

    /// <summary>等待气泡槽位空闲（无自定义内容/文本/交互气泡，且没有待展示队列）后完成，供排队消息串行展示。</summary>
    public Task WaitForSlotAsync()
    {
        if (_disposed) return Task.CompletedTask;

        var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUi(() =>
        {
            if (_disposed || IsIdleWithNoPending())
            {
                waiter.TrySetResult(true);
                return;
            }
            _slotWaiters.Add(waiter);
        });
        return waiter.Task;
    }

    private bool IsIdleWithNoPending() =>
        !IsSlotBusy && _pendingText == null && _pendingCustom == null;

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var name = e.PropertyName;
        if (name != nameof(PetViewModel.IsBubbleContentActive)
            && name != nameof(PetViewModel.IsShowingThought)
            && name != nameof(PetViewModel.IsReacting))
            return;

        // 等当前属性通知/动画/布局同帧处理完成后再推进队列，避免重入
        _dispatcher.Post(OnSlotStateChanged);
    }

    private void OnSlotStateChanged()
    {
        if (_disposed) return;
        FlushPending();
    }

    private void FlushPending()
    {
        if (_disposed || _vm.IsBubbleContentActive || _hasInteractiveBubble()) return;

        if (_pendingText is { } pending && !_vm.IsShowingThought && !_vm.IsReacting)
        {
            _pendingText = null;
            _pendingTextPriority = false;
            _vm.ShowFileDropInfo(pending.Title, pending.Text);
            return;
        }

        // 文本/表情还在显示：等它结束后再轮到排队的自定义气泡
        if (_vm.IsShowingThought || _vm.IsReacting) return;

        if (_pendingCustom is { } custom)
        {
            _pendingCustom = null;
            _window.ShowBubbleContent(custom.Content, custom.Title, duration: custom.Duration);
            return;
        }

        ReleaseSlotWaiters();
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
        _pendingCustom = null;
        ReleaseSlotWaiters();
    }
}
