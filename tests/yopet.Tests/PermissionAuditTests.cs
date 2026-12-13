using yopet.Sdk;
using yopet.Services.PluginHosting;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// 权限静态核验：把「声明」变成能被机器检查的东西。
/// </summary>
public class PermissionAuditTests
{
    private static string ServicesDll =>
        Path.Combine(AppContext.BaseDirectory, "yopet.Services.dll");

    [Fact]
    public void Detect_finds_filesystem_usage_in_services_assembly()
    {
        var detected = PluginPermissionAudit.Detect(ServicesDll);

        Assert.True(detected.HasFlag(PluginPermissions.Filesystem),
            $"yopet.Services 用到了文件系统，审计应当识别出来（实际: {detected}）");
        Assert.False(detected.HasFlag(PluginPermissions.Network),
            $"yopet.Services 不联网，不应误报（实际: {detected}）");
    }

    [Fact]
    public void Detect_is_safe_for_missing_or_broken_files()
    {
        Assert.Equal(PluginPermissions.None,
            PluginPermissionAudit.Detect(Path.Combine(AppContext.BaseDirectory, "nope-" + Guid.NewGuid().ToString("N") + ".dll")));

        var notAnAssembly = Path.Combine(Path.GetTempPath(), $"not-a-dll-{Guid.NewGuid():N}.dll");
        File.WriteAllText(notAnAssembly, "not a PE file");
        try
        {
            Assert.Equal(PluginPermissions.None, PluginPermissionAudit.Detect(notAnAssembly));
        }
        finally
        {
            File.Delete(notAnAssembly);
        }
    }

    [Fact]
    public void Undeclared_is_detected_minus_declared()
    {
        var declared = PluginPermissions.Network | PluginPermissions.Ui;
        var detected = PluginPermissions.Network | PluginPermissions.Filesystem | PluginPermissions.Process;

        Assert.Equal(PluginPermissions.Filesystem | PluginPermissions.Process,
            PluginPermissionAudit.FindUndeclared(declared, detected));
    }

    [Fact]
    public void Over_declared_is_declared_minus_detected()
    {
        var declared = PluginPermissions.Network | PluginPermissions.Clipboard;
        var detected = PluginPermissions.Network;

        Assert.Equal(PluginPermissions.Clipboard,
            PluginPermissionAudit.FindOverDeclared(declared, detected));
    }

    [Fact]
    public void Complete_declaration_reports_nothing()
    {
        var all = PluginPermissions.Filesystem | PluginPermissions.Process | PluginPermissions.Network;

        Assert.Equal(PluginPermissions.None, PluginPermissionAudit.FindUndeclared(all, all));
        Assert.Equal("", PluginPermissionAudit.ToText(PluginPermissions.None));
    }
}

/// <summary>
/// 权限准入策略：Block 才拒绝，Warn/Off 放行。
/// </summary>
public class PermissionPolicyTests
{
    [Theory]
    [InlineData("block", PluginPermissionPolicy.Block)]
    [InlineData("WARN", PluginPermissionPolicy.Warn)]
    [InlineData("Off", PluginPermissionPolicy.Off)]
    [InlineData("nonsense", PluginPermissionPolicy.Warn)]
    [InlineData(null, PluginPermissionPolicy.Warn)]
    public void Parse_falls_back_to_warn(string? text, PluginPermissionPolicy expected) =>
        Assert.Equal(expected, PluginPermissionPolicyExtensions.Parse(text));

    [Fact]
    public void Block_rejects_only_when_capability_is_undeclared()
    {
        var undeclared = PluginPermissions.Process;

        Assert.True(PluginPermissionPolicy.Block.ShouldReject(undeclared));
        Assert.False(PluginPermissionPolicy.Warn.ShouldReject(undeclared));
        Assert.False(PluginPermissionPolicy.Off.ShouldReject(undeclared));

        // 声明齐了谁都不拦
        Assert.False(PluginPermissionPolicy.Block.ShouldReject(PluginPermissions.None));
    }
}
