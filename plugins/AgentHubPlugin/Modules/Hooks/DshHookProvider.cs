using System.Text;
using System.Text.Json;
using yopet.Sdk;

namespace AgentHooksPlugin;

/// <summary>
/// DeepSeek Harness（dsh）Hook Provider —— 监听 <c>~/.dsh/yopet-hooks/events</c> 下的事件文件。
///
/// DeepSeek Harness 没有 Claude 式的 hooks 配置，它的事件来自 Cordis 插件总线
/// （<c>session/event</c>：turn/start、tool/call、assistant/message、turn/end）。
/// 所以识别到已安装后，会往 profile 目录里自动写一个小的 Cordis 插件（<c>yopet-hooks/index.mjs</c>）
/// 并在 profile 的 <c>cordis.patch.yml</c> 里插入挂载项（带标记，幂等，watchUserPatches 会热加载），
/// 插件把事件写成小 JSON 文件，由本 Provider 实时消费：
/// <list type="bullet">
/// <item>turn/start → session_start（任务开始气泡 + 工作动画）</item>
/// <item>tool/call（shell / 文件类工具）→ bash / file 工具气泡</item>
/// <item>turn/end → stop（任务结束气泡，正文取最后一条 assistant 消息）</item>
/// </list>
/// </summary>
public class DshHookProvider : HookProviderBase
{
    public DshHookProvider(AgentHookDefinition def) : base(def) { }

    private const string KeyEnabled = "_enabled";
    private const string KeyShowCommands = "_show_commands";
    private const string KeyMaxLength = "_max_length";

    private const string PatchStartMarker = "# >>> yopet-hooks (managed by yopet)";
    private const string PatchEndMarker = "# <<< yopet-hooks";

    // 路径与事件名全部来自 agent-hooks.json（source.path / hooks.root / hooks.events）
    private string EventsDir => Def.Source.Path ?? "";
    private string DshHomeDir => Def.Hooks.Root ?? "";
    private string ProfilesDir => Path.Combine(DshHomeDir, "profiles");
    private string PluginFolderName => Def.Hooks.PluginDir;

    private readonly object _processingFilesLock = new();
    private readonly HashSet<string> _processingFiles = new(StringComparer.OrdinalIgnoreCase);

    private FileSystemWatcher? _watcher;
    private string _lastEventId = "";
    private string? _eventsDir;

    private string CleanupJobId => $"{Id}_cleanup";

    public override PluginConfigSection ConfigSection
    {
        get
        {
            var fields = new List<PluginConfigField>
            {
                new()
                {
                    Key = $"{ConfigPrefix}{KeyEnabled}",
                    Label = T("EnabledLabel"),
                    Type = PluginConfigFieldType.Boolean,
                    DefaultValue = "true",
                    Description = string.Format(T("EnabledDesc"), Name),
                },
                new()
                {
                    Key = $"{ConfigPrefix}{KeyShowCommands}",
                    Label = T("ShowCmdLabel"),
                    Type = PluginConfigFieldType.Boolean,
                    DefaultValue = "true",
                    Description = T("ShowCmdDesc"),
                },
                new()
                {
                    Key = $"{ConfigPrefix}{KeyMaxLength}",
                    Label = T("MaxLengthLabel"),
                    Type = PluginConfigFieldType.Number,
                    DefaultValue = "150",
                    MinValue = 30,
                    MaxValue = 500,
                    Description = T("MaxLengthDesc"),
                },
            };

            // 目录定义了 detect.configKey 时才有「安装位置（识别用）」字段
            if (BuildInstallPathField() is { } installPath) fields.Add(installPath);

            return new PluginConfigSection
            {
                Key = $"agent_{Id}",
                Title = $"Agent: {Name}",
                Emoji = Emoji,
                Fields = fields,
            };
        }
    }

