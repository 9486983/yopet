namespace yopet.Sdk;

/// <summary>
/// 宿主自身的外观设置（动画速度、主题、语言）。
/// 只有设置类插件需要；普通插件不应依赖本接口。
/// </summary>
public interface IHostSettings
{
    /// <summary>获取当前宠物动画速度（ms/帧）</summary>
    double GetAnimationSpeedMs();

    /// <summary>设置宠物动画速度（ms/帧），立即生效并持久化</summary>
    void SetAnimationSpeedMs(double ms);

    /// <summary>获取当前是否深色主题</summary>
    bool GetDarkTheme();

    /// <summary>设置深色/浅色主题，立即生效并持久化</summary>
    void SetDarkTheme(bool isDark);

    /// <summary>获取当前界面语言（culture name，如 zh-CN）</summary>
    string GetLanguage();

    /// <summary>切换界面语言（culture name，如 zh-CN / en-US），立即生效并持久化</summary>
    void SetLanguage(string cultureName);

    /// <summary>语言切换成功后触发。</summary>
    event EventHandler<string>? LanguageChanged;
}
