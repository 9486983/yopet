using yopet.Sdk;

namespace AgentHooksPlugin;

/// <summary>
/// Claude Code Hook Provider —— 监听 agent-hooks.json 里配置的 JSONL 日志（默认 ~/.claude/pet-hooks.jsonl），
/// 实时捕获 Claude Code 的会话、响应、命令执行等。
/// 识别到 claude 后自动把 yopet hooks 按目录里的 events 映射合并进 Claude 的 settings.json（幂等 + 备份）。
/// </summary>
public class ClaudeCodeHookProvider : JsonlHookProviderBase
{
    public ClaudeCodeHookProvider(AgentHookDefinition def) : base(def) { }

    /// <summary>识别到 claude 后自动把 yopet hooks 合并进 ~/.claude/settings.json（幂等 + 备份）。</summary>
    public override string? EnsureHookInstalled()
    {
        string? message = null;
        ClaudeHookInstaller.EnsureInstalled(Def, m => message ??= m);
        return message;
    }

    protected override void OnStarted(IPluginHost host)
    {
        var message = EnsureHookInstalled();
        if (!string.IsNullOrEmpty(message)) Logger?.Info($"[ClaudeHook] {message}");
    }

    protected override string CommandLabel => T("ShowBashLabel");
    protected override string CommandDescription => T("ShowBashDesc");
    protected override string CommandKey => "_show_bash";
}