    public override void Start(IPluginHost host, IPluginScheduler scheduler)
    {
        base.Start(host, scheduler);
        if (_watcher != null) return;

        try
        {
            Directory.CreateDirectory(EventsDir);
            _eventsDir = EventsDir;
            EnsureHookInstalled();
            ScanExistingEvents();
        }
        catch (Exception ex)
        {
            Logger?.Warn($"[{Id}] 初始化事件目录失败: {ex.Message}");
            return;
        }

        try
        {
            _watcher = new FileSystemWatcher(EventsDir, "*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                IncludeSubdirectories = false,
                EnableRaisingEvents = true,
            };
            _watcher.Created += (_, e) => OnNewEvent(e.FullPath, host);
            _watcher.Changed += (_, e) => OnNewEvent(e.FullPath, host);

            Scheduler?.RegisterInterval(
                CleanupJobId,
                TimeSpan.FromMinutes(5),
                () => { CleanupOldFiles(); return Task.CompletedTask; },
                $"🧹 {Name} 事件文件清理",
                runImmediately: false);
        }
        catch (Exception ex)
        {
            Logger?.Warn($"[{Id}] 启动监听失败: {ex.Message}");
        }
    }

    public override void Stop()
    {
        Scheduler?.Unregister(CleanupJobId);
        base.Stop();
        if (_watcher != null)
        {
            try
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
            }
            catch { }
            _watcher = null;
        }
        _lastEventId = "";
        _eventsDir = null;
        lock (_processingFilesLock)
        {
            _processingFiles.Clear();
        }
    }

    // ──────────────────────────────────────────────
    //  事件消费
    // ──────────────────────────────────────────────

    private void ScanExistingEvents()
    {
        try
        {
            var files = Directory.GetFiles(EventsDir, "*.json").OrderBy(f => f).ToList();
            if (files.Count == 0) return;

            var content = File.ReadAllText(files[^1]);
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("id", out var idEl))
                _lastEventId = idEl.GetString() ?? "";
        }
        catch { }
    }

    private void OnNewEvent(string fullPath, IPluginHost host)
    {
        if (host.GetConfig($"{ConfigPrefix}{KeyEnabled}") == "false") return;

        lock (_processingFilesLock)
        {
            if (!_processingFiles.Add(fullPath)) return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120);

                string? content = null;
                for (var i = 0; i < 3; i++)
                {
                    try { content = File.ReadAllText(fullPath); break; }
                    catch (IOException) { await Task.Delay(80 * (i + 1)); }
                }
                if (content == null) return;

                using var doc = JsonDocument.Parse(content);
                var root = doc.RootElement;

                var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                var type = root.TryGetProperty("type", out var tyEl) ? tyEl.GetString() ?? "" : "";
                var text = root.TryGetProperty("content", out var coEl) ? coEl.GetString() ?? "" : "";

                if (string.IsNullOrEmpty(id) || id == _lastEventId) return;
                _lastEventId = id;

                var maxLen = int.TryParse(host.GetConfig($"{ConfigPrefix}{KeyMaxLength}"), out var m) ? m : 150;
                var showCommands = host.GetConfig($"{ConfigPrefix}{KeyShowCommands}") != "false";

                switch (type)
                {
                    case "session_start":
                        DispatchEvent(host, type, Name, T("StartWork"), 3000);
                        break;

                    case "stop":
                        DispatchEvent(host, "stop", Name,
                            string.IsNullOrWhiteSpace(text)
                                ? T("WorkDone")
                                : text.Length > maxLen ? text[..maxLen] + "…" : text,
                            6000);
                        break;

                    case "bash":
                    case "file":
                        if (!showCommands || string.IsNullOrWhiteSpace(text)) break;
                        DispatchEvent(host, type, Name,
                            text.Length > 90 ? text[..90] + "…" : text,
                            type == "bash" ? 4000 : 3500);
                        break;
                }
            }
            catch (Exception ex)
            {
                Logger?.Debug($"[{Id}] 事件读取失败: {ex.Message}");
            }
            finally
            {
                lock (_processingFilesLock)
                {
                    _processingFiles.Remove(fullPath);
                }
            }
        });
    }

    private void CleanupOldFiles()
    {
        try
        {
            var dir = _eventsDir;
            if (dir == null || !Directory.Exists(dir)) return;

            var cutoff = DateTime.UtcNow.AddMinutes(-30);
            foreach (var file in Directory.GetFiles(dir, "*.json"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file);
                }
                catch { }
            }
        }
        catch { }
    }

    // ──────────────────────────────────────────────
    //  钩子插件自动安装（Cordis 插件 + profile patch）
    // ──────────────────────────────────────────────

    /// <summary>往每个已初始化的 dsh profile 里装 yopet-hooks 插件并挂载（幂等，改动前备份 cordis.patch.yml）。</summary>
    public override string? EnsureHookInstalled()
    {
        if (!Directory.Exists(ProfilesDir))
        {
            Logger?.Info("[DshHook] 未发现 ~/.dsh/profiles，跳过钩子插件安装");
            return null;
        }

        List<string> profiles;
        try
        {
            profiles = Directory.GetDirectories(ProfilesDir)
                .Where(dir => File.Exists(Path.Combine(dir, "package.json")))
                .ToList();
        }
        catch (Exception ex)
        {
            Logger?.Warn($"[DshHook] 枚举 dsh profile 失败: {ex.Message}");
            return null;
        }

        if (profiles.Count == 0)
        {
            Logger?.Info("[DshHook] 没有可用的 dsh profile，跳过钩子插件安装");
            return null;
        }

        var changed = new List<string>();
        foreach (var profileDir in profiles)
        {
            var profileName = Path.GetFileName(profileDir);
            try
            {
                var pluginDir = Path.Combine(profileDir, PluginFolderName);
                Directory.CreateDirectory(pluginDir);

                var pluginFile = Path.Combine(pluginDir, "index.mjs");
                var pluginChanged = WriteIfChanged(pluginFile, BuildPluginScript());

                var patchFile = Path.Combine(profileDir, "cordis.patch.yml");
                var patchChanged = EnsurePatchEntry(patchFile, PluginFolderName);

                if (pluginChanged || patchChanged)
                {
                    changed.Add(profileName);
                    Logger?.Info($"[DshHook] 已接入 DeepSeek Harness 钩子插件（{profileName} profile）");
                }
            }
            catch (Exception ex)
            {
                Logger?.Warn($"[DshHook] 安装钩子插件到 {profileName} 失败: {ex.Message}");
            }
        }

        return changed.Count == 0 ? null : $"已接入 DeepSeek Harness 钩子插件（{string.Join(", ", changed)} profile）";
    }

    private static bool WriteIfChanged(string path, string content)
    {
        if (File.Exists(path))
        {
            try
            {
                if (File.ReadAllText(path, Encoding.UTF8) == content) return false;
            }
            catch { }
        }
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return true;
    }

    /// <summary>把目录里配置的 dsh 事件名/事件目录填进插件模板。</summary>
    private string BuildPluginScript()
    {
        var events = new Dictionary<string, string>
        {
            ["start"] = Def.Hooks.Event("start", "turn/start"),
            ["tool"] = Def.Hooks.Event("tool", "tool/call"),
            ["assistant"] = Def.Hooks.Event("assistant", "assistant/message"),
            ["end"] = Def.Hooks.Event("end", "turn/end"),
        };

        return PluginScript
            .Replace("{{EVENTS_DIR_JSON}}", JsonSerializer.Serialize(EventsDir))
            .Replace("{{EVENTS_JSON}}", JsonSerializer.Serialize(events));
    }

    /// <summary>在 profile 的 cordis.patch.yml 末尾/标记处写入挂载项。返回是否有改动。</summary>
    private static bool EnsurePatchEntry(string patchFile, string pluginFolder)
    {
        var block =
            $"{PatchStartMarker}\n" +
            "- insert:\n" +
            "    - id: yopet-hooks\n" +
            $"      name: './{pluginFolder}/index.mjs'\n" +
            PatchEndMarker;

        var existing = File.Exists(patchFile) ? File.ReadAllText(patchFile) : "";
        string updated;

        var startIdx = existing.IndexOf(PatchStartMarker, StringComparison.Ordinal);
        if (startIdx >= 0)
        {
            var endIdx = existing.IndexOf(PatchEndMarker, startIdx, StringComparison.Ordinal);
            if (endIdx < 0) return false; // 标记不完整（被手动改过），不碰
            updated = existing[..startIdx] + block + existing[(endIdx + PatchEndMarker.Length)..];
        }
        else
        {
            var separator = existing.Length == 0 ? "" : existing.EndsWith('\n') ? "\n" : "\n\n";
            updated = existing + separator + block + "\n";
        }

        if (updated == existing) return false;

        if (File.Exists(patchFile))
        {
            var backup = patchFile + ".yopet.bak";
            try
            {
                if (!File.Exists(backup)) File.Copy(patchFile, backup, overwrite: false);
            }
            catch { }
        }

        File.WriteAllText(patchFile, updated, new UTF8Encoding(false));
        return true;
    }

    // ===================================================================
    //  Cordis 插件脚本（写进 ~/.dsh/profiles/<name>/yopet-hooks/index.mjs）
    // ===================================================================

    private const string PluginScript = """
// yopet-hooks — auto-installed by yopet (AgentHub) for DeepSeek Harness.
// Do not edit: yopet overwrites this file.
// Subscribes to the Cordis session event feed and writes lowercase-key event
// files into $DSH_HOME/yopet-hooks/events (default ~/.dsh/yopet-hooks/events),
// which the yopet AgentHub DshHookProvider watches in real time.
import { mkdirSync, writeFileSync, renameSync } from 'node:fs'
import { join } from 'node:path'
import { randomUUID } from 'node:crypto'

// 事件目录与事件名由 yopet 的 agent-hooks.json 注入，改配置即改这里
const EVENTS_DIR = {{EVENTS_DIR_JSON}}
const EVENTS = {{EVENTS_JSON}}
const MAX_TEXT = 500
let seq = 0

function oneLine(value) {
  return String(value ?? '').replace(/[\r\n\t]+/g, ' ').trim()
}

function emit(type, content) {
  try {
    mkdirSync(EVENTS_DIR, { recursive: true })
    let text = oneLine(content)
    if (text.length > MAX_TEXT) text = text.slice(0, MAX_TEXT) + '...'
    const now = Date.now()
    const id = randomUUID()
    const file = join(EVENTS_DIR, `${now}_${String(seq++).padStart(4, '0')}_${id.slice(0, 8)}.json`)
    const tmp = file + '.tmp'
    writeFileSync(tmp, JSON.stringify({
      id,
      timestamp: new Date(now).toISOString(),
      assistant: 'dsh',
      type,
      content: text,
    }), 'utf8')
    renameSync(tmp, file)
  } catch {}
}

function textOfMessage(message) {
  try {
    const content = message?.content
    if (typeof content === 'string') return content
    if (!Array.isArray(content)) return ''
    return content
      .filter(block => block && block.type === 'text' && typeof block.text === 'string')
      .map(block => block.text)
      .join('\n')
  } catch {
    return ''
  }
}

const SHELL_TOOL = /^(bash|pwsh|powershell|shell|terminal|run_command|execute|cmd)$/i
const FILE_TOOL = /(write|edit|replace|create|delete|move|copy|patch|apply|upload)/i

function parseArgs(data) {
  try {
    if (typeof data?.arguments === 'string' && data.arguments) return JSON.parse(data.arguments)
    return data?.arguments || {}
  } catch {
    return {}
  }
}

function describeTool(data) {
  try {
    const name = String(data?.name ?? '')
    if (SHELL_TOOL.test(name)) {
      const args = parseArgs(data)
      const detail = args.command || args.cmd || args.script || args.description || ''
      if (!detail) return null
      return { type: 'bash', content: `${name} · ${detail}` }
    }
    if (FILE_TOOL.test(name)) {
      const args = parseArgs(data)
      const file = args.file_path || args.path || args.filePath || args.target_file || ''
      if (!file) return null
      return { type: 'file', content: `${name} · ${file}` }
    }
  } catch {}
  return null
}

export const name = 'yopet-hooks'

export function apply(ctx) {
  const lastReply = new Map()

  const onSessionEvent = (session, event) => {
    try {
      if (!event || typeof event.type !== 'string') return
      const sid = session?.id ?? ''
      switch (event.type) {
        case EVENTS.start:
          emit('session_start', '')
          break
        case EVENTS.assistant: {
          const text = textOfMessage(event.data?.message)
          if (text) lastReply.set(sid, text)
          break
        }
        case EVENTS.tool: {
          const described = describeTool(event.data)
          if (described) emit(described.type, described.content)
          break
        }
        case EVENTS.end: {
          const text = lastReply.get(sid) ?? ''
          lastReply.delete(sid)
          emit('stop', text)
          break
        }
      }
    } catch {}
  }

  try { ctx.on('session/event', onSessionEvent) } catch {}
  try {
    ctx.on('session/disposed', session => {
      try { lastReply.delete(session?.id ?? '') } catch {}
    })
  } catch {}
}
""";
}
