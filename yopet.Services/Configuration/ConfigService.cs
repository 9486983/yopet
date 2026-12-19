using yopet.Services.DependencyInjection;
using System.Text.Json;
using System.Text.Json.Serialization;
using yopet.Core.Interfaces;
using yopet.Core.Models;

namespace yopet.Services.Configuration;

/// <summary>
/// 配置服务 —— JSON 持久化。
///
/// 性能与安全约束：
///   - 序列化走源生成（<see cref="ConfigJsonContext"/>），无反射、无运行时元数据构建；
///   - 写入是原子的：先写 <c>config.json.tmp</c>，再 <c>File.Move(overwrite)</c> 替换，
///     进程被杀也不会留下半截 JSON；
///   - 插件逐键写入（<see cref="SetPluginValue"/>）会合并成一次落盘（250ms 窗口），
///     避免「改一个键 = 全量序列化 + 一次磁盘写」；
///   - <see cref="Save"/> 仍然同步立即落盘，供设置页/宿主显式保存使用；
///   - 插件值读写与序列化共用一把锁，插件热重载在后台线程初始化期间也能安全读写。
/// </summary>
[AutoRegister]
public sealed class ConfigService : IConfigService, IDisposable
{
    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "yopet");

    private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");

    /// <summary>合并写入的等待窗口（毫秒）。</summary>
    private const int FlushDelayMs = 250;

    private readonly Lock _gate = new();
    private readonly Timer _flushTimer;
    private bool _dirty;

    public AppConfig Config { get; private set; }

    public ConfigService()
    {
        Config = Load();
        _flushTimer = new Timer(_ => FlushIfDirty(), null, Timeout.Infinite, Timeout.Infinite);
    }

    private static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.AppConfig);
                if (cfg != null)
                {
                    // 旧结构就地升级：不迁移就会在下次写盘时丢掉不认识的字段
                    if (cfg.SchemaVersion < AppConfig.CurrentSchemaVersion)
                    {
                        ConfigMigrations.Apply(cfg);
                        // 迁移后的内容在本次启动的第一次保存时落盘（不额外写一次盘）
                    }
                    return cfg;
                }
            }
        }
        catch { }
        return new AppConfig();
    }

    /// <summary>立即同步落盘（设置页保存、宿主改变全局设置时使用）。</summary>
    public void Save()
    {
        lock (_gate)
        {
            WriteNow();
            _dirty = false;
        }
    }

    /// <summary>标记为脏，在当前时间窗口结束时统一落盘。</summary>
    private void MarkDirty()
    {
        _dirty = true;
        _flushTimer.Change(FlushDelayMs, Timeout.Infinite);
    }

    private void FlushIfDirty()
    {
        lock (_gate)
        {
            if (!_dirty) return;
            WriteNow();
            _dirty = false;
        }
    }

    private void WriteNow()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var json = JsonSerializer.Serialize(Config, ConfigJsonContext.Default.AppConfig);

            // 原子替换：临时文件写完再 rename，避免半截文件
            var tmpPath = ConfigPath + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, ConfigPath, overwrite: true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"保存配置失败: {ex.Message}");
        }
    }

    // 插件值的读写与落盘共用 _gate：热重载时插件在后台线程初始化并读写配置，UI 线程同时可能读取，
    // Dictionary 并发读写会抛异常/读坏数据。

    public string? GetPluginValue(string key)
    {
        lock (_gate)
            return Config.PluginValues.TryGetValue(key, out var val) ? val : null;
    }

    public void SetPluginValue(string key, string value)
    {
        lock (_gate)
        {
            Config.PluginValues[key] = value;
            MarkDirty();
        }
    }

    public void SetPluginValuesBatch(IEnumerable<KeyValuePair<string, string?>> values)
    {
        lock (_gate)
        {
            foreach (var (key, value) in values)
            {
                if (value != null)
                    Config.PluginValues[key] = value;
                else
                    Config.PluginValues.Remove(key);
            }
            MarkDirty();
        }
    }

    public void Dispose()
    {
        _flushTimer.Dispose();
        FlushIfDirty();
    }
}

/// <summary>配置模型的源生成序列化上下文（避免反射序列化的启动与运行开销）。</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppConfig))]
internal sealed partial class ConfigJsonContext : JsonSerializerContext
{
}
