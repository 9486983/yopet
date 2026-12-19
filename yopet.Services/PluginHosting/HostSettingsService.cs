using System.Globalization;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Sdk;

namespace yopet.Services.PluginHosting;

/// <summary>
/// 宿主设置门面 —— 读写 <see cref="AppConfig"/> 并通知运行时应用外观变化。
/// 字体/主题等 UI 平台相关动作通过回调交给调用方注入，宿主服务层不直接依赖 Avalonia 应用实例。
/// </summary>
internal sealed class HostSettingsService(
    IConfigService config,
    ILocalizer localizer,
    Action<string> languageChanged,
    Action<string> fontFamilyChanged)
{
    public double AnimationSpeedMs => config.Config.AnimFrameDurationMs;

    public void SetAnimationSpeedMs(double ms)
    {
        config.Config.AnimFrameDurationMs = Math.Clamp(ms, 30, 300);
        config.Save();
        PetEvents.NotifyConfigSaved();
    }

    public bool DarkTheme => config.Config.IsDarkTheme;

    public void SetDarkTheme(bool isDark)
    {
        config.Config.IsDarkTheme = isDark;
        config.Save();
        PetEvents.NotifyThemeChanged(isDark);
    }

    public string Language => config.Config.Language;

    public void SetLanguage(string? cultureName)
    {
        if (string.IsNullOrWhiteSpace(cultureName)) return;
        config.Config.Language = cultureName;
        config.Save();
        try
        {
            localizer.SetCulture(cultureName);
            languageChanged(cultureName);
        }
        catch (CultureNotFoundException)
        {
            // 无效文化名：保留配置，但不切换
        }
    }

    public string FontFamily => config.Config.FontFamily;

    public void SetFontFamily(string? fontFamily)
    {
        var value = (fontFamily ?? "").Trim();
        config.Config.FontFamily = value;
        config.Save();
        fontFamilyChanged(value);
    }
}
