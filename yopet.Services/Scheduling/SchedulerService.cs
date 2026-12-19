using yopet.Services.DependencyInjection;
using yopet.Sdk;
using yopet.Services.Scheduling;

namespace yopet.Services.Scheduling;

/// <summary>
/// 全局统一调度器 —— 进程内单例，主程序与所有插件共用。
///
/// 实现要点（替换掉原先基于 Quartz.NET 的方案）：
///   - 一个后台异步循环 + 一次「等到最近的任务到期」，没有定时器轮询、没有线程池；
///   - 所有注册/暂停/恢复 API 都是同步、非阻塞的（不再 lock + GetAwaiter().GetResult()）；
///   - 注册新任务会立即唤醒循环重算最近到期时间（<see cref="TaskCompletionSource"/> 信号，无信号量堆积）；
///   - 同一任务不会并发执行（执行期间不参与调度），执行异常只记日志不影响其它任务；
///   - 退出时取消循环，未完成的任务不再排队。
///
/// 空载时调度器只挂起在一个 <c>await</c> 上：0 CPU、0 分配。
/// </summary>
[AutoRegister]
public sealed class SchedulerService : ISchedulerService, IDisposable
{
    private readonly IPluginLogger? _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);

    /// <summary>唤醒信号：换一个新的 TCS 并完成旧的，等价于「只保留一次唤醒」，不会堆积。</summary>
    private TaskCompletionSource _signal = NewSignal();

    private CancellationTokenSource? _loopCts;
    private volatile bool _started;

    public SchedulerService(IPluginLogger? logger = null)
    {
        _logger = logger?.For("Scheduler");
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
            _loopCts = new CancellationTokenSource();
            var token = _loopCts.Token;
            _ = Task.Run(() => RunLoopAsync(token), token);
        }
        _logger?.Info("全局定时任务调度器已启动（内置）");
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (!_started) return;
            _started = false;
            cts = _loopCts;
            _loopCts = null;
            Wake();   // 让循环立刻看到取消
        }

        try { cts?.Cancel(); }
        catch (ObjectDisposedException) { }
        _logger?.Info("全局定时任务调度器已停止");
    }

    // ── 注册 ──

    public void AddJob(string jobId, string cronExpression, Func<Task> callback, string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentNullException.ThrowIfNull(callback);

        var schedule = CronSchedule.Parse(cronExpression);
        var next = schedule.GetNextOccurrence(DateTime.Now)
                   ?? throw new ArgumentException(
                       $"cron 表达式永远不会触发：\"{cronExpression}\"", nameof(cronExpression));

        Upsert(new Job
        {
            Id = jobId,
            Description = description ?? "",
            Callback = callback,
            Cron = schedule,
            DueAt = next,
        });
    }

    public void AddIntervalJob(string jobId, TimeSpan interval, Func<Task> callback,
        string? description = null, bool runImmediately = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentNullException.ThrowIfNull(callback);
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "间隔必须大于 0");

        var now = DateTime.Now;
        Upsert(new Job
        {
            Id = jobId,
            Description = description ?? "",
            Callback = callback,
            Interval = interval,
            DueAt = runImmediately ? now : now + interval,
        });
    }

    public void AddDelayJob(string jobId, TimeSpan delay, Func<Task> callback, string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentNullException.ThrowIfNull(callback);

        Upsert(new Job
        {
            Id = jobId,
            Description = description ?? "",
            Callback = callback,
            IsOneShot = true,
            DueAt = DateTime.Now + (delay > TimeSpan.Zero ? delay : TimeSpan.Zero),
        });
    }

    private void Upsert(Job job)
    {
        lock (_gate)
        {
            _jobs[job.Id] = job;
            Wake();
        }
    }

    // ── 控制 ──

    public void RemoveJob(string jobId)
    {
        lock (_gate)
        {
            if (_jobs.Remove(jobId))
                Wake();
        }
    }

    public void PauseJob(string jobId)
    {
        lock (_gate)
        {
            if (!_jobs.TryGetValue(jobId, out var job) || job.IsPaused) return;
            job.IsPaused = true;
        }
    }

    public void ResumeJob(string jobId)
    {
        lock (_gate)
        {
            if (!_jobs.TryGetValue(jobId, out var job) || !job.IsPaused) return;
            job.IsPaused = false;

            // 暂停期间错过的 cron 不补跑：从「现在」重新算下一次
            if (job.Cron != null)
                job.DueAt = job.Cron.GetNextOccurrence(DateTime.Now) ?? DateTime.MaxValue;

            Wake();
        }
    }

    public List<(string JobId, string Description, bool IsRunning)> GetJobs()
    {
        lock (_gate)
        {
            return _jobs.Values
                .Select(job => (job.Id, job.Description, !job.IsPaused))
                .ToList();
        }
    }

    // ── 调度循环 ──

    private async Task RunLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            Task waitSignal;
            List<Job> due;
            TimeSpan wait = Timeout.InfiniteTimeSpan;

            lock (_gate)
            {
                // 先拿信号再扫描，避免「扫描末尾注册」丢唤醒
                waitSignal = _signal.Task;

                var now = DateTime.Now;
                due = new List<Job>(2);
                DateTime? nearest = null;

                foreach (var job in _jobs.Values)
                {
                    if (job.IsPaused || job.IsRunning) continue;

                    if (job.DueAt <= now)
                    {
                        due.Add(job);
                        job.IsRunning = true;
                    }
                    else if (nearest is null || job.DueAt < nearest)
                    {
                        nearest = job.DueAt;
                    }
                }

                if (due.Count == 0 && nearest is not null)
                    wait = nearest.Value - now;
            }

            if (due.Count > 0)
            {
                foreach (var job in due)
                    FireAndForget(job);
                continue;
            }

            try
            {
                await (wait == Timeout.InfiniteTimeSpan
                    ? waitSignal.WaitAsync(token)
                    : waitSignal.WaitAsync(wait, token)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // 到点了：下一轮扫描会把到期任务挑出来
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void FireAndForget(Job job)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await job.Callback().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.Error($"定时任务执行失败: {job.Id}", ex);
            }
            finally
            {
                lock (_gate)
                {
                    job.IsRunning = false;

                    if (job.IsOneShot)
                    {
                        // 只移除自己：执行期间可能被同 id 的新任务覆盖
                        if (_jobs.TryGetValue(job.Id, out var current) && ReferenceEquals(current, job))
                            _jobs.Remove(job.Id);
                    }
                    else if (job.Cron != null)
                    {
                        job.DueAt = job.Cron.GetNextOccurrence(DateTime.Now) ?? DateTime.MaxValue;
                    }
                    else
                    {
                        var next = job.DueAt + job.Interval;
                        // 落后太多不补跑，从当前时间重新起算
                        job.DueAt = next > DateTime.Now ? next : DateTime.Now + job.Interval;
                    }

                    Wake();
                }
            }
        });
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>唤醒调度循环：完成当前信号并换一个新的（重复调用不会堆积）。</summary>
    private void Wake()
    {
        var previous = _signal;
        _signal = NewSignal();
        previous.TrySetResult();
    }

    public void Dispose() => Stop();

    private sealed class Job
    {
        public required string Id { get; init; }
        public required Func<Task> Callback { get; init; }
        public string Description { get; init; } = "";
        public CronSchedule? Cron { get; init; }
        public TimeSpan Interval { get; init; }
        public bool IsOneShot { get; init; }
        public bool IsPaused { get; set; }
        public bool IsRunning { get; set; }
        public DateTime DueAt { get; set; }
    }
}
