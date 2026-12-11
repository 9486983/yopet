namespace DeepSeekPlugin.Providers;

/// <summary>额度健康度 —— 看板用它决定进度条与状态点的颜色。</summary>
public enum QuotaHealth
{
    Unknown,
    Ok,
    Warning,
    Critical,
}

/// <summary>一个用量窗口（滚动 / 每周 / 每月）。</summary>
/// <param name="Label">已本地化的窗口名</param>
/// <param name="PercentUsed">已用百分比（0–100）</param>
/// <param name="ResetText">重置时间文案，未知时为空串</param>
public sealed record QuotaMetric(string Label, double PercentUsed, string ResetText);

/// <summary>
/// 一次查询得到的额度快照。
/// 字符串字段供气泡 / 明细列表使用，结构化字段供看板渲染，二者来自同一次查询。
/// </summary>
public sealed record QuotaSnapshot(
    string Service,
    string Emoji,
    string Summary,
    string Status,
    string Usage,
    string Reset,
    QuotaHealth Health,
    string PrimaryValue,
    string PrimaryLabel,
    double? PrimaryPercent,
    IReadOnlyList<QuotaMetric> Metrics);

/// <summary>查询结果：要么有快照，要么有错误；两者都为空表示"该来源未配置"。</summary>
public sealed record QuotaQueryResult(QuotaSnapshot? Snapshot, string? Error)
{
    /// <summary>未配置 —— 跳过，不提示。</summary>
    public static QuotaQueryResult Empty { get; } = new(null, null);

    /// <summary>查询成功。</summary>
    public static QuotaQueryResult Ok(QuotaSnapshot snapshot) => new(snapshot, null);

    /// <summary>查询失败。</summary>
    public static QuotaQueryResult Fail(string error) => new(null, error);

    /// <summary>是否什么都没查（未配置来源）。</summary>
    public bool IsEmpty => Snapshot == null && Error == null;
}

/// <summary>看板卡片数据 —— 由插件把来源结果整理成 UI 可直接消费的形状。</summary>
public sealed record QuotaCardData(
    string Service,
    string Emoji,
    string Status,
    QuotaHealth Health,
    string PrimaryValue,
    string PrimaryLabel,
    double? PrimaryPercent,
    IReadOnlyList<QuotaMetric> Metrics,
    string ResetText,
    string? Error);
