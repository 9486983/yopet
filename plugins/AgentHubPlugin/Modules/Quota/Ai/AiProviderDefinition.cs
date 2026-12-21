namespace AiQuotaPlugin.Ai;

/// <summary>
/// AI 来源定义（纯数据）—— 「有哪些来源、怎么调」全部由数据描述：
/// 内置默认（<see cref="AiProviderCatalog"/> 的 BuiltInJson）→ 用户文件 <c>ai-providers.json</c> 覆盖/追加 → 启用条件探测。
/// 新增来源只需要改 JSON，不再新增 C# 类。
/// </summary>
internal sealed class AiProviderDefinition
{
    public const string KindHttp = "http";
    public const string KindAgent = "agent";

    public string Id { get; set; } = "";

    /// <summary>显示名（可选）；为空时按 <see cref="NameKey"/> 取词条，再回退到 Id。</summary>
    public string? Name { get; set; }

    /// <summary>词条键（Localization.AiQuotaPlugin 下），如 DeepSeek_Short。</summary>
    public string? NameKey { get; set; }

    public string? Emoji { get; set; }

    /// <summary>http = OpenAI 兼容 chat/completions；agent = 本机 CLI 子进程。</summary>
    public string Kind { get; set; } = KindHttp;

    /// <summary>展示顺序，越小越靠前（第一个已配置的来源是默认来源）。</summary>
    public int Order { get; set; } = 100;

    /// <summary>设为 true 停用该条目（可用来停用内置来源，或临时停用自己加的条目）。</summary>
    public bool Disabled { get; set; }

    /// <summary>启用条件："command:可执行文件名"（PATH/绝对路径能找到）或 "path:~/..."（文件/目录存在）；留空 = 总是启用。</summary>
    public string? Detect { get; set; }

    // ── http ──

    /// <summary>chat/completions 完整地址。</summary>
    public string? BaseUrl { get; set; }

    /// <summary>可覆盖 BaseUrl 的配置键（如 deepseek_chat_url）。</summary>
    public string? BaseUrlConfigKey { get; set; }

    /// <summary>默认模型列表（逗号分隔）。</summary>
    public string? Models { get; set; }

    /// <summary>可覆盖 Models 的配置键（如 deepseek_models）。</summary>
    public string? ModelsConfigKey { get; set; }

    /// <summary>默认模型；留空取模型列表第一个。</summary>
    public string? DefaultModel { get; set; }

    /// <summary>凭据来源简写：config:键名 | env:环境变量名 | auth:文件#a.b（文件支持 ~）| 其它按字面量 Key。</summary>
    public string? Key { get; set; }

    /// <summary>从配置键读取 Key（优先于 <see cref="Key"/>）。</summary>
    public string? KeyConfigKey { get; set; }

    /// <summary>auth 文件路径（支持 ~）；与 <see cref="KeyAuthJsonPath"/> 搭配从文件里读 Key。留空时用 opencode 默认 auth 路径。</summary>
    public string? KeyAuthFile { get; set; }

    /// <summary>可覆盖 auth 文件路径的配置键（如 opencode_go_auth_file）。</summary>
    public string? AuthFileConfigKey { get; set; }

    /// <summary>auth 文件里的 JSON 路径（点分，如 opencode-go.key）。</summary>
    public string? KeyAuthJsonPath { get; set; }

    /// <summary>该配置键为 "false" 时不读 auth 文件（自动读取开关，如 opencode_go_auto_read）。</summary>
    public string? AutoReadConfigKey { get; set; }

    /// <summary>请求的 User-Agent；留空用 yopet-ai/1.0。</summary>
    public string? UserAgent { get; set; }

    /// <summary>会话跟踪请求头（如 x-opencode-session）；设置后每个来源实例生成一个会话 ID。</summary>
    public string? SessionHeader { get; set; }

    // ── agent ──

    /// <summary>命令行模板，支持 {prompt} 占位（没有占位则把 prompt 追加到末尾）。</summary>
    public string? Command { get; set; }

    /// <summary>可整体覆盖 Command 的配置键（如 ai_agent_command）。</summary>
    public string? CommandConfigKey { get; set; }
}
