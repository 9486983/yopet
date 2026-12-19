using System.Text;

namespace yopet.Services.Logging;

/// <summary>
/// 轻量级滚动文件日志，零外部依赖。
///   - 按日期分文件，自动清理旧日志（默认保留 30 天）；
///   - 缓冲写入：不再每行 flush，按「64 行 / 1 秒 / 切换日期 / 关闭」四个时机落盘；
///   - 目录不可写（例如安装在 Program Files 下）时自动回退到临时目录，日志不会静默消失。
/// </summary>
public class LoggerService : IDisposable
{
    private const int FlushEveryLines = 64;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(1);

    private string _logDir;

    /// <summary>日志目录路径（可修改；目录不可写时回退到临时目录）。</summary>
    public string LogDir
    {
        get => _logDir;
        set => _logDir = EnsureWritable(value);
    }

    private readonly int _maxDays;
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>兜底刷盘：没有新日志时，缓冲里的行也要在 1 秒内落盘。</summary>
    private readonly Timer _flushTimer;
    private string? _currentDate;
    private StreamWriter? _writer;
    private int _pendingLines;
    private DateTime _lastFlush = DateTime.MinValue;

    public LoggerService(string logDir, int maxDays = 30)
    {
        _logDir = EnsureWritable(logDir);
        _maxDays = maxDays;
        _flushTimer = new Timer(_ => _ = FlushPendingAsync(), null, FlushInterval, FlushInterval);
    }

    /// <summary>
    /// 定时把缓冲落盘。只靠「下次写入时顺带 flush」是不够的：
    /// 应用安静下来（启动完就没事干）时，缓冲区里最后几行会一直停在内存里，
    /// 进程被强杀就丢了 —— 实测只写进了 1 行。
    /// </summary>
    private async Task FlushPendingAsync()
    {
        if (_pendingLines == 0) return;

        var acquired = false;
        try
        {
            await _lock.WaitAsync().ConfigureAwait(false);
            acquired = true;
            if (_pendingLines > 0)
                FlushWriter(DateTime.Now);
        }
        catch { /* 兜底刷盘失败不影响主流程 */ }
        finally
        {
            if (acquired) _lock.Release();
        }
    }

    /// <summary>打开当天日志文件；主路径被独占时退回临时目录（并在一天内复用同一回退文件）。</summary>
    private StreamWriter OpenWriter(string primaryPath)
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        try
        {
            var stream = new FileStream(primaryPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _writerPath = primaryPath;
            return new StreamWriter(stream, encoding) { AutoFlush = false };
        }
        catch (IOException)
        {
            var fallbackDir = Path.Combine(Path.GetTempPath(), "yopet", "logs");
            Directory.CreateDirectory(fallbackDir);
            var fallback = Path.Combine(fallbackDir, Path.GetFileName(primaryPath));

            var stream = new FileStream(fallback, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _writerPath = fallback;
            return new StreamWriter(stream, encoding) { AutoFlush = false };
        }
    }

    /// <summary>当前实际写入的日志文件（主路径被占用时会指向回退路径）。</summary>
    public string? ActiveFilePath => _writerPath;

    private string? _writerPath;

    /// <summary>确保目录可写，否则回退到 <c>%TEMP%/yopet/logs</c>。</summary>
    private static string EnsureWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            return dir;
        }
        catch
        {
            var fallback = Path.Combine(Path.GetTempPath(), "yopet", "logs");
            try { Directory.CreateDirectory(fallback); } catch { }
            return fallback;
        }
    }

    private string TodayFile => Path.Combine(_logDir, $"{DateTime.Now:yyyy-MM-dd}.log");

    public async Task WriteAsync(string level, string source, string message, Exception? ex = null)
    {
        var now = DateTime.Now;
        var date = now.ToString("yyyy-MM-dd");

        var acquired = false;
        try
        {
            await _lock.WaitAsync().ConfigureAwait(false);
            acquired = true;

            // 跨天时切换文件（切换前把上一天的内容落盘）
            if (_currentDate != date)
            {
                _writer?.Dispose();
                _writer = null;
                _pendingLines = 0;
                _currentDate = date;
                CleanupOldLogs();
            }

            // 写入器的打开方式：
            //  1) FileShare.ReadWrite —— 允许日志被别的进程同时打开；
            //  2) 仍然打不开（例如另一个**旧版本**实例以 FileShare.Read 持有该文件，共享是双向协商的）
            //     就退到 %TEMP%/yopet/logs，而不是静默丢掉 —— 之前就出现过「跑起来但一行日志都没有」。
            _writer ??= OpenWriter(TodayFile);

            _writer.Write('[');
            _writer.Write(now.ToString("HH:mm:ss"));
            _writer.Write("] [");
            _writer.Write(level);
            _writer.Write("] [");
            _writer.Write(source);
            _writer.Write("] ");
            _writer.WriteLine(message);

            if (ex != null)
            {
                _writer.Write("  Exception: ");
                _writer.Write(ex.GetType().Name);
                _writer.Write(": ");
                _writer.WriteLine(ex.Message);
                _writer.Write("  StackTrace: ");
                _writer.WriteLine(ex.StackTrace);
            }

            _pendingLines++;
            if (_pendingLines >= FlushEveryLines || now - _lastFlush >= FlushInterval)
                FlushWriter(now);
        }
        catch
        {
            // 日志写入失败（磁盘满、权限、锁）不能影响调用方：
            // 这里是 fire-and-forget 任务，异常抛出去只会变成未观察异常。
        }
        finally
        {
            if (acquired) _lock.Release();
        }
    }

    private void FlushWriter(DateTime now)
    {
        _writer?.Flush();
        _pendingLines = 0;
        _lastFlush = now;
    }

    /// <summary>清理超过最大保留天数的日志文件</summary>
    private void CleanupOldLogs()
    {
        try
        {
            var cutoff = DateTime.Now.AddDays(-_maxDays);
            foreach (var f in Directory.GetFiles(_logDir, "*.log"))
            {
                if (File.GetLastWriteTime(f) < cutoff)
                    File.Delete(f);
            }
        }
        catch { /* 清理失败不影响主流程 */ }
    }

    public void Dispose()
    {
        try
        {
            _flushTimer.Dispose();
            _writer?.Flush();
            _writer?.Dispose();
        }
        catch { }
        _writer = null;
        // 不释放 _lock：退出时可能仍有 fire-and-forget 的写任务在等这把信号量，
        // 释放它会把「关日志」变成一次 ObjectDisposedException。
    }
}
