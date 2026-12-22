using Avalonia.Controls;
using yopet.Core.Models;

namespace yopet.Sdk;

/// <summary>
/// 插件宿主接口 —— 插件通过此接口与主程序交互。
///
/// 注意（二进制兼容）：这里的成员**必须**继续声明在 <see cref="IPluginHost"/> 自己身上。
/// 把成员挪到基接口（例如 <see cref="IPluginActionRegistry"/>）会让已编译的插件在运行时报
/// <c>Method not found: IPluginHost.RegisterAction</c> —— 接口方法的 MemberRef 不会沿继承链解析。
/// 所以按职责拆出来的那组接口是**并列的能力视图**（供窄依赖使用），不是 IPluginHost 的父接口：
///
/// | 能力 | 视图接口 |
/// | --- | --- |
/// | 日志 / 本地化 / 调度 / 事件池 / 清单 | <see cref="IPluginServices"/> |
/// | 菜单动作注册 | <see cref="IPluginActionRegistry"/> |
/// | 配置读写与声明式表单 | <see cref="IPluginConfigHost"/> |
/// | 气泡 / 表情 / 动画 / 长任务 | <see cref="IPetSurface"/> |
/// | 弹窗与自定义页面 | <see cref="IPluginDialogHost"/> |
/// | 多步会话 | <see cref="IPluginSessionHost"/> |
/// | 宿主外观设置 | <see cref="IHostSettings"/> |
/// </summary>
public interface IPluginHost
{    // ── 日志（独立对象，所有日志方法放这里） ──
    IPluginLogger Logger { get; }

    // ── 本地化（独立对象，所有文本读取放这里） ──
    ILocalizer Localizer { get; }

    // ── 定时任务（独立对象，全局 Quartz.NET 调度器；插件禁止自建 Timer） ──
    IPluginScheduler Scheduler { get; }

    // ── 会话多步工作流 ──

    /// <summary>当前活跃会话（无则为 null）</summary>
    ISession? CurrentSession { get; }

    /// <summary>
    /// 启动一个多步会话，同时自动锁定与此会话同名的动作为默认拖放操作。
    /// 后续拖入文件将不再弹出径向菜单，直接路由到该动作的回调。
    /// 插件在回调内通过 <see cref="ISession.Context"/> 在多次调用间共享状态。
    /// </summary>
    /// <param name="title">会话标题，需与 <see cref="PluginAction.Name"/> 一致以便自动激活</param>
    /// <returns>会话实例，线程安全</returns>
    ISession StartSession(string title);

    // ── 插件配置定义 ──

    /// <summary>注册插件配置定义（初始化时调用）</summary>
    void RegisterConfig(PluginConfigSection config, string? pluginName = null);

    /// <summary>打开插件配置弹窗（由插件在右键菜单回调中调用）</summary>
    void ShowConfigDialog(string sectionTitle);

    /// <summary>当用户修改并保存插件配置后触发，参数为变更的配置键名</summary>
    event EventHandler<string>? ConfigValueChanged;
    /// <summary>注册一个动作（右键菜单 / 径向菜单均可）</summary>
    void RegisterAction(PluginAction action);

    /// <summary>动态更新已注册动作的显示名称（右键菜单下次打开时生效）</summary>
    void UpdateActionName(string currentName, string newName);

    /// <summary>在宠物气泡中显示文字（标题 + 内容）；prioritize 为 true 时插队立即展示（默认 false，不打断交互气泡）</summary>
    void ShowThought(string title, string text, bool prioritize = false);

    /// <summary>
    /// 在宠物气泡中显示任意自定义控件（卡片 / 列表等），保持气泡原宽度。
    /// 新内容会顶替当前的自定义气泡内容；若当前有等待用户操作的弹窗气泡（如审批），则本次忽略，不打断用户。
    /// <paramref name="duration"/> 不为空时到期自动清空气泡。
    /// </summary>
    /// <param name="content">要显示在气泡里的控件（必须在 UI 线程创建，可配合 <see cref="IDispatcherService.InvokeAsync{T}(Func{T})"/>）</param>
    /// <param name="title">显示在气泡原生标题行的标题；为空则不显示标题行</param>
    /// <param name="duration">自动关闭等待时间；为空则保持到被新内容替换或宿主清理</param>
    /// <summary>
    /// 在宠物气泡中显示任意自定义控件，保持气泡原宽度。
    /// <paramref name="prioritize"/> 为 true 时插队立即打断当前非交互气泡并展示；false 时按队列等待当前气泡结束后再展示（默认 false）。
    /// </summary>
    void ShowBubbleContent(Control content, string? title = null, TimeSpan? duration = null, bool prioritize = false);

    /// <summary>排队显示气泡消息，前一条播完再播下一条，不打断</summary>
    void EnqueueThought(ThoughtMessage message);

    /// <summary>清空未播的消息队列</summary>
    void ClearThoughtQueue();

