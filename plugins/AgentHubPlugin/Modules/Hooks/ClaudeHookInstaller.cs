using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentHooksPlugin;

/// <summary>
/// Claude Code 钩子自动接入 —— 识别到 claude 命令后自动完成，不需要用户手动改 settings.json：
/// <list type="number">
/// <item>写包装脚本（Windows: <c>~/.claude/yopet-hooks/pet-hook.ps1</c>；其它平台: <c>pet-hook.mjs</c> + node），
/// 把 Claude 的 hook 载荷转换成 <c>~/.claude/pet-hooks.jsonl</c> 的制表符行；</item>
/// <item>把 hooks 合并进 <c>~/.claude/settings.json</c>（保留用户原有配置与其它 hooks，只增删带 yopet 标记的条目；首次修改前备份为 settings.json.yopet.bak）。</item>
/// </list>
/// 时间点对应：UserPromptSubmit → session_start（任务开始）、Stop → stop（任务结束，带回复正文）、
/// PostToolUse → bash / file（工具气泡）、Notification → notification、SessionEnd → session_end。
/// </summary>
internal static class ClaudeHookInstaller
{
    private const string ScriptDirName = "yopet-hooks";
    private const string PsScriptName = "pet-hook.ps1";
    private const string NodeScriptName = "pet-hook.mjs";

    /// <summary>识别我们写入的 hook 条目用的标记（出现在 command 字符串里）。</summary>
    private const string Marker = "yopet-hooks";

    /// <summary>确保 Claude Code 的 yopet hooks 已接入（路径与事件映射取自 agent-hooks.json 的 hooks 定义）。返回是否有改动。</summary>
    public static bool EnsureInstalled(AgentHookDefinition def, Action<string>? log = null)
    {
        try
        {
            var settingsFile = AgentHookCatalog.ExpandPath(def.Hooks.ConfigPath)
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");
            var claudeDir = Path.GetDirectoryName(settingsFile) ?? ".";
            var scriptDir = AgentHookCatalog.ExpandPath(def.Hooks.ScriptDir)
                ?? Path.Combine(claudeDir, ScriptDirName);
            var logFile = AgentHookCatalog.ExpandPath(def.Source.Path)
                ?? Path.Combine(claudeDir, "pet-hooks.jsonl");

            Directory.CreateDirectory(claudeDir);
            Directory.CreateDirectory(scriptDir);

            var scriptPath = EnsureScript(scriptDir, logFile, log);
            if (scriptPath == null) return false;

            return EnsureSettings(settingsFile, scriptPath, def, log);
        }
        catch (Exception ex)
        {
            log?.Invoke($"安装 Claude hooks 失败: {ex.Message}");
            return false;
        }
    }

    private static string? EnsureScript(string scriptDir, string logFile, Action<string>? log)
    {
        // 优先用 node：启动约 60ms，PowerShell 冷启动要 2~4 秒，挂在每个 hook 事件上会明显拖慢
        // Claude Code（SessionEnd 等收尾事件还容易被取消）。没有 node 时 Windows 退回 PowerShell。
        if (AgentHubPlugin.Modules.CliLocator.CommandExists("node"))
        {
            var mjsPath = Path.Combine(scriptDir, NodeScriptName);
            var nodeScript = NodeScript
                .Replace("{{LOG_FILE_JSON}}", JsonSerializer.Serialize(logFile))
                .Replace("\r\n", "\n");
            WriteIfChanged(mjsPath, nodeScript);

            // 清掉切换前留下的另一种脚本，避免混淆
            var stalePs = Path.Combine(scriptDir, PsScriptName);
            if (File.Exists(stalePs))
            {
                try { File.Delete(stalePs); } catch { }
            }
            return mjsPath;
        }

        if (OperatingSystem.IsWindows())
        {
            var path = Path.Combine(scriptDir, PsScriptName);
            var script = PowerShellScript.Replace("{{LOG_FILE}}", logFile.Replace("'", "''"));
            WriteIfChanged(path, script);
            return path;
        }

        log?.Invoke("未找到 node，跳过 Claude hooks 安装");
        return null;
    }

    private static void WriteIfChanged(string path, string content)
    {
        if (File.Exists(path))
        {
            try
            {
                if (File.ReadAllText(path, Encoding.UTF8) == content) return;
            }
            catch { }
        }
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static string BuildCommand(string scriptPath, string eventArg)
    {
        if (scriptPath.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase))
            return $"node \"{scriptPath}\" {eventArg}";

        if (OperatingSystem.IsWindows())
        {
            var powershell = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(powershell)) powershell = "powershell.exe";
            return $"\"{powershell}\" -NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" {eventArg}";
        }

