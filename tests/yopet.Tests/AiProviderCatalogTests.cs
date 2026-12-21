using AiQuotaPlugin.Ai;
using Xunit;
using yopet.Sdk.Ai;

namespace yopet.Tests;

/// <summary>
/// AI 来源目录（数据驱动）回归：内置默认保留旧 id/旧配置键、用户 ai-providers.json 覆盖/追加/停用、
/// 凭据来源（配置键 / env / 字面量 / auth 文件）、detect 条件与实例化分发。
/// </summary>
public class AiProviderCatalogTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(), "yopet-ai-provider-tests-" + Guid.NewGuid().ToString("N"));

    public AiProviderCatalogTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* 测试清理失败不影响结果 */ }
    }

    private static Func<string, string?> Config(params (string Key, string Value)[] entries)
    {
        var map = entries.ToDictionary(entry => entry.Key, entry => (string?)entry.Value, StringComparer.OrdinalIgnoreCase);
        return key => map.TryGetValue(key, out var value) ? value : null;
    }

    private string WriteUserFile(string json)
    {
        var path = Path.Combine(_tempDir, "ai-providers-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Builtins_keep_legacy_ids_and_resolve_legacy_config_keys()
    {
        var missingUserFile = Path.Combine(_tempDir, "missing.json");
        var definitions = AiProviderCatalog.LoadDefinitions(
            Config(("deepseek_api_key", "sk-test"), ("deepseek_models", "m1,m2")),
            missingUserFile);

        var opencode = Assert.Single(definitions, item => item.Id == "opencode-go");
        Assert.Equal(10, opencode.Order);
        Assert.Equal(AiProviderDefinition.KindHttp, opencode.Kind);

        var deepseek = Assert.Single(definitions, item => item.Id == "deepseek");
        Assert.Equal(20, deepseek.Order);
        Assert.Equal("sk-test", AiProviderResolver.ResolveKey(deepseek, Config(("deepseek_api_key", "sk-test"))));
        Assert.Equal(["m1", "m2"], AiProviderResolver.ResolveModels(deepseek, Config(("deepseek_models", "m1,m2"))));
        Assert.Equal("https://api.deepseek.com/chat/completions", AiProviderResolver.ResolveEndpoint(deepseek, Config()));

        var agent = Assert.Single(definitions, item => item.Id == "agent");
        Assert.Equal(30, agent.Order);
        Assert.Equal(AiProviderDefinition.KindAgent, agent.Kind);
        Assert.Equal("ai_agent_command", agent.CommandConfigKey);
    }

    [Fact]
    public void User_file_overrides_extends_and_disables_builtins()
    {
        var userFile = WriteUserFile("""
        {
          "providers": [
            { "id": "deepseek", "order": 5, "defaultModel": "deepseek-reasoner" },
            { "id": "deepseek-old", "kind": "http", "disabled": true, "baseUrl": "https://example.com" },
            {
              "id": "custom-http",
              "name": "Custom HTTP",
              "kind": "http",
              "order": 15,
              "baseUrl": "https://example.com/v1/chat/completions",
              "key": "env:YOPET_TEST_AI_KEY",
              "models": "m1, m2"
            }
          ]
        }
        """);

        var definitions = AiProviderCatalog.LoadDefinitions(Config(), userFile);
        var ids = definitions.Select(item => item.Id).ToArray();

        var deepseek = Assert.Single(definitions, item => item.Id == "deepseek");
        Assert.Equal(5, deepseek.Order);
        Assert.Equal("deepseek-reasoner", deepseek.DefaultModel);
        // 没被覆盖的字段保持内置值
        Assert.Equal("https://api.deepseek.com/chat/completions", deepseek.BaseUrl);
        Assert.Equal("deepseek_api_key", deepseek.KeyConfigKey);

        Assert.DoesNotContain("deepseek-old", ids);

        var custom = Assert.Single(definitions, item => item.Id == "custom-http");
        Assert.Equal(15, custom.Order);
        Assert.Equal("Custom HTTP", custom.Name);
        Assert.Equal("https://example.com/v1/chat/completions", custom.BaseUrl);

        // 排序：order 5（deepseek）在 10（opencode-go）之前，custom-http 落在中间
        Assert.True(ids.ToList().IndexOf("deepseek") < ids.ToList().IndexOf("opencode-go"));
        Assert.True(ids.ToList().IndexOf("opencode-go") < ids.ToList().IndexOf("custom-http"));
    }

    [Fact]
    public void Key_resolves_from_config_env_literal_and_auth_file()
    {
        var authFile = Path.Combine(_tempDir, "auth.json");
        File.WriteAllText(authFile, """{"svc":{"key":"auth-key-456"},"plain":"top-level"}""");

        var envName = "YOPET_TEST_AI_KEY_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(envName, "env-key-123");
        try
        {
            var userFile = WriteUserFile($$"""
            {
              "providers": [
                { "id": "p-config", "kind": "http", "baseUrl": "https://x/v1", "keyConfigKey": "my_key" },
                { "id": "p-env", "kind": "http", "baseUrl": "https://x/v1", "key": "env:{{envName}}" },
                { "id": "p-literal", "kind": "http", "baseUrl": "https://x/v1", "key": "literal-key-789" },
                { "id": "p-auth", "kind": "http", "baseUrl": "https://x/v1", "key": "auth:{{authFile.Replace("\\", "/")}}#svc.key" }
              ]
            }
            """);

            var getConfig = Config(("my_key", "config-key-000"));
            var definitions = AiProviderCatalog.LoadDefinitions(getConfig, userFile);

            AiProviderDefinition ById(string id) => Assert.Single(definitions, item => item.Id == id);

            Assert.Equal("config-key-000", AiProviderResolver.ResolveKey(ById("p-config"), getConfig));
            Assert.Equal("env-key-123", AiProviderResolver.ResolveKey(ById("p-env"), getConfig));
            Assert.Equal("literal-key-789", AiProviderResolver.ResolveKey(ById("p-literal"), getConfig));
            Assert.Equal("auth-key-456", AiProviderResolver.ResolveKey(ById("p-auth"), getConfig));
        }
        finally
        {
            Environment.SetEnvironmentVariable(envName, null);
        }
    }

    [Fact]
    public void Detect_filters_entries_by_command_or_path()
    {
        var existingFile = Path.Combine(_tempDir, "marker.txt");
        File.WriteAllText(existingFile, "ok");

        var userFile = WriteUserFile($$"""
        {
          "providers": [
            { "id": "detect-missing-cmd", "kind": "agent", "command": "x {prompt}", "detect": "command:yopet-no-such-cli-xyz" },
            { "id": "detect-existing-path", "kind": "agent", "command": "x {prompt}", "detect": "path:{{existingFile.Replace("\\", "/")}}" },
            { "id": "detect-missing-path", "kind": "agent", "command": "x {prompt}", "detect": "path:{{Path.Combine(_tempDir, "nope").Replace("\\", "/")}}" },
            { "id": "detect-existing-cmd", "kind": "agent", "command": "x {prompt}", "detect": "command:{{Environment.ProcessPath!.Replace("\\", "/")}}" }
          ]
        }
        """);

        var ids = AiProviderCatalog.LoadDefinitions(Config(), userFile).Select(item => item.Id).ToArray();

        Assert.DoesNotContain("detect-missing-cmd", ids);
        Assert.DoesNotContain("detect-missing-path", ids);
        Assert.Contains("detect-existing-path", ids);
        Assert.Contains("detect-existing-cmd", ids);
    }

    [Fact]
    public void BuildChatProviders_dispatches_http_and_agent_definitions()
    {
        var userFile = WriteUserFile($$"""
        {
          "providers": [
            { "id": "custom-http", "kind": "http", "baseUrl": "https://example.com/v1/chat/completions", "key": "literal", "models": "m1" },
            { "id": "custom-cli", "kind": "agent", "command": "dotnet --info {prompt}", "detect": "command:{{Environment.ProcessPath!.Replace("\\", "/")}}" }
          ]
        }
        """);

        using var http = new HttpClient();
        var providers = AiProviderCatalog.BuildChatProviders(
            Config(("deepseek_api_key", "sk-test")),
            key => key,
            http,
            userFile);

        var customHttp = Assert.Single(providers, item => item.Id == "custom-http");
        Assert.IsType<HttpChatProvider>(customHttp);
        var httpInfo = customHttp.Info;
        Assert.Equal(AiProviderKind.Chat, httpInfo.Kind);
        Assert.True(httpInfo.Configured);
        Assert.Equal(["m1"], httpInfo.Models);

        var customCli = Assert.Single(providers, item => item.Id == "custom-cli");
        Assert.IsType<CliChatProvider>(customCli);
        var cliInfo = customCli.Info;
        Assert.Equal(AiProviderKind.Agent, cliInfo.Kind);
        Assert.True(cliInfo.Configured);

        var deepseek = Assert.Single(providers, item => item.Id == "deepseek");
        Assert.True(deepseek.Info.Configured);
        Assert.Equal("deepseek-chat", deepseek.Info.DefaultModel);
    }

    [Fact]
    public void EnsureUserFile_writes_a_parseable_template_once()
    {
        var path = Path.Combine(_tempDir, "template.json");
        var messages = new List<string>();

        AiProviderCatalog.EnsureUserFile(messages.Add, path);
        Assert.True(File.Exists(path));
        Assert.NotEmpty(messages);

        // 模板带 // 注释也必须能被读取；示例默认 disabled，不应多出任何来源
        var definitions = AiProviderCatalog.LoadDefinitions(Config(), path);
        var ids = definitions.Select(item => item.Id).ToArray();
        Assert.Contains("opencode-go", ids);
        Assert.DoesNotContain("openai-compatible-example", ids);
        Assert.DoesNotContain("local-cli-example", ids);

        // 第二次调用不覆盖用户文件
        File.WriteAllText(path, """{"providers":[]}""");
        AiProviderCatalog.EnsureUserFile(messages.Add, path);
        Assert.Equal("""{"providers":[]}""", File.ReadAllText(path));
    }

    [Fact]
    public void Cli_command_tokenizes_quotes_and_normalizes_executable_names()
    {
        Assert.Equal(["tool", "a b", "c"], CliCommand.Tokenize("tool \"a b\" c"));
        Assert.Equal("opencode", CliCommand.ExecutableName("C:\\tools\\opencode.exe run {prompt}"));
        Assert.Equal("claude", CliCommand.ExecutableName("claude -p {prompt}"));
        var prompt = CliCommand.BuildPrompt([new AiChatMessage("user", "hi")]);
        Assert.Contains("[user]", prompt);
        Assert.Contains("hi", prompt);
    }
}
