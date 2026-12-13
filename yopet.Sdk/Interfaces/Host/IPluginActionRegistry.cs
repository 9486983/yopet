namespace yopet.Sdk;

/// <summary>插件向宿主的「菜单/径向菜单」注册表 —— 只负责「我提供哪些动作」。</summary>
public interface IPluginActionRegistry
{
    /// <summary>注册一个动作（右键菜单 / 径向菜单均可）</summary>
    void RegisterAction(PluginAction action);

    /// <summary>动态更新已注册动作的显示名称（右键菜单下次打开时生效）</summary>
    void UpdateActionName(string currentName, string newName);
}