    /// <summary>显示宠物反应 emoji（短暂弹出在宠物上方）</summary>
    void ShowReaction(string emoji, PetAnimation animation = PetAnimation.Wave);

    /// <summary>开始持续动画（长时间任务时展示状态，如"思考中"）</summary>
    void StartAnimation(PetAnimation animation);

    /// <summary>结束持续动画，恢复待机</summary>
    void StopAnimation();

    /// <summary>在指定动画状态下执行异步委托，执行完毕后自动恢复待机</summary>
    Task RunWithAnimation(PetAnimation animation, Func<CancellationToken, Task> action);

    /// <summary>在多个动画间轮换执行异步委托（适用于长时间任务），支持取消</summary>
    Task RunWithAnimation(IEnumerable<PetAnimation> animations, Func<CancellationToken, Task> action);

    /// <summary>取消当前正在执行的 RunWithAnimation 任务</summary>
    void CancelCurrentTask();

    /// <summary>弹出输入框让用户输入文本（返回 null 表示取消）</summary>
    Task<string?> ShowInputDialog(string title, string placeholder, string? initialValue = null);

    /// <summary>弹出确认对话框（气泡样式），返回 true=确认 false=取消</summary>
    Task<bool> ShowConfirmDialog(string title, string text);

    /// <summary>弹出选项/输入对话框，返回选中的选项或自定义输入；null 表示取消</summary>
    Task<IReadOnlyList<string>?> ShowPromptDialog(PromptDialogConfig config);

    /// <summary>Shows a custom interactive view and awaits its result.</summary>
    Task<T?> ShowDialogAsync<T>(IDialogView<T> dialog);

    /// <summary>弹出列表弹窗（气泡样式），支持自定义数据、操作列、编辑、工具栏</summary>
    Task ShowListDialog(ListDialogConfig config);

    /// <summary>获取/设置插件配置值（保存在主程序配置中）</summary>
    string? GetConfig(string key);
    void SetConfig(string key, string value);

    /// <summary>批量保存配置值，并触发 <see cref="ConfigValueChanged"/> 通知相关插件</summary>
    void SaveConfigValues(IReadOnlyDictionary<string, string?> values);


    // ── 宿主设置（供设置类插件使用） ──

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

    /// <summary>获取程序运行时字体家族；空字符串表示默认字体。</summary>
    string GetFontFamily();

    /// <summary>切换程序运行时字体，立即生效并持久化。传空字符串恢复默认。</summary>
    void SetFontFamily(string fontFamily);

    /// <summary>Raised after the language is switched successfully.</summary>
    event EventHandler<string>? LanguageChanged;

    /// <summary>已加载的插件信息列表（只读展示用）</summary>
    IReadOnlyList<PluginInfo> LoadedPlugins { get; }

    /// <summary>当前已注册的全部插件配置分区（按注册顺序，可用于统一设置页）</summary>
    IReadOnlyList<PluginConfigSection> PluginConfigSections { get; }

    // ── 插件事件池（常用事件统一注册与管理） ──

    /// <summary>
    /// 插件事件池 —— 悬浮提示等常用事件统一在此注册与管理（含冲突检测、优先级）。
    /// 事件名请使用 <see cref="EventNames"/> 中的常量。
    /// </summary>
    PluginEventPool Events { get; }

    // ── 插件间能力注册表 ──

    /// <summary>
    /// 插件间能力注册表 —— 提供方注册接口实现，使用方按接口取用。
    /// 只传能力，不传凭据；取不到时必须自行降级。
    /// </summary>
    IPluginServiceRegistry Services { get; }

    // ── 强类型事件总线（有载荷的领域事件） ──

    /// <summary>
    /// 强类型事件总线 —— 用于带载荷的领域事件（文件已转换、额度已刷新…）。
    /// 简单交互事件仍可用 <see cref="Events"/>；订阅随插件卸载自动解除。
    /// </summary>
    IEventBus Bus { get; }

    // ── 文件拖放管线 ──

    /// <summary>
    /// 注册一个文件拖放处理器。拖入时按 <see cref="IFileDropHandler.Priority"/> 串联执行，
    /// 没有处理器认领时回退到原来的径向菜单。
    /// </summary>
    void RegisterFileHandler(IFileDropHandler handler);

    // ── 插件自定义页面（dll 内嵌编译型 XAML 或代码构建的 Control） ──

    /// <summary>
    /// 在宿主弹窗中显示插件自定义页面。
    /// 页面实例由插件创建（建议工厂方法），宿主仅负责展示；点击弹窗外部可关闭。
    /// 使用方式与约束见 docs/plugin-custom-ui-guideline.md（插件必须显式引用 Avalonia 12.0.3）。
    /// </summary>
    /// <param name="view">插件构建的页面实例（Control）</param>
    /// <param name="title">可选标题（页面自带标题时可传 null）</param>
    Task ShowCustomViewAsync(Control view, string? title = null);
}
