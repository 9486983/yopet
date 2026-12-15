using yopet.Sdk;

namespace TodoPlugin.Core;

/// <summary>
/// 待办设置页的唯一声明 —— 面向非技术用户，只保留 3 项。
/// 邮件文件夹不在这里配置：默认使用「文档/email_inbox」，需要时从待办清单的
/// 「更多 → 打开邮件文件夹」直接打开。单测会守住「可见字段不超过 5 个、没有密钥字段」。
/// </summary>
public static class TodoConfigSchema
{
    public static PluginConfigSection Create(Func<string, string> t) => new()
    {
        Key = "todo",
        Title = t("SectionTitle"),
        Emoji = "📋",
        Groups = new List<PluginConfigGroup>
        {
            new()
            {
                Title = t("GroupBasic"),
                Emoji = "📥",
                Description = t("GroupBasicDesc"),
                FieldKeys = new List<string>
                {
                    TodoKeys.AutoImport,
                    TodoKeys.Cron,
                    TodoKeys.DevopsEnabled,
                },
            },
            new()
            {
                Title = t("GroupContent"),
                Emoji = "🎯",
                Description = t("GroupContentDesc"),
                FieldKeys = new List<string> { TodoKeys.Role },
            },
        },
        Fields = new List<PluginConfigField>
        {
            new()
            {
                Key = TodoKeys.AutoImport,
                Label = t("AutoImportLabel"),
                Type = PluginConfigFieldType.Boolean,
                DefaultValue = "false",
                Description = t("AutoImportDesc"),
            },
            new()
            {
                Key = TodoKeys.Cron,
                Label = t("CronLabel"),
                Type = PluginConfigFieldType.CronExpression,
                DefaultValue = TodoOptions.DefaultCron,
                Description = t("CronDesc"),
                CronPresets = new List<PluginConfigOption>
                {
                    new() { Label = t("CronDaily0800"), Value = "0 8 * * *" },
                    new() { Label = t("CronDaily0900"), Value = "0 9 * * *" },
                    new() { Label = t("CronWeekday0830"), Value = "30 8 * * MON-FRI" },
                    new() { Label = t("CronInterval15"), Value = "*/15 * * * *" },
                    new() { Label = t("CronInterval30"), Value = "*/30 * * * *" },
                    new() { Label = t("CronInterval60"), Value = "0 * * * *" },
                    new() { Label = t("CronInterval120"), Value = "0 */2 * * *" },
                    new() { Label = t("CronInterval240"), Value = "0 */4 * * *" },
                },
            },
            new()
            {
                Key = TodoKeys.DevopsEnabled,
                Label = t("DevopsEnabledLabel"),
                Type = PluginConfigFieldType.Boolean,
                DefaultValue = "true",
                Description = t("DevopsEnabledDesc"),
            },
            new()
            {
                Key = TodoKeys.Role,
                Label = t("RoleLabel"),
                Type = PluginConfigFieldType.TextArea,
                TextAreaRows = 3,
                Description = t("RoleDesc"),
            },
        },
    };
}
