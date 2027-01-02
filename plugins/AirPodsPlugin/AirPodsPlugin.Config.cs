using System.Globalization;
using yopet.Sdk;

namespace AirPodsPlugin;

public sealed partial class AirPodsPlugin : PluginBase
{
    // ── 配置读取 ──
    // 这个插件不进设置页（面向普通用户，默认行为就是最合适的）；
    // 这些键只从配置文件读，留作调试 / 自定义用，改了以后重启 yopet 生效。

    private bool IsEnabled =>
        !string.Equals(GetConfig(KeyEnabled)?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

    private int DurationSeconds
    {
        get
        {
            var raw = GetConfig(KeyDuration);
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? Math.Clamp(value, 2, 60)
                : 5;
        }
    }

    private int RssiThreshold
    {
        get
        {
            var raw = GetConfig(KeyRssi);
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? Math.Clamp(value, -100, -30)
                : -75;
        }
    }

    private string ConfiguredName => GetConfig(KeyName)?.Trim() ?? "";

    /// <summary>已连接时，单击宠物弹出 AirPods 页面。</summary>
    private bool IsClickPageEnabled =>
        !string.Equals(GetConfig(KeyClickPage)?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>耳机放回仓并合盖后，自动让电脑断开（声音立刻切回其他音响）。</summary>
    private bool IsAutoDisconnectEnabled =>
        !string.Equals(GetConfig(KeyAutoDisconnect)?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>连上后催音频端点早点就绪（让声音尽快切到耳机）。</summary>
    private bool IsAudioNudgeEnabled =>
        !string.Equals(GetConfig(KeyAudioNudge)?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
}
