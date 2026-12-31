using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Sdk;

namespace yopet.ViewModels;

public partial class PetViewModel : ObservableObject
{
    private readonly IConfigService _configService;
    private readonly IPetdexService _petdexService;
    private readonly IDispatcherService _dispatcher;
    private readonly Random _random = new();
    /// <summary>Petdex 宠物 ID 前缀（完整 ID 形如 petdex:kirby）。</summary>
    private const string PetdexIdPrefix = "petdex:";
    private CancellationTokenSource? _pageCts;
    private int _dragGeneration;

    // ── 宠物悬浮提示（来自插件事件池） ──
    private readonly PluginEventPool? _eventPool;

    // ── 精灵图属性 ──

    [ObservableProperty]
    private string _petName = "";

    [ObservableProperty]
    private string _spritesheetPath = "";

    [ObservableProperty]
    private int _animFrameWidth = 192;

    [ObservableProperty]
    private int _animFrameHeight = 208;

    [ObservableProperty]
    private int _animColumns = 8;

    [ObservableProperty]
    private int _animRows = 9;

    [ObservableProperty]
    private double _animFrameDurationMs = 100.0;

    [ObservableProperty]
    private int _animCurrentRow;

    // ── 反应气泡 ──

    [ObservableProperty]
    private string _currentReaction = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyBubbleVisible))]
    [NotifyPropertyChangedFor(nameof(IsShowingTextBubble))]
    private bool _isReacting;

    // ── Agent 对话监测气泡 ──

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyBubbleVisible))]
    [NotifyPropertyChangedFor(nameof(IsShowingTextBubble))]
    [NotifyPropertyChangedFor(nameof(IsBubbleTitleVisible))]
    [NotifyPropertyChangedFor(nameof(IsBubbleCloseVisible))]
    private bool _isShowingThought;

    /// <summary>气泡里正在展示自定义内容（例如插件审批卡片）；此时隐藏文本气泡、由内容顶替。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnyBubbleVisible))]
    [NotifyPropertyChangedFor(nameof(IsShowingTextBubble))]
    [NotifyPropertyChangedFor(nameof(IsBubbleTitleVisible))]
    [NotifyPropertyChangedFor(nameof(IsBubbleCloseVisible))]
    [NotifyPropertyChangedFor(nameof(BubbleTitleIcon))]
    [NotifyPropertyChangedFor(nameof(BubbleTitleText))]
    private bool _isBubbleContentActive;

    /// <summary>自定义内容是否带标题（标题复用气泡原生标题行，保证字体/位置与原气泡一致）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBubbleTitleVisible))]
    [NotifyPropertyChangedFor(nameof(BubbleTitleIcon))]
    [NotifyPropertyChangedFor(nameof(BubbleTitleText))]
    private bool _isBubbleContentTitled;

    [ObservableProperty]
    private string _thoughtText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThoughtTitleIcon))]
    [NotifyPropertyChangedFor(nameof(ThoughtTitleText))]
    [NotifyPropertyChangedFor(nameof(BubbleTitleIcon))]
    [NotifyPropertyChangedFor(nameof(BubbleTitleText))]
    private string _thoughtAssistant = "";

    /// <summary>自定义气泡内容的独立标题（不会和思考气泡的 ThoughtAssistant 互相覆盖）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BubbleTitleIcon))]
    [NotifyPropertyChangedFor(nameof(BubbleTitleText))]
    private string _bubbleContentTitle = "";

    /// <summary>气泡标题的插件图标；没有专属图标时为空，使用气泡自带图标。</summary>
    public string ThoughtTitleIcon => SplitBubbleTitle(ThoughtAssistant).Icon;

    /// <summary>去掉插件图标后的气泡标题文字。</summary>
    public string ThoughtTitleText => SplitBubbleTitle(ThoughtAssistant).Text;

    /// <summary>当前气泡标题行实际显示的图标：自定义内容带标题时用内容自己的，否则用思考气泡的。</summary>
    public string BubbleTitleIcon =>
        IsBubbleContentActive && IsBubbleContentTitled
            ? SplitBubbleTitle(BubbleContentTitle).Icon
            : ThoughtTitleIcon;

    /// <summary>当前气泡标题行实际显示的文字。</summary>
    public string BubbleTitleText =>
        IsBubbleContentActive && IsBubbleContentTitled
            ? SplitBubbleTitle(BubbleContentTitle).Text
            : ThoughtTitleText;

    /// <summary>文本气泡是否显示 —— 自定义内容占用气泡时让位。</summary>
    public bool IsShowingTextBubble => (IsReacting || IsShowingThought) && !IsBubbleContentActive;

    /// <summary>气泡原生标题行是否显示（思考气泡带标题；自定义内容设置标题时也复用这一行）。</summary>
    public bool IsBubbleTitleVisible => IsShowingThought || (IsBubbleContentActive && IsBubbleContentTitled);

    /// <summary>
    /// 气泡右上角关闭按钮是否显示：文本思考气泡和自定义内容需要关闭；
    /// 只有单个表情图标的 reaction 气泡自动消失，不显示关闭按钮。
    /// </summary>
    public bool IsBubbleCloseVisible => IsShowingThought || IsBubbleContentActive;

    /// <summary>
    /// 任一气泡可见（统一外部 Popup 绑定）。
    /// 前台有全屏应用（游戏）时普通文本气泡不弹：窗口一出现会把它的独占全屏踢掉，游戏就最小化回桌面了；
    /// 但自定义内容（需要用户操作的审批等）不能丢，所以不受全屏守卫影响。
    /// </summary>
    public bool IsAnyBubbleVisible =>
        IsBubbleContentActive ||
        ((IsReacting || IsShowingThought) && !yopet.Core.Platform.FullscreenGuard.IsForegroundFullscreen);

    /// <summary>全屏状态变了之后，让气泡重新判断一次要不要显示。</summary>
    public void RefreshBubbleVisibility() => OnPropertyChanged(nameof(IsAnyBubbleVisible));

    /// <summary>当前宠物定义</summary>
    public PetDefinition? CurrentPet { get; private set; }

    /// <summary>已安装的 Petdex 宠物列表</summary>
    public List<PetDefinition> PetdexPets { get; private set; } = [];

    /// <summary>交互动作（右键菜单用，由插件注册）</summary>
    public List<PetActionConfig> Actions { get; } = [];

    /// <summary>文件拖放动作（径向菜单用）</summary>
    public List<FileActionConfig> FileActions => _fileActions;
    private readonly List<FileActionConfig> _fileActions = [];

    /// <summary>是否处于激活模式</summary>
    public bool IsActivated => ActivatedFileAction != null;

    /// <summary>显示 💡 指示灯（激活且无任务进行中；会话中显示 📋）</summary>
    public bool IsIndicatorVisible => IsActivated && !IsTaskRunning;

    /// <summary>指示灯文字：会话中 📋，普通激活 💡</summary>
    public string IndicatorText => IsSessionActive ? "📋" : "💡";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActivated))]
    [NotifyPropertyChangedFor(nameof(IsIndicatorVisible))]
    private FileActionConfig? _activatedFileAction;

    /// <summary>剪贴板写入回调（由 UI 层设置）</summary>
    public Action<string>? ClipboardSetText { get; set; }

    /// <summary>
    /// 文件拖放管线（由 App 接到 IPluginHost）：返回 true 表示已有插件处理，不再弹径向菜单。
    /// </summary>
    public Func<IReadOnlyList<string>, ItemType, Task<bool>>? FileDropPipeline { get; set; }

    /// <summary>尝试把拖入的文件交给插件管线处理。</summary>
    public Task<bool> TryHandleDropAsync(IReadOnlyList<string> files, ItemType itemType) =>
        FileDropPipeline is null
            ? Task.FromResult(false)
            : FileDropPipeline(files, itemType);

    /// <summary>是否有任务正在执行（控制进度环显隐，隐藏 💡）</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIndicatorVisible))]
    private bool _isTaskRunning;

    /// <summary>取消任务回调（由 App 层设置，调用插件 host.CancelCurrentTask）</summary>
    public Action? CancelTaskCallback { get; set; }

    /// <summary>热重载插件回调（由 App 层设置，调用宿主重载并刷新动作列表）</summary>
    public Action? ReloadPluginsCallback { get; set; }

    public Action? RefreshActionsCallback { get; set; }

    /// <summary>
    /// 刷新插件注册的右键动作（热重载后调用，右键菜单下次打开即生效）。
    /// </summary>
    public void RefreshPluginActions(IEnumerable<PetActionConfig>? pluginActions)
    {
        Actions.Clear();
        if (pluginActions != null) Actions.AddRange(pluginActions);
    }

    /// <summary>刷新插件注册的文件动作（热重载后调用）</summary>
    public void RefreshFileActions(IEnumerable<FileActionConfig>? fileActions)
    {
        _fileActions.Clear();
        if (fileActions != null) _fileActions.AddRange(fileActions);

        // 热重载后旧动作对象已被替换：松开对旧插件委托的引用，避免旧程序集无法卸载
        if (ActivatedFileAction is { } current && !_fileActions.Contains(current))
            ActivatedFileAction = null;
    }

    // ── 会话多步工作流 ──

    /// <summary>当前活跃会话（无则为 null）</summary>
    public ISession? CurrentSession { get; set; }

    /// <summary>是否有会话进行中</summary>
    public bool IsSessionActive => CurrentSession?.IsActive == true;

    /// <summary>结束会话回调（由 App 层设置，调用 host.CurrentSession.Cancel）</summary>
    public Action? EndSessionCallback { get; set; }

    [RelayCommand]
    private void CancelRunningTask()
    {
        CancelTaskCallback?.Invoke();
    }

    // ── 会话事件（由 App 层通过回调调用） ──

    /// <summary>会话启动时调用</summary>
    public void OnSessionStarted(ISession session)
    {
        CurrentSession = session;

        // 同步激活状态到 VM，使拖放路由能识别
        var match = _fileActions.FirstOrDefault(a =>
            a.Name.Equals(session.Title, StringComparison.OrdinalIgnoreCase));
        if (match != null)
            ActivatedFileAction = match;

        OnPropertyChanged(nameof(IndicatorText));
        ShowFileDropInfo($"📋 {session.Title}", string.IsNullOrEmpty(session.Status)
            ? "会话已开始，拖入文件继续处理" : session.Status);
    }

    /// <summary>会话结束时调用</summary>
    public void OnSessionEnded()
    {
        CurrentSession = null;
        ActivatedFileAction = null;
        OnPropertyChanged(nameof(IndicatorText));
        ShowFileDropInfo("✅ 会话已结束", "多步工作流已完成，恢复常规模式。");
    }

    public PetViewModel(IConfigService configService, IDispatcherService dispatcher,
        IPetdexService petdexService,
        IReadOnlyList<PetActionConfig>? pluginActions = null,
        IReadOnlyList<FileActionConfig>? fileActions = null,
        PluginEventPool? eventPool = null)
    {
        _configService = configService;
        _dispatcher = dispatcher;
        _petdexService = petdexService;
        _eventPool = eventPool;

        // 加载插件注册的文件动作
        if (fileActions != null && fileActions.Count > 0)
            _fileActions.AddRange(fileActions);

        // 扫描已安装宠物
        ReloadPetdexPets();

        // 加载上次使用的宠物
        var cfg = configService.Config;
        ApplyPetById(cfg.CurrentPetId);
        _petName = string.IsNullOrEmpty(cfg.PetName) && CurrentPet != null
            ? CurrentPet.Name
            : cfg.PetName;

        // 合并插件注册的动作
        if (pluginActions != null && pluginActions.Count > 0)
        {
            var merged = new List<PetActionConfig>(Actions);
            merged.AddRange(pluginActions);
            Actions = merged;
        }

        // 恢复上次激活的默认操作
        RestoreActivatedAction();

        // 监听配置保存事件（动画速度立即生效）
        PetEvents.ConfigSaved += OnConfigSaved;
    }

    private void OnConfigSaved()
    {
        AnimFrameDurationMs = _configService.Config.AnimFrameDurationMs;
    }

    /// <summary>重新扫描 ~/.codex/pets/ + ~/.petdex/pets/</summary>
    [RelayCommand]
    public void ReloadPetdexPets()
    {
        PetdexPets = _petdexService.GetInstalledPetIds()
            .Select(id => _petdexService.ToPetDefinition(id))
            .Where(p => p != null)
            .Cast<PetDefinition>()
            .ToList();
        OnPropertyChanged(nameof(PetdexPets));
    }

    /// <summary>按 petdex:xxx 格式 ID 切换到宠物</summary>
    public void ApplyPetById(string petId)
    {
        if (!petId.StartsWith(PetdexIdPrefix))
        {
            // 无有效 ID 时选第一个已安装宠物
            var first = PetdexPets.FirstOrDefault();
            if (first != null) { ApplyPetDefinition(first); }
            return;
        }

        var slug = petId[PetdexIdPrefix.Length..];
        var def = _petdexService.ToPetDefinition(slug);
        if (def != null) ApplyPetDefinition(def);
    }

    private void ApplyPetDefinition(PetDefinition pet)
    {
        CurrentPet = pet;
        PetName = pet.Name;
        // 先设为待机
        AnimCurrentRow = 0;
        // ★ 先更新尺寸，再换精灵图 —— SpritesheetView.OnSpritesheetChanged
        //   需要正确的 FrameWidth/FrameHeight 来解码新宠物的帧
        AnimFrameWidth = pet.FrameWidth;
        AnimFrameHeight = pet.FrameHeight;
        AnimColumns = pet.Columns;
        AnimRows = pet.Rows;
        SpritesheetPath = pet.SpritesheetPath;
        AnimFrameDurationMs = _configService.Config.AnimFrameDurationMs;
        AnimCurrentRow = 0;

        _configService.Config.CurrentPetId = pet.Id;
        _configService.Config.PetName = pet.Name;
        _configService.Save();
    }

    /// <summary>
    /// 卸载指定宠物（petdex:xxx）并刷新已安装列表，返回是否删除了宠物文件。
    /// 卸载的是当前宠物时切换到剩下的第一只；一只都不剩就清空显示，
    /// 下次启动再自动选第一只可用宠物。目录删除失败时异常向上抛给调用方。
    /// </summary>
    public bool UninstallPet(string petId)
    {
        if (!petId.StartsWith(PetdexIdPrefix)) return false;

        var removed = _petdexService.UninstallPet(petId[PetdexIdPrefix.Length..]);
        if (!removed) return false;

        ReloadPetdexPets();
        if (CurrentPet?.Id != petId) return true;

        var fallback = PetdexPets.FirstOrDefault();
        if (fallback is null) ClearCurrentPet();
        else ApplyPetDefinition(fallback);
        return true;
    }

    private void ClearCurrentPet()
    {
        CurrentPet = null;
        PetName = "";
        SpritesheetPath = "";
        _configService.Config.CurrentPetId = "";
        _configService.Config.PetName = "";
        _configService.Save();
    }

    /// <summary>保存宠物窗口位置（下次启动恢复）</summary>
    public void SavePosition(double x, double y)
    {
        _configService.Config.PetWindowX = x;
        _configService.Config.PetWindowY = y;
        _configService.Save();
    }

    // ── 交互 ──

    [RelayCommand]
    private void SingleClick()
    {
        AnimCurrentRow = 3; // waving
        ResetAnimRowAfterDelay();
    }

    [RelayCommand]
    private async Task PerformAction(PetActionConfig? action)
    {
        if (action == null) return;

        if (action.ActionCallback != null)
        {
            AnimCurrentRow = 7; // running
            try { await action.ActionCallback(); }
            catch (Exception ex)
            {
                AnimCurrentRow = 5; // failed
                ShowFileDropInfo("⚠️ 插件错误", ex.Message);
            }
            ResetAnimRowAfterDelay();
            return;
        }

        ShowReaction(action.Reaction);
        ResetAnimRowAfterDelay();
    }

    /// <summary>激活一个文件动作为默认拖放操作</summary>
    public void ActivateAction(FileActionConfig action)
    {
        ActivatedFileAction = action;
        _configService.Config.ActivatedFileActionName = action.Name;
        _configService.Save();
        ShowFileDropInfo("📌 已锁定", $"「{action.Emoji} {action.Name}」\n拖文件将直接执行此操作，右键可解锁。");
    }

    /// <summary>解锁默认拖放操作</summary>
    public void DeactivateAction()
    {
        if (ActivatedFileAction == null) return;
        var name = ActivatedFileAction.Name;
        ActivatedFileAction = null;
        _configService.Config.ActivatedFileActionName = null;
        _configService.Save();
        ShowFileDropInfo("🔓 已解锁", $"「{name}」已取消锁定，拖文件将恢复弹出选项菜单。");
    }

    /// <summary>重启后恢复上次激活的操作</summary>
    private void RestoreActivatedAction()
    {
        var savedName = _configService.Config.ActivatedFileActionName;
        if (string.IsNullOrEmpty(savedName)) return;
        var match = _fileActions.FirstOrDefault(a =>
            a.Name.Equals(savedName, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            ActivatedFileAction = match;
            // 不弹气泡，安静恢复
        }
    }

    [RelayCommand]
    private void SelectPet(PetDefinition? pet)
    {
        if (pet == null) return;
        ApplyPetDefinition(pet);
        ShowReaction("✨");
    }

    private async void ResetAnimRowAfterDelay()
    {
        await Task.Delay(1500);
        _dispatcher.Post(() => AnimCurrentRow = 0);
    }

    /// <summary>拖拽结束后 1.5s 恢复待机（含代际防冲突）</summary>
    public void ScheduleIdleAfterDrag()
    {
        var gen = Interlocked.Increment(ref _dragGeneration);
        Task.Delay(1500).ContinueWith(_ =>
        {
            if (gen == _dragGeneration)
                _dispatcher.Post(() => AnimCurrentRow = 0);
        });
    }

    public void ShowReaction(string reaction)
    {
        _dispatcher.Post(() =>
        {
            CurrentReaction = reaction;
            IsReacting = true;
        });
        Task.Delay(2000).ContinueWith(_ =>
            _dispatcher.Post(() => IsReacting = false));
        // 动画行复位：表情气泡消失时同时恢复待机
        Task.Delay(2000).ContinueWith(_ =>
            _dispatcher.Post(() => AnimCurrentRow = 0));
    }

    private static readonly IReadOnlyDictionary<string, string> BubbleTitleIcons =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Settings"] = "⚙️",
            ["Health Reminder"] = "💚",
            ["AI Quota"] = "🤖",
            ["Agent Hooks"] = "🧩",
            ["File Tools"] = "🗂️",
            ["Mail to Markdown"] = "✉️",
            ["Pin Top"] = "📌",
            ["Script Manager"] = "📜",
            ["Image Organizer"] = "🖼️",
            ["Program Scheduler"] = "⏰",
            ["Xaml Demo"] = "🧪",
            ["Opencode"] = "🌀",
            ["Claude Code"] = "🦾",
            ["Reasonix Code"] = "🧠",
            ["设置"] = "⚙️",
            ["健康提醒"] = "💚",
            ["额度查询"] = "🔑",
            ["Agent 钩子"] = "🧩",
            ["文件工具"] = "🗂️",
            ["邮件转 Markdown"] = "✉️",
            ["窗口置顶器"] = "📌",
            ["脚本管理器"] = "📜",
            ["图片整理器"] = "🖼️",
            ["程序定时启停"] = "⏰",
        };

    /// <summary>给纯文字气泡标题补一个合适的图标；已有图标则保持原样。</summary>
    public static string FormatBubbleTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "💬";
        var text = title.Trim();
        if (HasLeadingIcon(text)) return text;
        return BubbleTitleIcons.TryGetValue(text, out var icon)
            ? $"{icon} {text}"
            : text;
    }

    private static (string Icon, string Text) SplitBubbleTitle(string? title)
    {
        var text = title?.Trim() ?? "";
        if (string.IsNullOrEmpty(text)) return ("", "");
        var icon = System.Globalization.StringInfo.GetNextTextElement(text);
        if (!HasLeadingIcon(icon)) return ("", text);
        return (icon, text[icon.Length..].TrimStart());
    }

    private static bool HasLeadingIcon(string text)
    {
        var first = text[0];
        return char.IsSurrogate(first) || (first >= 0x2000 && first <= 0x2BFF);
    }

    private bool _isBubbleHovered;
    private bool _hideThoughtPending;
    private int _thoughtVersion;

    /// <summary>
    /// UI 层可选接管文本气泡轮换：参数是「把新内容写进绑定属性」的委托。
    /// 返回 true 表示已接管（会稍后调用 apply）；否则直接应用。
    /// </summary>
    public Func<Action, bool>? BubbleSwapScheduler { get; set; }

    /// <summary>UI 层可选接管文本气泡收起：参数是「把气泡隐藏」的委托。</summary>
    public Func<Action, bool>? BubbleHideScheduler { get; set; }

    /// <summary>由宠物窗口同步：鼠标是否悬停在宠物或气泡上（悬停时文本气泡延后隐藏）。</summary>
    public void SetBubbleHovered(bool hovered)
    {
        if (_isBubbleHovered == hovered) return;
        _isBubbleHovered = hovered;
        if (hovered) return;

        _ = HideThoughtAfterHoverEndAsync();
    }

    private async Task HideThoughtAfterHoverEndAsync()
    {
        // 从宠物移到气泡是两个窗口，留一点缓冲避免悬停切换瞬间误隐藏
        await Task.Delay(250).ConfigureAwait(false);
        _dispatcher.Post(() =>
        {
            if (_isBubbleHovered || !_hideThoughtPending) return;
            _hideThoughtPending = false;
            HideThought();
        });
    }

    private void HideThoughtIfCurrent(int version)
    {
        if (version != Volatile.Read(ref _thoughtVersion)) return;
        if (_isBubbleHovered)
        {
            _hideThoughtPending = true;
            return;
        }
        HideThought();
    }

    /// <summary>
    /// 自定义气泡/交互弹窗占用气泡时彻底取消当前文本气泡（含分页与隐藏计时），
    /// 避免自定义内容结束后旧文本又冒出来。
    /// </summary>
    public void DismissThoughtForCustomContent()
    {
        Interlocked.Increment(ref _thoughtVersion);
        _pageCts?.Cancel();
        _hideThoughtPending = false;

        void Apply() => IsShowingThought = false;
        if (_dispatcher.CheckAccess()) Apply();
        else _dispatcher.Post(Apply);
    }

    /// <summary>用户点击气泡关闭按钮：取消失效/分页计时并播放退场动画。</summary>
    public void CloseThought()
    {
        Interlocked.Increment(ref _thoughtVersion);
        _pageCts?.Cancel();
        _hideThoughtPending = false;
        HideThought();
    }

    /// <summary>收起文本气泡（可由 UI 层接管，先播退场动画再隐藏）。</summary>
    public void HideThought()
    {
        void Apply() => _dispatcher.Post(() => IsShowingThought = false);
        if (BubbleHideScheduler is { } scheduler && scheduler(Apply))
            return;
        Apply();
    }

    /// <summary>显示插件队列里的气泡消息（Agent hooks 等），与普通气泡共用同一套轮换/淡入动效。</summary>
    public void ShowQueuedThought(string title, string text)
    {
        var version = Interlocked.Increment(ref _thoughtVersion);
        _pageCts?.Cancel();

        void Apply()
        {
            _dispatcher.Post(() =>
            {
                if (version != Volatile.Read(ref _thoughtVersion)) return;
                _hideThoughtPending = false;
                ThoughtAssistant = FormatBubbleTitle(title);
                ThoughtText = text;
                IsShowingThought = true;
            });
        }

        if (BubbleSwapScheduler is { } scheduler && scheduler(Apply))
            return;
        Apply();
    }

    /// <summary>在对话气泡中显示信息，多行内容自动分页轮播（每批最多 3 行，2 秒切换）</summary>
    public void ShowFileDropInfo(string title, string info)
    {
        // 取消之前的轮播
        _pageCts?.Cancel();
        var version = Interlocked.Increment(ref _thoughtVersion);

        void Apply() => ApplyThoughtDisplay(version, title, info);

        // UI 层需要先播旧气泡退场，再调用 apply 把新文本写进来
        if (BubbleSwapScheduler is { } scheduler && scheduler(Apply))
            return;

        Apply();
    }

    private void ApplyThoughtDisplay(int version, string title, string info)
    {
        _dispatcher.Post(() =>
        {
            if (version != Volatile.Read(ref _thoughtVersion)) return;
            _hideThoughtPending = false;
            ThoughtAssistant = FormatBubbleTitle(title);
            IsShowingThought = true;
            ThoughtText = info;
        });

        var lines = info.Split('\n', StringSplitOptions.None);
        const int linesPerPage = 5;

        if (lines.Length <= linesPerPage)
        {
            // 短文本：一次性显示
            _ = HideThoughtAfterDelayAsync(8000, version);
            return;
        }

        // 长文本：分页轮播
        var pages = new List<string>();
        for (var i = 0; i < lines.Length; i += linesPerPage)
        {
            var page = string.Join("\n", lines.Skip(i).Take(linesPerPage));
            pages.Add(page);
        }

        _pageCts = new CancellationTokenSource();
        var ct = _pageCts.Token;

        // 显示第一页（首屏在 Apply 中已写入，这里覆盖为分页后的第一页）
        _dispatcher.Post(() =>
        {
            if (version == Volatile.Read(ref _thoughtVersion)) ThoughtText = pages[0];
        });

        // 启动轮播：每页 2.5 秒，结束后再展示 2 秒最后一页
        Task.Run(async () =>
        {
            for (var i = 1; i < pages.Count; i++)
            {
                try { await Task.Delay(2500, ct); }
                catch (TaskCanceledException) { return; }

                if (ct.IsCancellationRequested) return;
                var idx = i;
                _dispatcher.Post(() =>
                {
                    if (version == Volatile.Read(ref _thoughtVersion)) ThoughtText = pages[idx];
                });
            }

            // 全部播完后等待 2 秒再隐藏
            try { await Task.Delay(3000, ct); }
            catch (TaskCanceledException) { return; }

            _dispatcher.Post(() => HideThoughtIfCurrent(version));
        }, ct);
    }

    private async Task HideThoughtAfterDelayAsync(int delayMs, int version)
    {
        await Task.Delay(delayMs).ConfigureAwait(false);
        _dispatcher.Post(() => HideThoughtIfCurrent(version));
    }

    // ── 宠物悬浮提示（事件绑定与触发，展示由插件调用气泡组件完成） ──

    /// <summary>鼠标进入宠物：触发事件池悬浮进入事件（由 PetWindow 事件绑定调用）</summary>
    public void OnPetHoverEntered() => _eventPool?.Publish(EventNames.PetHoverEntered);

    /// <summary>鼠标离开宠物：触发事件池悬浮离开事件（由 PetWindow 事件绑定调用）</summary>
    public void OnPetHoverExited() => _eventPool?.Publish(EventNames.PetHoverExited);

    // ── 宠物单击/双击（事件绑定与触发，插件可订阅响应） ──

    /// <summary>单击宠物：触发事件池单击事件（由 PetWindow 识别后调用）</summary>
    public void OnPetClicked() => _eventPool?.Publish(EventNames.PetClicked);

    /// <summary>双击宠物：触发事件池双击事件（由 PetWindow 识别后调用）</summary>
    public void OnPetDoubleClicked() => _eventPool?.Publish(EventNames.PetDoubleClicked);

    public void Cleanup()
    {
        _pageCts?.Cancel();
        _pageCts?.Dispose();
        PetEvents.ConfigSaved -= OnConfigSaved;
    }
}
