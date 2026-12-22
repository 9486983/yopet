using Avalonia.Controls;
using Avalonia.Input.Platform;
using yopet.Core.Interfaces;
using yopet.Sdk;
using yopet.Services.PluginHosting;
using yopet.UI;
using yopet.UI.Components;
using yopet.ViewModels;
using yopet.Views;

namespace yopet.Composition;

/// <summary>
/// 插件宿主 ↔ 宠物 UI 适配层 —— 把 IPluginHost 的 UI 回调桥接到宠物窗口 / 对话框 / 剪贴板。
/// App 生命周期只负责组装，所有具体控件接线集中在本类。
/// </summary>
internal static class PluginHostUiBridge
{
    public static void Attach(
        PluginHostImpl pluginHost,
        PetViewModel petVm,
        PetWindow petWindow,
        IConfigService configService,
        ILocalizer localizer,
        IDispatcherService dispatcher,
        PluginReloadCoordinator reloadCoordinator)
    {
        petVm.RefreshActionsCallback = () =>
        {
            petVm.RefreshPluginActions(pluginHost.PluginActions);
            petVm.RefreshFileActions(pluginHost.FileActions);
        };
        petVm.ReloadPluginsCallback = () => _ = reloadCoordinator.ReloadPluginsAsync(petVm);
        petVm.CancelTaskCallback = () => pluginHost.CancelCurrentTask();
        petVm.EndSessionCallback = () => pluginHost.CurrentSession?.Cancel();

        // ── 插件自定义气泡内容（非交互式通知，可按 duration 自动关闭）──
        // 自动关闭与悬停保持由 PetWindow 负责（它同时管理气泡控件与鼠标悬停状态）。
        Action? interactiveBubbleClose = null;
        var bubbleQueue = new BubblePresentationQueue(
            petWindow, petVm, dispatcher, () => interactiveBubbleClose != null);
        pluginHost.WaitForBubbleSlot = () => bubbleQueue.WaitForSlotAsync();

        pluginHost.OnShowBubbleContent = (content, title, duration) =>
            bubbleQueue.ShowBubbleContent(content, title, duration, prioritize: false);
        pluginHost.OnShowBubbleContentWithPriority = (content, title, duration, prioritize) =>
            bubbleQueue.ShowBubbleContent(content, title, duration, prioritize);

        // ── 插件气泡 / 动画 / 会话回调 ──
        pluginHost.OnApplyFontFamily = ArcUi.ApplyFontFamily;
        pluginHost.OnShowThought = (title, text) =>
            bubbleQueue.ShowThought(title, text);
        pluginHost.OnShowThoughtWithPriority = (title, text, prioritize) =>
            bubbleQueue.ShowThought(title, text, prioritize);
        pluginHost.OnShowQueuedThought = (title, text) =>
            petVm.ShowQueuedThought(title, text);
        pluginHost.OnHideThought = () =>
            dispatcher.Post(() => petVm.HideThought());
        pluginHost.OnShowReaction = emoji => petVm.ShowReaction(emoji);
        // 动画轮换在后台线程推进，绑定属性必须回到 UI 线程再写
        pluginHost.OnStartAnimation = anim =>
            dispatcher.Post(() => petVm.AnimCurrentRow = (int)anim);
        pluginHost.OnStopAnimation = () =>
            dispatcher.Post(() => petVm.AnimCurrentRow = 0);
        pluginHost.OnTaskRunningChanged = running =>
            dispatcher.Post(() => petVm.IsTaskRunning = running);

        pluginHost.OnSessionStarted = session =>
            dispatcher.Post(() => petVm.OnSessionStarted(session));
        pluginHost.OnSessionEnded = () =>
            dispatcher.Post(() => petVm.OnSessionEnded());

        // ── 全局事件冲突提示（任何事件 / 任何插件，统一由事件池快照驱动并本地化） ──
        CancellationTokenSource? conflictDebounce = null;
        var lastConflictSignature = "";

        static string ResolveLabel(ILocalizer loc, string? displayKey, string fallback)
        {
            if (string.IsNullOrWhiteSpace(displayKey)) return fallback;
            var text = loc.Get(displayKey);
            return string.IsNullOrWhiteSpace(text) || string.Equals(text, displayKey, StringComparison.Ordinal)
                ? fallback
                : text;
        }

        void ShowConflictSnapshot()
        {
            var conflicts = pluginHost.Events.GetConflicts();
            if (conflicts.Count == 0)
            {
                lastConflictSignature = "";
                return;
            }

            var signature = string.Join("|", conflicts.Select(c =>
                $"{c.EventName}:{c.Channel}:{string.Join(",", c.PluginNames)}"));
            if (string.Equals(signature, lastConflictSignature, StringComparison.Ordinal))
                return;
            lastConflictSignature = signature;

            var lines = conflicts.Select(conflict =>
            {
                var eventLabel = ResolveLabel(
                    localizer,
                    EventCatalog.Find(conflict.EventName)?.DisplayKey,
                    conflict.EventName);
                var channel = EventChannelCatalog.Resolve(conflict.Channel);
                var channelLabel = ResolveLabel(localizer, channel.DisplayKey, channel.Key);
                return string.Format(
                    localizer.Get("Localization.Events.ConflictMessage"),
                    eventLabel,
                    string.Join(" / ", conflict.PluginNames),
                    channelLabel);
            });

            bubbleQueue.ShowThought(
                localizer.Get("Localization.Events.ConflictTitle"),
                string.Join("\n", lines));
        }

        void ScheduleConflictCheck(int delayMs)
        {
            conflictDebounce?.Cancel();
            conflictDebounce?.Dispose();
            var cts = new CancellationTokenSource();
            conflictDebounce = cts;
            _ = Task.Delay(delayMs, cts.Token).ContinueWith(task =>
            {
                if (!task.IsCanceled)
                    dispatcher.Post(ShowConflictSnapshot);
            }, TaskScheduler.Default);
        }

        void OnConflictsChanged()
        {
            if (dispatcher.CheckAccess()) ScheduleConflictCheck(800);
            else dispatcher.Post(() => ScheduleConflictCheck(800));
        }

        pluginHost.Events.ConflictsChanged += (_, _) => OnConflictsChanged();
        // 插件初始化是异步的：等启动阶段完成后再统一提示一次当前冲突
        OnConflictsChanged();
        dispatcher.Post(() => ScheduleConflictCheck(1200));
        petWindow.Closed += (_, _) =>
        {
            conflictDebounce?.Cancel();
            conflictDebounce?.Dispose();
            bubbleQueue.Dispose();
        };

        // ── 插件配置弹窗 ──
        pluginHost.OnShowPluginConfig = async section =>
        {
            try
            {
                await PluginConfigDialog.ShowAsync(petWindow, section,
                    key => configService.GetPluginValue(key),
                    values => pluginHost.SavePluginConfig(values));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ConfigDialog] Error: {ex}");
                pluginHost.ShowThought(localizer.Get("Localization.PetWindow.ConfigLoadFailed"), ex.Message);
            }
        };

