namespace TodoPlugin.Outlook;

/// <summary>Outlook Web 列表中的一行（一个会话）。</summary>
public sealed record OutlookRow(string ConvId, string Aria, string Text);
