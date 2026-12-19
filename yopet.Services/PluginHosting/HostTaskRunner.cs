using yopet.Sdk;

namespace yopet.Services.PluginHosting;

/// <summary>
/// 长任务与动画轮换协调器 —— 托管当前任务令牌、动画轮换循环和「空闲」信号，
/// 供气泡队列与取消/重入逻辑复用。
/// </summary>
internal sealed class HostTaskRunner
{
    private readonly Lock _gate = new();
    private CancellationTokenSource? _currentCts;
    private TaskCompletionSource? _idleSignal;
    private volatile bool _isTaskRunning;

    /// <summary>请求宿主开始/切换动画（由 App 层转为 UI 线程调用）。</summary>
    public Action<PetAnimation>? AnimationRequested { get; set; }

    /// <summary>请求宿主停止动画。</summary>
    public Action? AnimationStopped { get; set; }

    /// <summary>长任务运行态变化（true=运行中）。</summary>
    public Action<bool>? TaskRunningChanged { get; set; }

    public void StartAnimation(PetAnimation animation) => AnimationRequested?.Invoke(animation);

    public void StopAnimation() => AnimationStopped?.Invoke();

    public Task RunWithAnimation(PetAnimation animation, Func<CancellationToken, Task> action) =>
        RunWithAnimation([animation], action);

    public async Task RunWithAnimation(IEnumerable<PetAnimation> animations, Func<CancellationToken, Task> action)
    {
        IReadOnlyList<PetAnimation> animList = animations as IReadOnlyList<PetAnimation> ?? animations.ToList();
        if (animList.Count == 0) return;

        var cts = new CancellationTokenSource();
        var idleSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_gate)
        {
            // 新任务取代旧任务（重入安全：旧 CTS 只取消，不在这里释放）
            _currentCts?.Cancel();
            _currentCts = cts;
            _idleSignal = idleSignal;
            _isTaskRunning = true;
        }
        TaskRunningChanged?.Invoke(true);

        // 动画轮换循环（取消后自然结束，由 finally 等待收敛）
        var animationLoop = RotateAnimationsAsync(animList, cts.Token);

        try { await action(cts.Token).ConfigureAwait(false); }
        finally
        {
            var isOwner = false;
            lock (_gate)
            {
                if (ReferenceEquals(_currentCts, cts))
                {
                    _currentCts = null;
                    _isTaskRunning = false;
                    isOwner = true;
                }
                if (ReferenceEquals(_idleSignal, idleSignal))
                    _idleSignal = null;
            }

            cts.Cancel();
            try { await animationLoop.ConfigureAwait(false); } catch { }
            cts.Dispose();

            if (isOwner)
            {
                AnimationStopped?.Invoke();
                TaskRunningChanged?.Invoke(false);
            }
            idleSignal.TrySetResult();
        }
    }

    private async Task RotateAnimationsAsync(IReadOnlyList<PetAnimation> animations, CancellationToken token)
    {
        var idx = 0;
        while (!token.IsCancellationRequested)
        {
            AnimationRequested?.Invoke(animations[idx % animations.Count]);
            idx++;
            try { await Task.Delay(2000, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>等待「当前无长任务」，由 <see cref="RunWithAnimation(IEnumerable{PetAnimation}, Func{CancellationToken, Task})"/> 结束时唤醒。</summary>
    public Task WaitForIdleAsync()
    {
        lock (_gate)
        {
            if (!_isTaskRunning) return Task.CompletedTask;
            return _idleSignal?.Task ?? Task.CompletedTask;
        }
    }

    public void Cancel()
    {
        CancellationTokenSource? cts;
        lock (_gate) cts = _currentCts;
        cts?.Cancel();
    }
}
