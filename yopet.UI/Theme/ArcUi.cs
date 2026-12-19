using Avalonia;
using Avalonia.Media;
using TKCode.Arc;
using TKCode.Arc.Fonts;
using TKCode.Arc.Localization;
using TKCode.Arc.Motion;

namespace yopet.UI;

/// <summary>Arc theme, font and language registration.</summary>
public static class ArcUi
{
    private static readonly ArcAccentPreset AccentPreset = ArcAccentPreset.Blue;

    public sealed record ThemeChoice(
        string Id,
        string LabelKey,
        ArcAppearance Appearance,
        ArcAccentPreset Accent,
        Color PreviewSurface,
        Color PreviewAccent,
        Color OnAccent,
        Color? AccentSeed = null);

    public static IReadOnlyList<ThemeChoice> ThemeChoices { get; } =
    [
        new("dark", "Localization.Theme.Dark", ArcAppearance.Dark, ArcAccentPreset.Neutral,
            Color.Parse("#15161A"), Color.Parse("#F5F5F5"), Color.Parse("#15161A")),
        new("light", "Localization.Theme.Light", ArcAppearance.Light, ArcAccentPreset.Neutral,
            Color.Parse("#FFFFFF"), Color.Parse("#18181B"), Color.Parse("#FFFFFF")),
        new("blue", "Localization.Theme.Blue", ArcAppearance.Light, ArcAccentPreset.Blue,
            Color.Parse("#FFFFFF"), Color.Parse("#3B82F6"), Color.Parse("#FFFFFF")),
        new("pink", "Localization.Theme.Pink", ArcAppearance.Light, ArcAccentPreset.Rose,
            Color.Parse("#FFFFFF"), Color.Parse("#F4B6C2"), Color.Parse("#5A2A3A"),
            Color.Parse("#F4B6C2")),
        new("yellow", "Localization.Theme.Yellow", ArcAppearance.Light, ArcAccentPreset.Amber,
            Color.Parse("#FFFFFF"), Color.Parse("#F59E0B"), Color.Parse("#18181B")),
        new("green", "Localization.Theme.Green", ArcAppearance.Light, ArcAccentPreset.Green,
            Color.Parse("#FFFFFF"), Color.Parse("#22C55E"), Color.Parse("#FFFFFF")),
    ];

    public static AppBuilder UseYopetArc(this AppBuilder builder) =>
        builder
            .WithArcFonts()
            .UseArc(arc => arc
                .UseArcControls()
                .UseArcSpecial()
                .UseLanguages(LanguageTags.EnUS,
                    [LanguageTags.EnUS, LanguageTags.ZhCN, LanguageTags.ZhTW])
                .WithTheme(theme => theme
                    .Appearance(ArcAppearance.System)
                    .Accent(AccentPreset)))
            // Arc 不提供 ToolTip / ScrollBar / Thumb / Separator 的模板，
            // 没有 FluentTheme 时它们会「存在但不可见」，这里补最小可用主题
            .AfterSetup(_ =>
            {
                if (Application.Current is { } app)
                    Theme.ArcFallbackThemes.Install(app);
            });

    public static ThemeChoice CurrentTheme { get; private set; } = ThemeChoices[0];

    /// <summary>当前动效等级（对应 AppConfig.MotionLevel：full / reduced / off）。</summary>
    public static ArcMotionLevel CurrentMotionLevel { get; private set; } = ArcMotionLevel.Full;

    public static ThemeChoice ResolveTheme(string? id) =>
        ThemeChoices.FirstOrDefault(choice =>
            string.Equals(choice.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? ThemeChoices[0];

    /// <summary>把配置里的字符串归一成 Arc 的动效等级。</summary>
    public static ArcMotionLevel ParseMotionLevel(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "off" => ArcMotionLevel.Off,
        "reduced" => ArcMotionLevel.Reduced,
        _ => ArcMotionLevel.Full,
    };

    /// <summary>
    /// 应用动效等级：写进 Arc 主题，全局控件自带动效、MotionKit 的 MotionValue 与 LiveLoop 都会跟着降级。
    /// </summary>
    public static void ApplyMotionLevel(string? level)
    {
        CurrentMotionLevel = ParseMotionLevel(level);
        ArcTheme.Apply(theme => theme.MotionLevel(CurrentMotionLevel));
    }

    public static void ApplyTheme(string? id)
    {
        var choice = ResolveTheme(id);
        CurrentTheme = choice;
        ArcTheme.Apply(theme =>
        {
            var builder = theme.Appearance(choice.Appearance);
            if (choice.AccentSeed is { } seed)
                builder.Accent(seed);
            else
                builder.Accent(choice.Accent);
            builder.MotionLevel(CurrentMotionLevel);
        });
    }

    public static void ApplyAppearance(bool isDark) =>
        ArcTheme.Apply(theme => theme.Appearance(
            isDark ? ArcAppearance.Dark : ArcAppearance.Light));

    public const string DefaultFontFamily = "Inter";

    /// <summary>
    /// 应用程序运行时字体。空值恢复默认（Inter，已由 WithInterFont 注册）。
    /// App.axaml 里的全局样式通过 DynamicResource 绑定 AppFontFamily，改资源即时生效。
    /// </summary>
    public static void ApplyFontFamily(string? familyName)
    {
        if (Application.Current is not { } app) return;

        var value = string.IsNullOrWhiteSpace(familyName) ? DefaultFontFamily : familyName.Trim();
        app.Resources["AppFontFamily"] = new FontFamily(value);
    }

    public static void ApplyLanguage(string? cultureName)
    {
        var language = cultureName?.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase) == true
            || cultureName?.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase) == true
            ? LanguageTags.ZhTW
            : cultureName?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true
                ? LanguageTags.ZhCN
                : LanguageTags.EnUS;

        ArcLanguage.Set(language);
    }
}
