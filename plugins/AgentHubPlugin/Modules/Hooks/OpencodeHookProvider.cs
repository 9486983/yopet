using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using AgentHooksPlugin.Views;
using yopet.Sdk;

namespace AgentHooksPlugin;

public class OpencodeHookProvider : JsonlHookProviderBase
{
    public OpencodeHookProvider(AgentHookDefinition def) : base(def) { }

    /// <summary>opencode 配置根目录（来自 agent-hooks.json 的 hooks.root，默认 ~/.config/opencode 或 XDG_CONFIG_HOME）</summary>
    private string ConfigRoot => Def.Hooks.Root ?? "";

    private string PluginDir => Path.Combine(ConfigRoot, "plugin");
    private string PluginFile => Path.Combine(PluginDir, "yopet-hooks.js");
    private string ReplyFile => Path.Combine(ConfigRoot, "yopet-hooks-replies.jsonl");

    private readonly ConcurrentDictionary<string, string> _pending = new(StringComparer.Ordinal);
    private readonly object _replyLock = new();
    private readonly SemaphoreSlim _promptGate = new(1, 1);


    protected override void OnStarted(IPluginHost host)
    {
        try
        {
            Directory.CreateDirectory(PluginDir);

            // 让脚本里的 configRoot 与目录配置一致（默认就是 XDG/~/.config 下的 opencode）
            // 统一成 \n 再替换：模板里的原始换行可能是 CRLF，直接用 \n 匹配会落空
            var script = OpencodeHookScript.PluginScriptContent.Replace("\r\n", "\n");
            var nativeRootBlock =
                "const configRoot = process.env.XDG_CONFIG_HOME\n" +
                "  ? join(process.env.XDG_CONFIG_HOME, \"opencode\")\n" +
                "  : join(homedir(), \".config\", \"opencode\")";
            if (script.Contains(nativeRootBlock) && !string.IsNullOrEmpty(ConfigRoot))
                script = script.Replace(nativeRootBlock, $"const configRoot = {System.Text.Json.JsonSerializer.Serialize(ConfigRoot)}");

            if (File.Exists(PluginFile))
            {
                var existing = File.ReadAllText(PluginFile, Encoding.UTF8);
                if (existing == script)
                    return;
            }

            File.WriteAllText(PluginFile, script, new UTF8Encoding(false));
            Logger?.Info("[OpencodeHook] 已安装 opencode 插件: yopet-hooks.js");
        }
        catch (Exception ex)
        {
            Logger?.Warn($"[OpencodeHook] 安装 opencode 插件失败: {ex.Message}");
        }
    }

    public override void Stop()
    {
        foreach (var pair in _pending)
            WriteReply(pair.Key, pair.Value, "reject");

        _pending.Clear();
        base.Stop();
    }

    protected override bool HandleInteractiveEvent(
        IPluginHost host,
        string eventId,
        string project,
        string extra)
    {
        if (eventId is not ("permission_asked" or "question_asked"))
            return false;

        if (!_isRunning)
            return true;

        switch (eventId)
        {
            case "permission_asked":
                _ = HandlePermissionAsync(host, project, extra);
                break;
            case "question_asked":
                _ = HandleQuestionAsync(host, project, extra);
                break;
        }

        return true;
    }

    private async Task HandlePermissionAsync(IPluginHost host, string project, string extra)
    {
        string? requestId = null;

        try
        {
            using var document = JsonDocument.Parse(extra);
            var root = document.RootElement;
            requestId = OpencodePayload.GetString(root, "id");
            if (string.IsNullOrWhiteSpace(requestId))
                return;

            _pending[requestId] = "permission";

            var allowOnce = T("OpencodeAllowOnce");
            var allowAlways = T("OpencodeAllowAlways");
            var reject = T("OpencodeReject");

            var approval = new AgentApprovalConfig
            {
                Title = T("OpencodePermissionTitle"),
                Description = OpencodePayload.BuildPermissionDetail(root),
                AgentName = string.IsNullOrWhiteSpace(project)
                    ? "Opencode"
                    : $"Opencode · {project}",
                Activity = T("OpencodePermissionTitle"),
                ApproveLabel = allowOnce,
                AlwaysLabel = allowAlways,
                DenyLabel = reject,
                OnceValue = allowOnce,
                AlwaysValue = allowAlways,
                RejectValue = reject,
            };

            Logger?.Info($"[OpencodeHook] permission prompt {project} {requestId}");
            var selected = await ShowOnUiThreadAsync(host, () => new AgentApprovalView(approval));
            if (!_isRunning)
                return;

            var reply = selected == allowAlways
                ? "always"
                : selected == allowOnce
                    ? "once"
                    : "reject";

            WriteReply(requestId, "permission", reply == "reject" ? "reject" : "reply", reply);
        }
        catch (Exception ex)
        {
            Logger?.Warn($"[OpencodeHook] permission prompt failed: {ex.Message}");
            if (requestId != null)
                WriteReply(requestId, "permission", "reject");
        }
        finally
        {
            if (requestId != null)
                _pending.TryRemove(requestId, out _);
        }
    }

