namespace yopet.Sdk;

/// <summary>插件配置的读写与声明式表单注册。</summary>
public interface IPluginConfigHost
{
    /// <summary>注册插件配置定义（初始化时调用）</summary>
    void RegisterConfig(PluginConfigSection config, string? pluginName = null);

    /// <summary>打开插件配置弹窗（由插件在右键菜单回调中调用）</summary>
    void ShowConfigDialog(string sectionTitle);

    /// <summary>当用户修改并保存插件配置后触发，参数为变更的配置键名</summary>
    event EventHandler<string>? ConfigValueChanged;

    /// <summary>获取插件配置值（保存在主程序配置中）</summary>
    string? GetConfig(string key);

    /// <summary>写入插件配置值（合并落盘）</summary>
    void SetConfig(string key, string value);

    /// <summary>批量保存配置值，并触发 <see cref="ConfigValueChanged"/> 通知相关插件</summary>
    void SaveConfigValues(IReadOnlyDictionary<string, string?> values);
}
