namespace DeepSeekPlugin.Providers;

/// <summary>一次查询得到的额度快照 —— 气泡摘要与明细列表共用同一份数据。</summary>
/// <param name="Service">服务名（已本地化）</param>
/// <param name="Summary">单行摘要，用于宠物气泡</param>
/// <param name="Status">状态文案（正常 / 不可用 / 受限）</param>
/// <param name="Usage">明细用量文案</param>
/// <param name="Reset">最近一次重置时间，未知时为 "—"</param>
public sealed record QuotaSnapshot(
    string Service,
    string Summary,
    string Status,
    string Usage,
    string Reset);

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