    private async Task HandleQuestionAsync(IPluginHost host, string project, string extra)
    {
        string? requestId = null;

        try
        {
            using var document = JsonDocument.Parse(extra);
            var root = document.RootElement;
            requestId = OpencodePayload.GetString(root, "id");
            if (string.IsNullOrWhiteSpace(requestId))
                return;

            var questions = OpencodePayload.ParseQuestions(root);
            if (questions.Count == 0)
            {
                WriteReply(requestId, "question", "reject");
                return;
            }

            _pending[requestId] = "question";
            var answers = new List<List<string>>();

            Logger?.Info($"[OpencodeHook] question prompt {project} {requestId} ({questions.Count})");

            foreach (var question in questions)
            {
                var prompt = new PromptDialogConfig
                {
                    Title = string.IsNullOrWhiteSpace(question.Header)
                        ? T("OpencodeQuestionTitle")
                        : question.Header,
                    Description = question.Text,
                    Options = question.Options
                        .Select(option => new PromptOption
                        {
                            Label = option.Label,
                            Description = option.Description,
                        })
                        .ToList(),
                    AllowMultiple = question.Multiple,
                    AllowCustom = question.Custom,
                    CustomLabel = T("OpencodeCustomLabel"),
                    CustomPlaceholder = T("OpencodeCustomPlaceholder"),
                    ConfirmLabel = T("OpencodeConfirm"),
                    CancelLabel = T("OpencodeReject"),
                    ValidationMessage = T("OpencodeRequired"),
                };

                var selected = await ShowOnUiThreadAsync(host, prompt);
                if (!_isRunning)
                    return;

                if (selected is not { Count: > 0 })
                {
                    WriteReply(requestId, "question", "reject");
                    return;
                }

                answers.Add(selected.ToList());
            }

            WriteReply(requestId, "question", "reply", answers: answers);
        }
        catch (Exception ex)
        {
            Logger?.Warn($"[OpencodeHook] question prompt failed: {ex.Message}");
            if (requestId != null)
                WriteReply(requestId, "question", "reject");
        }
        finally
        {
            if (requestId != null)
                _pending.TryRemove(requestId, out _);
        }
    }

    private async Task<IReadOnlyList<string>?> ShowOnUiThreadAsync(
        IPluginHost host,
        PromptDialogConfig prompt)
    {
        await _promptGate.WaitAsync();
        try
        {
            if (!_isRunning)
                return null;

            IReadOnlyList<string>? result = null;
            await Dispatcher.InvokeAsync(async () =>
            {
                result = await host.ShowPromptDialog(prompt);
            });
            return result;
        }
        finally
        {
            _promptGate.Release();
        }
    }

    private async Task<T?> ShowOnUiThreadAsync<T>(
        IPluginHost host,
        Func<IDialogView<T>> createDialog)
    {
        await _promptGate.WaitAsync();
        try
        {
            if (!_isRunning)
                return default;

            T? result = default;
            await Dispatcher.InvokeAsync(async () =>
            {
                var dialog = createDialog();
                result = await host.ShowDialogAsync(dialog);
            });
            return result;
        }
        finally
        {
            _promptGate.Release();
        }
    }

    private void WriteReply(
        string requestId,
        string kind,
        string action,
        string? reply = null,
        IReadOnlyList<IReadOnlyList<string>>? answers = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["id"] = requestId,
            ["kind"] = kind,
            ["action"] = action,
        };

        if (!string.IsNullOrEmpty(reply))
            payload["reply"] = reply;
        if (answers != null)
            payload["answers"] = answers;

        var line = JsonSerializer.Serialize(payload);

        lock (_replyLock)
        {
            try
            {
                Directory.CreateDirectory(ConfigRoot);
                File.AppendAllText(ReplyFile, line + "\n", new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Logger?.Warn($"[OpencodeHook] write reply failed: {ex.Message}");
            }
        }
    }

}
