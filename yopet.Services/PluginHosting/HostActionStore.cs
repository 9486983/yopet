using yopet.Core.Models;
using yopet.Sdk;

namespace yopet.Services.PluginHosting;

/// <summary>
/// 宿主上的插件注册状态（菜单动作 / 文件动作 / 配置定义 / 可编程动作）——
/// 单锁保护，对外只暴露数组快照，热重载后台清理与 UI 线程读取互不干扰。
/// </summary>
internal sealed class HostActionStore
{
    /// <summary>已注册动作 + 来源插件程序集（由回调方法所在程序集推断，用于统一目录归属）。</summary>
    internal sealed record RegisteredAction(PluginAction Action, string OwnerAssembly);

    private readonly Lock _gate = new();
    private readonly List<PetActionConfig> _actions = [];
    private readonly List<FileActionConfig> _fileActions = [];
    private readonly List<PluginConfigSection> _configSections = [];
    private readonly List<RegisteredAction> _registeredActions = [];
    private FileActionConfig? _activatedAction;

    public IReadOnlyList<PetActionConfig> Actions
    {
        get { lock (_gate) return _actions.ToArray(); }
    }

    public IReadOnlyList<FileActionConfig> FileActions
    {
        get { lock (_gate) return _fileActions.ToArray(); }
    }

    public IReadOnlyList<PluginConfigSection> ConfigSections
    {
        get { lock (_gate) return _configSections.ToArray(); }
    }

    /// <summary>全部动作（含菜单动作、文件动作与 Api 动作），供 IPluginCatalog 统一查询与调用。</summary>
    public IReadOnlyList<RegisteredAction> RegisteredActions
    {
        get { lock (_gate) return _registeredActions.ToArray(); }
    }

    /// <summary>当前被激活的默认文件操作（激活后拖文件直接执行，不弹菜单）。</summary>
    public FileActionConfig? ActivatedAction
    {
        get => Volatile.Read(ref _activatedAction);
        set => Volatile.Write(ref _activatedAction, value);
    }

    public void Register(PluginAction action)
    {
        var registered = new RegisteredAction(action, ResolveOwnerAssembly(action));

        switch (action.Target)
        {
            case ActionTarget.ContextMenu:
            {
                // 右键菜单
                var config = new PetActionConfig
                {
                    Name = action.Name,
                    Emoji = action.Emoji,
                    Reaction = action.Emoji,
                    Description = action.Description,
                    Group = action.Group,
                    Display = action.Display,
                    ActionCallback = action.Callback,
                };
                lock (_gate)
                {
                    _actions.Add(config);
                    _registeredActions.Add(registered);
                }
                break;
            }
            case ActionTarget.RadialMenu:
            {
                // 径向菜单（文件拖放）
                var config = new FileActionConfig
                {
                    Name = action.Name,
                    Emoji = action.Emoji,
                    Description = action.Description,
                    FileExtensions = action.FileExtensions,
                    AcceptType = action.AcceptType,
                    ActionCallback = action.FileCallback,
                };
                lock (_gate)
                {
                    _fileActions.Add(config);
                    _registeredActions.Add(registered);
                }
                break;
            }
            default:
            {
                // Api / 其它非 UI 动作：只进入统一目录，不出现在菜单
                lock (_gate)
                {
                    _registeredActions.Add(registered);
                }
                break;
            }
        }
    }

    public void UpdateActionName(string currentName, string newName)
    {
        lock (_gate)
        {
            var action = _actions.FirstOrDefault(a => a.Name == currentName);
            if (action != null)
                action.Name = newName;

            foreach (var registered in _registeredActions)
            {
                var candidate = registered.Action;
                if (string.Equals(candidate.Key, currentName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate.Name, currentName, StringComparison.Ordinal))
                {
                    candidate.Name = newName;
                }
            }
        }
    }

    public void RegisterConfig(PluginConfigSection config, string? pluginName)
    {
        if (!string.IsNullOrWhiteSpace(pluginName))
            config.PluginName = pluginName;

        // 替换同一 Key 的已有配置（插件热加载场景）；无 Key 时回退到标题匹配
        lock (_gate)
        {
            _configSections.RemoveAll(c => !string.IsNullOrWhiteSpace(config.Key)
                ? string.Equals(c.Key, config.Key, StringComparison.OrdinalIgnoreCase)
                : c.Title == config.Title);
            _configSections.Add(config);
        }
    }

    /// <summary>优先按稳定 Key 匹配配置分区，其次按 Title 匹配（兼容旧写法）。</summary>
    public PluginConfigSection? FindConfig(string keyOrTitle)
    {
        lock (_gate)
        {
            return _configSections.FirstOrDefault(s => s.Key == keyOrTitle)
                   ?? _configSections.FirstOrDefault(s => s.Title == keyOrTitle);
        }
    }

    public FileActionConfig? FindFileAction(string title)
    {
        lock (_gate)
        {
            return _fileActions.FirstOrDefault(a =>
                a.Name.Equals(title, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>清空全部注册状态并恢复未激活状态。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _actions.Clear();
            _fileActions.Clear();
            _configSections.Clear();
            _registeredActions.Clear();
        }
        ActivatedAction = null;
    }

    private static string ResolveOwnerAssembly(PluginAction action)
    {
        if (!string.IsNullOrWhiteSpace(action.PluginId))
            return action.PluginId.Trim();

        var method = action.InvokeCallback?.Method ?? action.Callback?.Method ?? action.FileCallback?.Method;
        return method?.DeclaringType?.Assembly.GetName().Name ?? "";
    }
}
