using System.Net;
using System.Net.Sockets;
using System.Text;
using McpPlugin.Protocol;
using yopet.Sdk;

namespace McpPlugin.Transport;

/// <summary>
/// 极简本地 HTTP 传输层（TcpListener，无外部依赖）——
/// 把 POST /mcp 的 JSON-RPC 请求交给 <see cref="McpRpcDispatcher"/>，并暴露 GET /health。
/// 仅监听 127.0.0.1，避免把本机插件能力暴露到局域网。
/// </summary>
internal sealed class McpHttpServer : IDisposable
{
    private const int MaxHeaderBytes = 32 * 1024;
    private const int MaxBodyBytes = 1024 * 1024;

    private readonly TcpListener _listener;
    private readonly McpRpcDispatcher _dispatcher;
    private readonly IPluginLogger _logger;
    private bool _disposed;

    public int Port { get; }

    public McpHttpServer(int port, McpRpcDispatcher dispatcher, IPluginLogger logger)
    {
        Port = port;
        _dispatcher = dispatcher;
        _logger = logger;
        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    public void Start() => _listener.Start();

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested || _disposed)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Warn($"[MCP] 接受连接失败: {ex.Message}");
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                using var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, cancellationToken);
                if (request is null) return;

                var path = request.Path.Split('?', 2)[0].TrimEnd('/');
                if (path.Length == 0) path = "/";

                if (request.Method == "OPTIONS")
                {
                    await WriteResponseAsync(stream, 204, null, null, cancellationToken);
                    return;
                }

                if (request.Method == "GET" && path is "/health" or "/")
                {
                    var health = $$"""
                        {"status":"ok","server":"yopet-mcp","version":"1.0.0","port":{{Port}}}
                        """;
                    await WriteResponseAsync(stream, 200, "application/json; charset=utf-8", health, cancellationToken);
                    return;
                }

                if (request.Method == "POST" && path == "/mcp")
                {
                    if (request.Body.Length == 0)
                    {
                        await WriteResponseAsync(stream, 400, "application/json; charset=utf-8",
                            "{\"error\":\"empty request body\"}", cancellationToken);
                        return;
                    }

                    var response = await _dispatcher.HandleAsync(request.Body, cancellationToken);
                    if (response is null)
                    {
                        await WriteResponseAsync(stream, 202, null, null, cancellationToken);
                        return;
                    }

                    await WriteResponseAsync(stream, 200, "application/json; charset=utf-8", response, cancellationToken);
                    return;
                }

                if (request.Method == "GET" && path == "/mcp")
                {
                    // 服务端不需要推送通知：按 MCP Streamable HTTP 规范返回 405，客户端回退到 POST
                    await WriteResponseAsync(stream, 405, "application/json; charset=utf-8",
                        "{\"error\":\"GET not supported; POST JSON-RPC to /mcp\"}", cancellationToken);
                    return;
                }

                await WriteResponseAsync(stream, 404, "application/json; charset=utf-8",
                    "{\"error\":\"not found\"}", cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // 服务关闭
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.Warn($"[MCP] 请求处理失败: {ex.Message}");
            }
        }
    }

    private static async Task<HttpRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var headerBytes = new List<byte>(1024);
        var buffer = new byte[4096];
        var headerEnd = -1;

        while (headerEnd < 0)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read <= 0) return null;

            for (var i = 0; i < read; i++)
                headerBytes.Add(buffer[i]);

            if (headerBytes.Count > MaxHeaderBytes)
                throw new InvalidDataException("HTTP header too large");

            headerEnd = FindHeaderEnd(headerBytes);
        }

        var headerText = Encoding.ASCII.GetString(headerBytes.GetRange(0, headerEnd).ToArray());
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length < 2) return null;

        var method = requestLine[0].ToUpperInvariant();
        var path = requestLine[1];
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        if (headers.TryGetValue("Expect", out var expect)
            && expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
        {
            var cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
            await stream.WriteAsync(cont, cancellationToken);
        }

        var bodyOffset = headerEnd + 4;
        var extraLength = headerBytes.Count - bodyOffset;
        byte[] body = [];

        if (headers.TryGetValue("Content-Length", out var lengthText)
            && int.TryParse(lengthText, out var contentLength)
            && contentLength > 0)
        {
            if (contentLength > MaxBodyBytes)
                throw new InvalidDataException("HTTP body too large");

            body = new byte[contentLength];
            var copied = Math.Min(extraLength, contentLength);
            if (copied > 0)
                headerBytes.CopyTo(bodyOffset, body, 0, copied);

            var offset = copied;
            while (offset < contentLength)
            {
                var read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), cancellationToken);
                if (read <= 0) break;
                offset += read;
            }
        }
        else if (extraLength > 0)
        {
            body = headerBytes.GetRange(bodyOffset, extraLength).ToArray();
        }

        return new HttpRequest(method, path, body);
    }

    private static int FindHeaderEnd(List<byte> bytes)
    {
        for (var i = 0; i + 3 < bytes.Count; i++)
        {
            if (bytes[i] == 13 && bytes[i + 1] == 10 && bytes[i + 2] == 13 && bytes[i + 3] == 10)
                return i;
        }
        return -1;
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream, int status, string? contentType, string? body, CancellationToken cancellationToken)
    {
        var reason = status switch
        {
            200 => "OK",
            202 => "Accepted",
            204 => "No Content",
            400 => "Bad Request",
            404 => "Not Found",
            405 => "Method Not Allowed",
            _ => "OK",
        };

        var payload = string.IsNullOrEmpty(body) ? [] : Encoding.UTF8.GetBytes(body);
        var builder = new StringBuilder();
        builder.Append($"HTTP/1.1 {status} {reason}\r\n");
        builder.Append("Connection: close\r\n");
        builder.Append("Access-Control-Allow-Origin: *\r\n");
        builder.Append("Access-Control-Allow-Headers: Content-Type, Accept, Mcp-Session-Id\r\n");
        builder.Append("Access-Control-Allow-Methods: POST, GET, OPTIONS\r\n");
        if (contentType is not null)
            builder.Append($"Content-Type: {contentType}\r\n");
        if (status == 405)
            builder.Append("Allow: POST, OPTIONS\r\n");
        builder.Append($"Content-Length: {payload.Length}\r\n\r\n");

        var header = Encoding.ASCII.GetBytes(builder.ToString());
        await stream.WriteAsync(header, cancellationToken);
        if (payload.Length > 0)
            await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _listener.Stop(); } catch { /* 忽略关闭异常 */ }
    }

    private sealed record HttpRequest(string Method, string Path, byte[] Body);
}
