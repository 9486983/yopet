using System.Net;
using System.Text.RegularExpressions;

namespace TodoPlugin.Core;

/// <summary>
/// 把 Azure DevOps 富文本字段（描述、重现步骤、评论等）里的 HTML 转成可读纯文本。
/// 不引入第三方 HTML 解析器，只做工作项字段需要的保结构与去标签。
/// </summary>
public static class HtmlText
{
    private static readonly Regex ScriptOrStyle = new(
        @"<(script|style)[^>]*>.*?</\1>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex MentionLink = new(
        @"<a[^>]*data-vss-mention[^>]*>(.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex BreakTags = new(
        @"<\s*(br|/p|/div|/li|/tr|/h[1-6])\b[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ListItemOpen = new(
        @"<\s*li\b[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Tag = new(@"<[^>]+>", RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex Spaces = new(@"[ \t\f\v\u00A0]+", RegexOptions.Compiled);

    private static readonly Regex ManyNewlines = new(@"\n{3,}", RegexOptions.Compiled);

    public static string Clean(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";

        var text = html;

        // 已经是纯文本：不含标签时只做实体解码和空白归一
        if (text.IndexOf('<') >= 0)
        {
            text = ScriptOrStyle.Replace(text, " ");
            text = MentionLink.Replace(text, "$1");
            text = BreakTags.Replace(text, "\n");
            text = ListItemOpen.Replace(text, "\n• ");
            text = Tag.Replace(text, " ");
        }

        text = WebUtility.HtmlDecode(text);
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        text = Spaces.Replace(text, " ");

        var lines = text
            .Split('\n')
            .Select(line => line.Trim())
            .ToArray();

        text = string.Join("\n", lines);
        text = ManyNewlines.Replace(text, "\n\n");
        return text.Trim();
    }

    /// <summary>单行摘要：把换行折叠成空格，超长截断。</summary>
    public static string OneLine(string? text, int max = 120)
    {
        var value = string.Join(" ", Clean(text).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries));
        value = Regex.Replace(value, @"\s+", " ").Trim();
        if (max <= 0 || value.Length <= max) return value;
        return value[..max].TrimEnd() + "…";
    }
}
