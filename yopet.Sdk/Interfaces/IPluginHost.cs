namespace yopet.Sdk;

/// <summary>
/// 插件宿主 —— 插件通过此接口与主程序交互。
///
/// 这是**聚合门面**：能力按职责拆在下列接口里，插件可以按需只接收其中一个
/// （例如只做气泡的组件只依赖 <see cref="IPetSurface"/>），
/// 也可以在 <c>InitializeAsync(IPluginHost host)</c> 里一次拿全。
///
/// | 能力 | 接口 |
/// | --- | --- |
/// | 日志 / 本地化 / 调度 / 事件池 / 清单 | <see cref="IPluginServices"/> |
/// | 注册菜单动作 | <see cref="IPluginActionRegistry"/> |
/// | 配置读写与声明式表单 | <see cref="IPluginConfigHost"/> |
/// | 气泡 / 表情 / 动画 / 长任务 | <see cref="IPetSurface"/> |
/// | 各类弹窗与自定义页面 | <see cref="IPluginDialogHost"/> |
/// | 多步会话 | <see cref="IPluginSessionHost"/> |
/// | 宿主外观设置（主题/语言/动画速度） | <see cref="IHostSettings"/> |
/// </summary>
public interface IPluginHost :
    IPluginServices,
    IPluginActionRegistry,
    IPluginConfigHost,
    IPetSurface,
    IPluginDialogHost,
    IPluginSessionHost,
    IHostSettings
{
}
