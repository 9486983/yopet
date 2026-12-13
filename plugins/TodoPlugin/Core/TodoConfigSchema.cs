using yopet.Sdk;

namespace TodoPlugin.Core;

/// <summary>
/// 待办设置页的唯一声明 —— 面向非技术用户，只保留 4 项。
/// 单测会守住「可见字段不超过 5 个、没有密钥字段」这两条产品原则。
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
                    TodoKeys.InboxDirectory,
                    TodoKeys.AutoImport,
                    TodoKeys.Cron,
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
                Key = TodoKeys.InboxDirectory,
                Label = t("InboxLabel"),
                Type = PluginConfigFieldType.FolderPath,
                Description = t("InboxDesc"),
            },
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
                },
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
