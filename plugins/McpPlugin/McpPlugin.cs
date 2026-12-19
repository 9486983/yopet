using McpPlugin.Protocol;
using McpPlugin.Tools;
using McpPlugin.Transport;
using yopet.Sdk;

namespace McpPlugin;

/// <summary>
/// MCP 网关插件 —— 在宿主内启动本地 MCP（Streamable HTTP JSON-RPC）服务，
/// 通过宿主的 <see cref="IPluginCatalog"/> 统一暴露所有插件与 Action，供 Agent 发现并调用。
/// 传输层 / 协议层 / 工具层分离，新增 MCP 工具只需实现 <see cref="IMcpTool"/> 并注册到工具集合。
/// </summary>
[Plugin("MCP 服务", Version = "1.0.0",
    Description = "向 Agent 提供 MCP 接口：统一列出所有插件并调用其全部 Action",
    SupportedPlatforms = PluginPlatforms.All,
    Permissions = PluginPermissions.Network)]
public sealed class McpPlugin : PluginBase
{
    public const int DefaultPort = 5188;

    private readonly IPluginCatalog _catalog;
    private McpHttpServer? _server;
    private CancellationTokenSource? _cts;
    private Task? _serverTask;

    public McpPlugin(PluginContext context, IPluginCatalog catalog)
        : base(context)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    public override string Name => "MCP 服务";

    public override string Description => "向 Agent 提供 MCP 接口：统一列出所有插件并调用其全部 Action";

    public override async Task InitializeAsync(IPluginHost host)
    {
        await base.InitializeAsync(host);

        if (string.Equals(GetConfig("mcp_enabled"), "false", StringComparison.OrdinalIgnoreCase))
        {
            Logger.Info("MCP 服务已通过配置 mcp_enabled=false 禁用");
            return;
        }

        var port = ResolvePort();
        var tools = PluginCatalogTools.CreateDefault(_catalog);
        var dispatcher = new McpRpcDispatcher(tools, Logger);
        _server = new McpHttpServer(port, dispatcher, Logger);
        _cts = new CancellationTokenSource();

        try
        {
            _server.Start();
            _serverTask = Task.Run(() => _server.RunAsync(_cts.Token));
            Logger.Info($"MCP 服务已启动: http://127.0.0.1:{port}/mcp（工具: {string.Join(" / ", tools.Select(tool => tool.Name))}）");
        }
        catch (Exception ex)
        {
            Logger.Error($"MCP 服务启动失败（端口 {port}）: {ex.Message}");
            _server.Dispose();
            _server = null;
            _cts.Dispose();
            _cts = null;
        }
    }

    public override async Task CleanupAsync()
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
            try { await task.WaitAsync(TimeSpan.FromSeconds(2)); } catch { /* 超时/取消不阻断卸载 */ }
        }

        cts?.Dispose();
        await base.CleanupAsync();
    }

    private int ResolvePort()
    {
        var env = Environment.GetEnvironmentVariable("YOPET_MCP_PORT");
        var raw = !string.IsNullOrWhiteSpace(env) ? env : GetConfig("mcp_port");
        return int.TryParse(raw, out var port) && port is > 0 and <= 65535 ? port : DefaultPort;
    }
}
