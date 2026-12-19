using yopet.Core.Models;

namespace yopet.Services.Configuration;

/// <summary>
/// 配置迁移链 —— 负责把旧版本的 <see cref="AppConfig"/> 升到
/// <see cref="AppConfig.CurrentSchemaVersion"/>。
///
/// 约定：
///   - 每一步只处理「一个版本跨度」，按顺序执行，方便回溯与测试；
///   - 迁移必须是幂等的：重复执行不改变结果；
///   - 新增字段放在 <see cref="AppConfig"/> 的默认值上即可，只有「改语义/改键名/搬家」才需要写迁移。
///
/// 目前是 v1（首个带版本号的 schema），链为空 —— 但契约先立起来，
/// 否则下一次动数据结构时只能让用户重配。
/// </summary>
public static class ConfigMigrations
{
    public static bool Apply(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var from = config.SchemaVersion;
        if (from >= AppConfig.CurrentSchemaVersion) return false;

        // v0 → v1：早期配置文件没有版本号，插件键是扁平的，语义不变，仅补齐版本
        if (from < 1)
            config.SchemaVersion = 1;

        // 后续版本在这里追加：if (config.SchemaVersion < 2) { ...; config.SchemaVersion = 2; }

        config.SchemaVersion = AppConfig.CurrentSchemaVersion;
        return config.SchemaVersion != from;
    }
}