        // ── 剪贴板：走 Avalonia 跨平台 Clipboard（不再依赖 Windows powershell） ──
        petVm.ClipboardSetText = text =>
        {
            var clipboard = TopLevel.GetTopLevel(petWindow)?.Clipboard;
            if (clipboard is null) return;
            _ = clipboard.SetTextAsync(text);
        };

        // ── 插件输入框 / 确认框 / 选项框 ──
        pluginHost.OnShowInputDialog = async (title, placeholder, initial) =>
            await InputDialog.ShowAsync(petWindow, title, placeholder, initial);

        pluginHost.OnShowConfirmDialog = async (title, text) =>
            await ConfirmDialog.ShowAsync(petWindow, title, text);

        pluginHost.OnShowPromptDialog = config =>
            dispatcher.InvokeAsync<IReadOnlyList<string>?>(
                () => PromptDialog.ShowAsync(petWindow, config));

        pluginHost.OnShowDialog = dialog =>
        {
            // 插件选择气泡呈现时，把视图嵌进宠物气泡里（不另开窗口）：
            // 气泡本身成为通用内容宿主，结果完成后 ShowDialogAsync 的 finally 会调用这里的 close 清空气泡。
            if (dialog.Options.Presentation == DialogPresentation.Bubble)
            {
                Action? clear = null;
                void Open()
                {
                    clear = petWindow.ShowBubbleContent(
                        dialog.View, dialog.Options.BubbleTitle, dialog.Cancel);
                    interactiveBubbleClose = clear;
                }
                if (dispatcher.CheckAccess()) Open();
                else dispatcher.InvokeAsync(Open).GetAwaiter().GetResult();

                return () =>
                {
                    var target = clear;
                    if (target == null) return;
                    void Close()
                    {
                        if (ReferenceEquals(interactiveBubbleClose, target))
                            interactiveBubbleClose = null;
                        target();
                    }
                    if (dispatcher.CheckAccess()) Close();
                    else dispatcher.Post(Close);
                };
            }

            var popup = PetWindow.ShowDialogOn(
                petWindow,
                dialog.View,
                dialog.Options.ShowClose,
                dialog.Options.BottomInset);

            popup.Closed += (_, _) => dialog.Cancel();
            return () => { if (popup.IsVisible) popup.Close(); };
        };

        pluginHost.OnShowListDialog = async config =>
            await ListDialog.ShowAsync(petWindow, config);

        // ── 插件自定义页面弹窗（统一卡片外壳，关闭后释放页面引用） ──
        pluginHost.OnShowCustomView = (view, title) =>
        {
            var prepareWatch = System.Diagnostics.Stopwatch.StartNew();
            var content = DialogPageHost.Prepare(view, title);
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
    }
}
