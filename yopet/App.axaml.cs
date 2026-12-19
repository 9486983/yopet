using yopet.Platform;
using yopet.Composition;
using yopet.Services.PluginHosting;
using yopet.Services.Scheduling;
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
using yopet.Services.DependencyInjection;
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
        ScrollViewer.LoadedEvent.AddClassHandler<ScrollViewer>((scroll, _) => ScrollFadeBehavior.Attach(scroll));

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // ── 构建 DI 容器 ──
            var services = new ServiceCollection();

            // 基础设施与宿主服务统一走 Attribute 自动注册（见 yopet.Services.DependencyInjection）
            services.AddAutoRegistered(typeof(PluginHostImpl).Assembly, typeof(App).Assembly);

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
            var reloadCoordinator = new PluginReloadCoordinator(pluginHost, localizer, dispatcher);
            _ = reloadCoordinator.RefreshWhenReadyAsync(pluginInitTask, petVm);
            var petWindow = new PetWindow
            {
                DataContext = petVm,
                Position = new PixelPoint((int)config.PetWindowX, (int)config.PetWindowY),
            };


            PluginHostUiBridge.Attach(pluginHost, petVm, petWindow, configService, localizer, dispatcher, reloadCoordinator);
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
}
