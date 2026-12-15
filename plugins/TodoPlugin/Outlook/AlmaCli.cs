using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TodoPlugin.Outlook;

/// <summary>调用本机 Alma CLI（alma iab ...）的最小封装，供发邮件复用。</summary>
internal static class AlmaCli
{
    public static async Task<(string? Value, string? Error)> EvalAsync(string script, CancellationToken ct)
    {
        var result = await RunAsync(new[] { "iab", "eval", script }, 45, ct);
        if (!result.Success) return (null, result.Error ?? "Alma iab eval 失败");

        var output = result.StdOut.Trim();
        if (output.Length >= 2 && output[0] == '"' && output[^1] == '"')
        {
            try
            {
                output = JsonSerializer.Deserialize<string>(output) ?? output;
            }
            catch (JsonException)
            {
                // 保留原始输出
            }
        }

        return (output, null);
    }

    public static async Task<AlmaCliResult> RunAsync(
        IReadOnlyList<string> args,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var (fileName, prefix) = ResolveAlmaCommand();
        if (fileName.Length == 0)
            return new AlmaCliResult(false, "", "", "未找到 Alma 命令行");

        var startInfo = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var arg in prefix) startInfo.ArgumentList.Add(arg);
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            return new AlmaCliResult(false, "", "", "未找到 Alma 命令行：" + ex.Message);
        }

        if (process is null) return new AlmaCliResult(false, "", "", "无法启动 Alma 命令行");

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 10, 180)));

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);

            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
                return new AlmaCliResult(false, "", "", "Alma 命令超时");
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            return process.ExitCode == 0
                ? new AlmaCliResult(true, stdout, stderr, null)
                : new AlmaCliResult(false, stdout, stderr, Shorten(stderr.Length > 0 ? stderr : stdout));
        }
    }

    private static (string FileName, List<string> Prefix) ResolveAlmaCommand()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var cmd = Path.Combine(directory.Trim(), "alma.cmd");
                if (File.Exists(cmd))
                {
                    var matches = Regex.Matches(File.ReadAllText(cmd), "\"([^\"]+)\"");
                    if (matches.Count >= 2)
                    {
                        var exe = matches[0].Groups[1].Value;
                        var script = matches[1].Groups[1].Value;
                        if (File.Exists(exe) && File.Exists(script))
                            return (exe, new List<string> { script });
                    }
                }

                var direct = Path.Combine(directory.Trim(), "alma.exe");
                if (File.Exists(direct)) return (direct, new List<string>());
            }
            catch (Exception)
            {
                // 跳过坏条目
            }
        }

        var bun = @"D:\Software\AI\Alma\alma-server\resources\bun\bun.exe";
        var cli = @"D:\Software\AI\Alma\alma-server\resources\cli\alma";
        if (File.Exists(bun) && File.Exists(cli)) return (bun, new List<string> { cli });

        return ("", new List<string>());
    }

    private static string Shorten(string text)
    {
        var value = text.Trim();
        return value.Length <= 240 ? value : value[..240] + "…";
    }
}

internal sealed record AlmaCliResult(bool Success, string StdOut, string StdErr, string? Error);
