using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Lang.Avalonia;
using Lang.Avalonia.Json;
using Microsoft.Extensions.DependencyInjection;
using System.Globalization;
using System.Runtime.CompilerServices;
using yopet.Core.Interfaces;
using yopet.Sdk;
using yopet.Services;
using yopet.ViewModels;
using yopet.UI;

namespace yopet;

public partial class App : Application
{
    public static PetViewModel? PetViewModel { get; private set; }

    private ServiceProvider? _serviceProvider;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        ScrollViewer.LoadedEvent.AddClassHandler<ScrollViewer>((scroll, _) => AttachScrollBehavior(scroll));

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // ── 构建 DI 容器 ──
            var services = new ServiceCollection();

            // 基础设施（Singleton）
            services.AddSingleton<IConfigService, ConfigService>();
            services.AddSingleton<IDispatcherService, AvaloniaDispatcherService>();
            services.AddSingleton<IPetdexService, PetdexService>();
            // 日志写到用户数据目录：安装目录（Program Files）通常不可写，
            // 之前写 plugins/logs 会导致装到 Program Files 后日志静默失效。
            services.AddSingleton<IPluginLogger>(_ => new PluginLogger(
                new LoggerService(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "yopet", "logs")),
                "Host"));
            services.AddSingleton<ILocalizer>(_ => new Localizer());
            services.AddSingleton<ISchedulerService, SchedulerService>();
            services.AddSingleton<IPluginScheduler, PluginScheduler>();
            services.AddSingleton<PluginEventBus>();
            services.AddSingleton<IEventBus>(sp => sp.GetRequiredService<PluginEventBus>());
            services.AddSingleton<PluginHostImpl>();
            services.AddSingleton<IPluginHost>(sp => sp.GetRequiredService<PluginHostImpl>());
            services.AddSingleton<PluginLoader>();

            // ViewModels（Singleton）
            _serviceProvider = services.BuildServiceProvider();

            // ── 从容器解析服务 ──
            var configService = _serviceProvider.GetRequiredService<IConfigService>();
            var dispatcher = _serviceProvider.GetRequiredService<IDispatcherService>();
            var petdexService = _serviceProvider.GetRequiredService<IPetdexService>();
            var localizer = _serviceProvider.GetRequiredService<ILocalizer>();
            Localization.Current = localizer;
            var pluginHost = _serviceProvider.GetRequiredService<PluginHostImpl>();
            var pluginLoader = _serviceProvider.GetRequiredService<PluginLoader>();
            var scheduler = _serviceProvider.GetRequiredService<ISchedulerService>();
            var config = configService.Config;

            // ── 注册多语言资源（JSON 文件位于输出目录 I18n/） ──
            try
            {
                var culture = string.IsNullOrWhiteSpace(config.Language)
                    ? new CultureInfo("zh-CN")
                    : new CultureInfo(config.Language);
                I18nManager.Instance.Register(new JsonLangPlugin(), culture, out var i18nError);
                if (!string.IsNullOrWhiteSpace(i18nError))
                    System.Diagnostics.Debug.WriteLine($"[I18n] 注册失败: {i18nError}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[I18n] 注册异常: {ex.Message}");
            }

            // ── 加载主题资源 ──
            var savedTheme = config.PluginValues.TryGetValue("st_theme", out var themeId)
                ? themeId
                : null;
            ArcUi.ApplyTheme(savedTheme ?? (config.IsDarkTheme ? "dark" : "light"));
            ArcUi.ApplyMotionLevel(config.MotionLevel);
            ArcUi.ApplyLanguage(config.Language);
            // 兼容旧配置：字体只写在 st_font_family 里时也能恢复
            var savedFont = !string.IsNullOrWhiteSpace(config.FontFamily)
                ? config.FontFamily
                : config.PluginValues.TryGetValue("st_font_family", out var pluginFont) ? pluginFont : "";
            ArcUi.ApplyFontFamily(savedFont);

            // ── 监听主题切换 ──
            Core.Models.PetEvents.ThemeChanged += isDark =>
                dispatcher.Post(() => ArcUi.ApplyAppearance(isDark));

            pluginHost.LanguageChanged += (_, cultureName) =>
                dispatcher.Post(() => ArcUi.ApplyLanguage(cultureName));

            // ── 插件回调异常统一上报到插件日志（否则一个坏插件就能把进程带走） ──
            PluginCallbacks.OnError = (name, ex) =>
                pluginHost.Logger.Error($"插件回调失败: {name}", ex);

            // ── 加载并初始化插件 ──
            // 权限准入：Block 策略下，声明之外还引用进程/文件/网络的插件不会被加载
            pluginLoader.PermissionPolicy = yopet.Services.PluginHosting.PluginPermissionPolicyExtensions.Parse(
                pluginHost.GetConfig("st_permission_policy") ?? config.PluginPermissionPolicy);
            pluginLoader.LoadFromDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "plugins"));
            var pluginInitTask = pluginLoader.InitializeAllAsync(pluginHost);

            // ── 启动全局定时任务调度器（主程序与所有插件共用，Quartz.NET） ──
            scheduler.Start();
            desktop.Exit += (_, _) =>
            {
                scheduler.Stop();
                _serviceProvider?.Dispose();
            };

            // ── 宠物窗口 ──
            var petVm = new PetViewModel(configService, dispatcher, petdexService,
                pluginHost.PluginActions,
                pluginHost.FileActions,
                pluginHost.Events);
            PetViewModel = petVm;
            petVm.FileDropPipeline = (files, itemType) =>
                pluginHost.RunFileHandlersAsync(files, itemType);
            petVm.RefreshActionsCallback = () =>
            {
                petVm.RefreshPluginActions(pluginHost.PluginActions);
                petVm.RefreshFileActions(pluginHost.FileActions);
            };
            _ = RefreshPluginsWhenReadyAsync(pluginInitTask, petVm, pluginHost, dispatcher);
            var petWindow = new PetWindow
            {
                DataContext = petVm,
                Position = new PixelPoint((int)config.PetWindowX, (int)config.PetWindowY),
            };

            // ── 连接插件气泡回调 ──
            pluginHost.OnApplyFontFamily = ArcUi.ApplyFontFamily;
            pluginHost.OnShowThought = (title, text) =>
                petVm.ShowFileDropInfo(title, text);
            pluginHost.OnShowQueuedThought = (title, text) =>
                dispatcher.Post(() =>
                {
                    petVm.ThoughtAssistant = PetViewModel.FormatBubbleTitle(title);
                    petVm.ThoughtText = text;
                    petVm.IsShowingThought = true;
                });
            pluginHost.OnHideThought = () =>
                dispatcher.Post(() =>
                    petVm.IsShowingThought = false);
            pluginHost.OnShowReaction = emoji =>
                petVm.ShowReaction(emoji);
            // 动画轮换在后台线程推进，绑定属性必须回到 UI 线程再写
            pluginHost.OnStartAnimation = anim =>
                dispatcher.Post(() => petVm.AnimCurrentRow = (int)anim);
            pluginHost.OnStopAnimation = () =>
                dispatcher.Post(() => petVm.AnimCurrentRow = 0);
            pluginHost.OnTaskRunningChanged = running =>
                dispatcher.Post(() => petVm.IsTaskRunning = running);
            petVm.CancelTaskCallback = () =>
                pluginHost.CancelCurrentTask();

            // ── 热重载插件（右键菜单触发：清理→卸载→重载→初始化→刷新 UI 动作） ──
            petVm.ReloadPluginsCallback = () =>
                _ = ReloadPluginsAsync(petVm, pluginHost, localizer, dispatcher);

            // ── 连接会话事件 ──
            pluginHost.OnSessionStarted = session =>
                dispatcher.Post(() => petVm.OnSessionStarted(session));
            pluginHost.OnSessionEnded = () =>
                dispatcher.Post(() => petVm.OnSessionEnded());
            petVm.EndSessionCallback = () =>
                pluginHost.CurrentSession?.Cancel();

            // ── 插件事件池冲突提示（重复注册/多插件共存时展示给用户，仅注册阶段触发一次） ──
            pluginHost.Events.ConflictDetected += (_, args) =>
                dispatcher.Post(() =>
                {
                    System.Diagnostics.Debug.WriteLine($"[EventPool] {args.Message}");
                    if (App.PetViewModel is { } vm)
                        vm.ShowFileDropInfo("⚠️ 插件事件冲突", args.Message);
                });

            // ── 连接插件配置弹窗 ──
            pluginHost.OnShowPluginConfig = async section =>
            {
                try
                {
                    await Views.PluginConfigDialog.ShowAsync(petWindow, section,
                        key => configService.GetPluginValue(key),
                        values => pluginHost.SavePluginConfig(values));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[ConfigDialog] Error: {ex}");
                    // 出错时尝试用简单方式显示
                    pluginHost.ShowThought(localizer.Get("Localization.PetWindow.ConfigLoadFailed"), ex.Message);
                }
            };

            // ── 连接剪贴板 ──
            petVm.ClipboardSetText = text =>
            {
                try
                {
                    var psi = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "powershell",
                        Arguments = $"-Command \"Set-Clipboard -Value '{text.Replace("'", "''")}'\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    System.Diagnostics.Process.Start(psi);
                }
                catch { }
            };

            // ── 连接插件输入框回调 ──
            pluginHost.OnShowInputDialog = async (title, placeholder, initial) =>
                await Views.InputDialog.ShowAsync(petWindow, title, placeholder, initial);

            // ── 连接插件确认框回调 ──
            pluginHost.OnShowConfirmDialog = async (title, text) =>
                await Views.ConfirmDialog.ShowAsync(petWindow, title, text);

            // ── 连接插件选项/输入对话框回调 ──
            pluginHost.OnShowPromptDialog = config =>
                dispatcher.InvokeAsync<IReadOnlyList<string>?>(
                    () => Views.PromptDialog.ShowAsync(petWindow, config));

            pluginHost.OnShowDialog = dialog =>
            {
                var popup = PetWindow.ShowDialogOn(
                    petWindow,
                    dialog.View,
                    dialog.Options.ShowClose,
                    dialog.Options.BottomInset);

                popup.Closed += (_, _) => dialog.Cancel();
                return () => { if (popup.IsVisible) popup.Close(); };
            };

            // ── 连接插件列表弹窗回调 ──
            pluginHost.OnShowListDialog = async config =>
                await Views.ListDialog.ShowAsync(petWindow, config);

            // ── 连接插件自定义页面弹窗（插件 dll 内嵌 XAML，点击弹窗外部关闭） ──
            pluginHost.OnShowCustomView = (view, title) =>
            {
                // 所有插件页面统一走同一个卡片外壳：页面没自带 YopetDialogCard 就由宿主包一层，
                // 标题、右上角操作区、关闭按钮对齐都交给它，页面不用各写一套。
                var prepareWatch = System.Diagnostics.Stopwatch.StartNew();
                var content = yopet.UI.Components.DialogPageHost.Prepare(view, title);
                prepareWatch.Stop();
                pluginHost.Logger.Info(
                    $"[宿主] 打开自定义页「{title}」：Prepared={!ReferenceEquals(content, view)}，" +
                    $"宽度={content.Width}，外壳准备 {prepareWatch.ElapsedMilliseconds} ms");

                var popup = PetWindow.ShowDialogOn(petWindow, content);
                var closed = new TaskCompletionSource();
                popup.Opened += (_, _) => pluginHost.Logger.Info(
                    $"[宿主] 自定义页已显示：窗口 {popup.Width:0}×{popup.Height:0}");
                popup.Closed += (_, _) =>
                {
                    // 关闭后释放插件页面引用，避免插件 ALC / 图片资源长期驻留
                    popup.Content = null;
                    closed.TrySetResult();
                };
                return closed.Task;
            };

            desktop.MainWindow = petWindow;
            petWindow.Show();

            // 冷启动指标写独立文件（不走缓冲日志，进程被强杀也不丢），便于回归对比
            var startupMs = System.Diagnostics.Stopwatch
                .GetElapsedTime(Program.StartTimestamp).TotalMilliseconds;
            pluginHost.Logger.Info(
                $"冷启动完成：{startupMs:F0} ms（插件 {pluginHost.LoadedPlugins.Count} 个，动作 {pluginHost.PluginActions.Count} 个）");
            try
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "yopet");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "startup.log"),
                    $"{DateTime.Now:O}\t{startupMs:F0}ms\tplugins={pluginHost.LoadedPlugins.Count}" +
                    $"\tactions={pluginHost.PluginActions.Count}{Environment.NewLine}");
            }
            catch { /* 指标写不进去不影响启动 */ }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static readonly ConditionalWeakTable<ScrollViewer, ScrollFadeBehavior> ScrollBehaviors = new();

    private static void AttachScrollBehavior(ScrollViewer scroll)
    {
        if (ScrollBehaviors.TryGetValue(scroll, out _)) return;
        ScrollBehaviors.Add(scroll, new ScrollFadeBehavior(scroll));
    }

    /// <summary>
    /// 滚动条「滚动时淡入、停手淡出」的行为。
    ///
    /// 之前每次滚动都在视觉树里 `GetVisualDescendants().OfType&lt;ScrollBar&gt;()` 重新找一遍，
    /// 滚动事件是高频路径：现在改为第一次使用时取一次并缓存，之后只是写两个属性。
    /// </summary>
    private sealed class ScrollFadeBehavior
    {
        private readonly ScrollViewer _scroll;
        private readonly Avalonia.Threading.DispatcherTimer _timer;
        private Avalonia.Controls.Primitives.ScrollBar[] _bars = [];

        public ScrollFadeBehavior(ScrollViewer scroll)
        {
            _scroll = scroll;
            _timer = new Avalonia.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(700),
            };
            _timer.Tick += (_, _) => Hide();

            scroll.AllowAutoHide = false;
            scroll.ScrollChanged += OnScrollChanged;
            scroll.PointerExited += (_, _) => Hide();
            scroll.Loaded += (_, _) => RefreshBars();

            Avalonia.Threading.Dispatcher.UIThread.Post(Hide, Avalonia.Threading.DispatcherPriority.Loaded);
        }

        private void RefreshBars()
        {
            _bars = _scroll.GetVisualDescendants()
                .OfType<Avalonia.Controls.Primitives.ScrollBar>()
                .ToArray();
        }

        private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
        {
            if (!_scroll.IsPointerOver) return;
            if (e.OffsetDelta.X == 0 && e.OffsetDelta.Y == 0) return;
            Show();
        }

        private void SetBars(double opacity, bool hitTest)
        {
            if (_bars.Length == 0) RefreshBars();
            foreach (var bar in _bars)
            {
                bar.Opacity = opacity;
                bar.IsHitTestVisible = hitTest;
            }
        }

        private void Hide()
        {
            _timer.Stop();
            SetBars(0, false);
        }

        private void Show()
        {
            SetBars(1, true);
            _timer.Stop();
            _timer.Start();
        }
    }

    /// <summary>0=空闲，1=正在刷新插件（防止连点触发多次并发重载）。</summary>
    private int _pluginsReloading;

    /// <summary>
    /// 刷新插件：整个重载流程放在后台线程执行，UI 线程只负责切换动作列表和气泡提示。
    ///
    /// 之前直接在 UI 线程 await ReloadAllAsync：清理、卸载等待（旧代码每个插件阻塞 5 秒 + 反复 GC）、
    /// 重新加载和初始化全部压在同一根 UI 线程上，所以一点「刷新插件」整个宠物就卡死。
    /// </summary>
    private async Task ReloadPluginsAsync(
        PetViewModel petVm, PluginHostImpl pluginHost, ILocalizer localizer, IDispatcherService dispatcher)
    {
        if (Interlocked.Exchange(ref _pluginsReloading, 1) == 1) return;

        try
        {
            // 1) 先在 UI 线程松开旧动作引用：否则 VM 还持有旧插件委托，旧程序集无法卸载
            petVm.RefreshPluginActions(null);
            petVm.RefreshFileActions(null);
            petVm.ShowFileDropInfo(
                localizer.Get("Localization.PetWindow.ReloadPluginsRunning"),
                localizer.Get("Localization.PetWindow.ReloadPluginsRunningMsg"));

            // 2) 清理 / 卸载 / 加载 / 初始化全部在后台线程，不占用 UI 线程
            await Task.Run(() => pluginHost.ReloadAllAsync());

            // 3) 回到 UI 线程应用新动作并提示结果
            await dispatcher.InvokeAsync(() =>
            {
                petVm.RefreshPluginActions(pluginHost.PluginActions);
                petVm.RefreshFileActions(pluginHost.FileActions);
                petVm.ShowFileDropInfo(
                    localizer.Get("Localization.PetWindow.ReloadPluginsDone"),
                    string.Format(localizer.Get("Localization.PetWindow.ReloadPluginsDoneMsg"),
                        pluginHost.PluginActions.Count, pluginHost.FileActions.Count));
            });
        }
        catch (Exception ex)
        {
            pluginHost.Logger.Error("插件刷新失败", ex);
            dispatcher.Post(() =>
                petVm.ShowFileDropInfo(
                    localizer.Get("Localization.PetWindow.ReloadPluginsFailed"),
                    ex.Message));
        }
        finally
        {
            Interlocked.Exchange(ref _pluginsReloading, 0);
        }
    }

    private static async Task RefreshPluginsWhenReadyAsync(
        Task initTask, PetViewModel petVm, PluginHostImpl pluginHost, IDispatcherService dispatcher)
    {
        try { await initTask; }
        catch { }

        dispatcher.Post(() =>
        {
            petVm.RefreshPluginActions(pluginHost.PluginActions);
            petVm.RefreshFileActions(pluginHost.FileActions);


        });
    }

}
