using yopet.Sdk;

namespace DeepSeekPlugin.Providers;

/// <summary>
/// 一个可查询的额度来源。
///
/// 扩展方式：在 Providers 目录新增一个实现类（构造函数接收 <see cref="QuotaProviderContext"/>），
/// 插件启动时会自动发现并加载 —— 不需要改动插件主体、菜单或聚合逻辑。
/// </summary>
public interface IQuotaProvider
{
    /// <summary>稳定标识：用于本地化 key 前缀（如 <c>OpenCodeGo_Short</c>）与配置键命名空间。</summary>
    string Id { get; }

    /// <summary>展示顺序，数值越小越靠前。</summary>
    int Order { get; }

    /// <summary>展示名（已本地化）。</summary>
    string DisplayName { get; }

    /// <summary>展示图标。</summary>
    string Emoji { get; }

    /// <summary>配置分组下的一行说明（显示在分组标题下方）。</summary>
    string GroupDescription { get; }

    /// <summary>该来源自己的配置项，由插件合并进统一配置面板。</summary>
    IReadOnlyList<PluginConfigField> ConfigFields { get; }

    /// <summary>查询一次额度；未配置时返回 <see cref="QuotaQueryResult.Empty"/>。</summary>
    Task<QuotaQueryResult> QueryAsync(CancellationToken cancellationToken);
}
