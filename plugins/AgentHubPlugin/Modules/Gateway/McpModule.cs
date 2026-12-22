using McpPlugin.Protocol;
using McpPlugin.Tools;
using McpPlugin.Transport;
using yopet.Sdk;

namespace AgentHubPlugin.Modules;

/// <summary>MCP 服务当前状态快照 —— 供「Agent 中心」页面展示。</summary>
public sealed record AgentHubMcpStatus(bool Enabled, bool Running, int Port, string? Error);

/// <summary>
/// MCP 服务模块（原 McpPlugin）—— 在宿主内启动本地 MCP（Streamable HTTP JSON-RPC）服务，
/// 通过宿主的 <see cref="IPluginCatalog"/> 统一暴露所有插件与 Action，供 Agent 发现并调用。
/// 传输层 / 协议层 / 工具层分离，新增 MCP 工具只需实现 <see cref="IMcpTool"/> 并加入工具集合。
/// </summary>
internal sealed class McpModule : IAsyncDisposable
{
    public const int DefaultPort = 5188;

    /// <summary>模块总开关（新键）：缺省开启。</summary>
    public const string EnabledKey = "hub_mcp_enabled";

    /// <summary>旧开关（兼容）：<c>mcp_enabled=false</c> 仍可关闭服务。</summary>
    public const string LegacyEnabledKey = "mcp_enabled";

    /// <summary>监听端口（配置键）；环境变量 <c>YOPET_MCP_PORT</c> 优先。</summary>
    public const string PortKey = "mcp_port";

    private readonly PluginContext _context;
    private readonly IPluginCatalog _catalog;

    private IPluginHost? _host;
    private IPluginLogger _log = NullPluginLogger.Instance;
    private IReadOnlyList<IMcpTool>? _extraTools;

    private McpHttpServer? _server;
    private CancellationTokenSource? _cts;
    private Task? _serverTask;

    public McpModule(PluginContext context, IPluginCatalog catalog)
    {
        _context = context;
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    /// <summary>是否启用：<c>hub_mcp_enabled</c> 与旧键 <c>mcp_enabled</c> 都没有被设为 false。</summary>
    public bool IsEnabled =>
        !IsFalse(_context.Config.Get(EnabledKey)) && !IsFalse(_context.Config.Get(LegacyEnabledKey));

    /// <summary>服务是否正在监听。</summary>
    public bool IsRunning => _server != null;

    /// <summary>当前（或最后一次尝试绑定的）端口。</summary>
    public int Port { get; private set; } = DefaultPort;

    /// <summary>最近一次启动失败的原因；成功后清空。</summary>
    public string? LastError { get; private set; }

    /// <summary>MCP 端点地址。</summary>
    public string Endpoint => $"http://127.0.0.1:{Port}/mcp";

    public AgentHubMcpStatus GetStatus() => new(IsEnabled, IsRunning, Port, LastError);

    // ──────────────────────────────────────────────
    //  生命周期
    // ──────────────────────────────────────────────

    public void Initialize(IPluginHost host, IReadOnlyList<IMcpTool> extraTools)
    {
        _host = host;
        _log = _context.Logger.For("Mcp");
        _extraTools = extraTools;

        host.ConfigValueChanged += OnConfigChanged;

        if (IsEnabled) Start();
        else _log.Info("MCP 服务已关闭（hub_mcp_enabled=false 或 mcp_enabled=false）");
    }

    private void OnConfigChanged(object? sender, string key)
    {
        // 不阻塞 UI 线程：配置保存后异步停止 / 重启（等待旧连接收尾最多 2 秒）
        if (key is EnabledKey or LegacyEnabledKey or PortKey)
            _ = ApplyConfigAsync();
    }

    /// <summary>按当前配置重应用：开启则（重新）启动，关闭则停止。供页面开关与配置保存共用。</summary>
    public async Task ApplyConfigAsync()
    {
        await StopAsync();
        if (IsEnabled) Start();
    }

    private void Start()
    {
        var port = ResolvePort();
        Port = port;
        LastError = null;

        var tools = new List<IMcpTool>(PluginCatalogTools.CreateDefault(_catalog));
        if (_extraTools != null) tools.AddRange(_extraTools);

        var dispatcher = new McpRpcDispatcher(tools, _log);
        var server = new McpHttpServer(port, dispatcher, _log);
        var cts = new CancellationTokenSource();

        try
        {
            server.Start();
            _server = server;
            _cts = cts;
            _serverTask = Task.Run(() => server.RunAsync(cts.Token));
            _log.Info($"MCP 服务已启动: {Endpoint}（工具: {string.Join(" / ", tools.Select(tool => tool.Name))}）");
            _ = RegisterWithAlmaAsync(port);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _log.Error($"MCP 服务启动失败（端口 {port}）: {ex.Message}");
            server.Dispose();
            cts.Dispose();
        }
    }

    private async Task RegisterWithAlmaAsync(int port)
    {
        try
        {
            await AlmaMcpRegistration.SyncAsync(port, _log).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warn($"登记 Alma MCP 服务器失败: {ex.Message}");
        }
    }

    private async Task StopAsync()
    {
        var cts = _cts;
        _cts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { /* 忽略清理异常 */ }
        }

        var server = _server;
        _server = null;
        server?.Dispose();

        if (_serverTask is { } task)
        {
            _serverTask = null;
            try { await task.WaitAsync(TimeSpan.FromSeconds(2)); } catch { /* 超时/取消不阻断重载 */ }
        }

        cts?.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        _host?.ConfigValueChanged -= OnConfigChanged;
        await StopAsync();
        _host = null;
    }

    private int ResolvePort()
    {
        var env = Environment.GetEnvironmentVariable("YOPET_MCP_PORT");
        var raw = !string.IsNullOrWhiteSpace(env) ? env : _context.Config.Get(PortKey);
        return int.TryParse(raw, out var port) && port is > 0 and <= 65535 ? port : DefaultPort;
    }

    private static bool IsFalse(string? value) =>
        string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
}