        return "";
    }

    private static bool EnsureSettings(
        string settingsFile, string scriptPath, AgentHookDefinition def, Action<string>? log)
    {
        var backupFile = settingsFile + ".yopet.bak";
        JsonObject root;
        var existed = File.Exists(settingsFile);

        if (existed)
        {
            var text = File.ReadAllText(settingsFile, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(text))
            {
                root = new JsonObject();
            }
            else
            {
                try
                {
                    if (JsonNode.Parse(text) is not JsonObject parsed) return false;
                    root = parsed;
                }
                catch (JsonException)
                {
                    // settings.json 不是合法 JSON：不动它，避免弄坏用户配置
                    log?.Invoke("settings.json 不是合法 JSON，跳过 Claude hooks 安装");
                    return false;
                }
            }
        }
        else
        {
            root = new JsonObject();
        }

        if (root["hooks"] is not null and not JsonObject)
        {
            log?.Invoke("settings.json 的 hooks 字段不是对象，跳过 Claude hooks 安装");
            return false;
        }

        var hooks = root["hooks"] as JsonObject ?? new JsonObject();
        var before = hooks.ToJsonString();

        // 事件映射来自 agent-hooks.json：Claude hook 事件名 → 包装脚本参数（session_start / tool / stop ...）
        foreach (var (hookEvent, arg) in def.Hooks.Events)
        {
            var groups = hooks[hookEvent] as JsonArray;
            if (groups == null)
            {
                groups = new JsonArray();
                hooks[hookEvent] = groups;
            }

            // 先摘掉旧版本写入的（含 yopet 标记的）条目，保留用户自己的 hooks，再补上最新命令
            RemoveOurEntries(groups);

            var command = BuildCommand(scriptPath, arg);
            groups.Add(new JsonObject
            {
                ["hooks"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "command",
                        ["command"] = command,
                    }
                }
            });
        }

        // 内容完全一致就不碰文件（幂等）
        if (existed && hooks.ToJsonString() == before) return false;

        if (existed && !File.Exists(backupFile))
        {
            try { File.Copy(settingsFile, backupFile, overwrite: false); } catch { }
        }

        root["hooks"] = hooks;

        var json = root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });

        // 原子写：先写临时文件再替换
        var tmp = settingsFile + ".yopet-tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, settingsFile, overwrite: true);

        log?.Invoke($"已自动接入 Claude Code hooks（{settingsFile}）");
        return true;
    }

    private static bool RemoveOurEntries(JsonArray groups)
    {
        var removed = false;
        for (var i = groups.Count - 1; i >= 0; i--)
        {
            if (groups[i] is not JsonObject group) continue;
            if (group["hooks"] is not JsonArray inner) continue;

            var ours = false;
            foreach (var item in inner)
            {
                if (item is JsonObject hook
                    && hook["command"]?.GetValue<string>() is { } command
                    && command.Contains(Marker, StringComparison.OrdinalIgnoreCase))
                {
                    ours = true;
                    break;
                }
            }

            if (ours)
            {
                groups.RemoveAt(i);
                removed = true;
            }
        }
        return removed;
    }

    // ===================================================================
    //  Windows：PowerShell 包装脚本
    // ===================================================================

    private const string PowerShellScript = """
# yopet hooks — auto-installed by yopet (AgentHub). Do not edit: yopet overwrites this file.
param([string]$Event = "")
$ErrorActionPreference = "SilentlyContinue"
try { [Console]::InputEncoding = New-Object System.Text.UTF8Encoding($false) } catch {}
$logFile = '{{LOG_FILE}}'
$logDir = Split-Path -Parent $logFile
if ($logDir -and -not (Test-Path $logDir)) { [System.IO.Directory]::CreateDirectory($logDir) | Out-Null }

$raw = ""
try { if ([Console]::IsInputRedirected) { $raw = [Console]::In.ReadToEnd() } } catch {}
$json = $null
if (-not [string]::IsNullOrWhiteSpace($raw)) {
    try { $json = $raw | ConvertFrom-Json -ErrorAction Stop } catch {}
}

$cwd = ""
if ($json -and $json.cwd) { $cwd = [string]$json.cwd }
$proj = ""
if ($cwd) { try { $proj = [System.IO.Path]::GetFileName($cwd.TrimEnd('\', '/')) } catch {} }
$extra = ""

function Get-TranscriptText([string]$path) {
    try {
        $lastLine = [System.IO.File]::ReadAllLines($path, [System.Text.Encoding]::UTF8) | Select-Object -Last 1
        if (-not $lastLine) { return "" }
        $entry = $lastLine | ConvertFrom-Json -ErrorAction Stop
        if (-not $entry -or -not $entry.message) { return "" }
        $c = $entry.message.content
        if ($c -is [string]) { return $c }
        if ($c -is [System.Object[]]) {
            $texts = @($c | Where-Object { $_.type -eq "text" -and $_.text } | ForEach-Object { [string]$_.text })
            if ($texts.Count -gt 0) { return ($texts -join [Environment]::NewLine) }
        }
    } catch {}
    return ""
}

switch ($Event) {
    "session_start" { $Event = "session_start" }
    "stop" {
        if ($json) {
            $txt = ""
            if ($json.last_assistant_message) { $txt = [string]$json.last_assistant_message }
            if ([string]::IsNullOrWhiteSpace($txt) -and $json.transcript_path) {
                $txt = Get-TranscriptText ([string]$json.transcript_path)
            }
            $extra = $txt
        }
    }
    "notification" {
        if ($json -and $json.message) { $extra = [string]$json.message }
    }
    "tool" {
        $tool = ""
        if ($json -and $json.tool_name) { $tool = [string]$json.tool_name }
        $cmd = ""
        $fp = ""
        if ($json -and $json.tool_input) {
            if ($json.tool_input.command) { $cmd = [string]$json.tool_input.command }
            if ($json.tool_input.file_path) { $fp = [string]$json.tool_input.file_path }
        }
        if ($tool -match '^(Bash|PowerShell|Shell|Terminal)$') {
            if ([string]::IsNullOrWhiteSpace($cmd)) { exit 0 }
            $Event = "bash"; $extra = $cmd
        }
        elseif ($fp -and $tool -match '(Write|Edit|MultiEdit|NotebookEdit|Create|Update)') {
            $Event = "file"; $extra = $fp
        }
        else { exit 0 }
    }
    "session_end" { $Event = "session_end" }
    default { exit 0 }
}

if ($extra.Length -gt 500) { $extra = $extra.Substring(0, 500) + "..." }
$extra = ($extra -replace "[\r\n\t]+", " ").Trim()
$timestamp = [DateTime]::Now.ToString("O")
$line = "$timestamp`t$Event`t$proj`t$extra" + "`r`n"
[System.IO.File]::AppendAllText($logFile, $line, (New-Object System.Text.UTF8Encoding($false)))
""";

    // ===================================================================
    //  macOS / Linux：Node 包装脚本
    // ===================================================================

    private const string NodeScript = """
// yopet hooks — auto-installed by yopet (AgentHub). Do not edit: yopet overwrites this file.
import { appendFileSync, mkdirSync, readFileSync } from 'node:fs'
import { dirname, basename } from 'node:path'

// 钩子绝不能因为自身异常让宿主弹错误：任何未捕获异常都静默以 0 退出
process.on('uncaughtException', () => process.exit(0))
process.on('unhandledRejection', () => process.exit(0))

const event0 = process.argv[2] ?? ''
let raw = ''
try { raw = readFileSync(0, 'utf8') } catch {}
let json = null
try { json = raw.trim() ? JSON.parse(raw) : null } catch {}

const file = {{LOG_FILE_JSON}}
const dir = dirname(file)

let project = ''
const cwd = json?.cwd ?? ''
if (cwd) project = basename(String(cwd).replace(/[\\/]+$/, ''))

function transcriptText(path) {
  try {
    const lines = readFileSync(path, 'utf8').split('\n').filter(Boolean)
    const last = lines[lines.length - 1]
    const entry = JSON.parse(last)
    const c = entry?.message?.content
    if (typeof c === 'string') return c
    if (Array.isArray(c)) {
      const texts = c.filter(b => b && (b.type === 'text' || b.type === 'output_text') && b.text).map(b => String(b.text))
      if (texts.length) return texts.join('\n')
    }
  } catch {}
  return ''
}

let event = event0
let extra = ''

if (event === 'stop') {
  extra = json?.last_assistant_message || (json?.transcript_path ? transcriptText(json.transcript_path) : '')
} else if (event === 'notification') {
  extra = json?.message ?? ''
} else if (event === 'tool') {
  const tool = String(json?.tool_name ?? '')
  const input = json?.tool_input ?? {}
  const cmd = input.command ?? ''
  const fp = input.file_path ?? ''
  if (/^(Bash|PowerShell|Shell|Terminal)$/.test(tool)) {
    if (!cmd) process.exit(0)
    event = 'bash'; extra = String(cmd)
  } else if (fp && /(Write|Edit|MultiEdit|NotebookEdit|Create|Update)/.test(tool)) {
    event = 'file'; extra = String(fp)
  } else {
    process.exit(0)
  }
} else if (!['session_start', 'session_end'].includes(event)) {
  process.exit(0)
}

extra = String(extra).replace(/[\r\n\t]+/g, ' ').trim()
if (extra.length > 500) extra = extra.slice(0, 500) + '...'
try {
  mkdirSync(dir, { recursive: true })
  const ts = new Date().toISOString()
  appendFileSync(file, `${ts}\t${event}\t${project}\t${extra}\n`, 'utf8')
} catch {}
""";
}
