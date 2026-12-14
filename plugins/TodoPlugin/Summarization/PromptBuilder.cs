using System.Text;
using TodoPlugin.Mail;

namespace TodoPlugin.Summarization;

/// <summary>
/// 把「邮件日报提示词」压缩成适合单封邮件汇总的提示词。
/// 复杂规则（跨日跟踪、输出格式）由本插件代码负责，模型只做分类与总结。
/// </summary>
public static class PromptBuilder
{
    private const int MaxBodyChars = 7000;

    public static (string System, string User) Build(MailItem mail, SummarizeContext context)
    {
        var options = context.Options;

        var system = """
                     你是一名企业邮件日报助手。请把单封邮件整理成结构化 JSON，只输出 JSON 本身，不要解释、不要代码块。

                     JSON 字段：
                     category: 待办 | 会议 | FYI
                     focus: true | false（是否属于本人职责范围内的系统、技术或需求重点）
                     focusReason: focus=true 时写一句理由；false 时写 ""
                     needMe: 是 | 否 | 待确认
                     action: 需要做什么（含责任人和截止时间；无需动作时写「无需动作，知会即可」）
                     summary: 2-4 句中文详细总结，覆盖背景、关键事实（系统/模块/数据/人员）、当前状态、未决点
                     status: 未闭环 | 已闭环 | 已解决 | 待确认
                     statusNote: 状态补充（回复时间、修复承诺等；没有就写 ""）
                     oneLine: 一句话进展或待办要点（不超过 40 字）
                     todoTitle: 可执行的待办标题（不超过 30 字，动词开头）；不需要本人行动时写 ""
                     dueDate: 明确的截止日期 yyyy-MM-dd；没有就写 ""
                     tags: 0-3 个短标签数组，如 ["PLM", "BOM"]

                     分类规则：
                     - 待办：需要本人回复、审批、确认、提交材料、开通权限，或含明确截止时间；直接点名本人的请求优先。
                     - 会议：会议邀请、日程或时间变更、会议室、议程、纪要、时间协调。
                     - FYI：知会、抄送、通知、订阅、自动答复、系统告警、问题已解决、无需本人操作。
                     - 无法判断时归入「待办」，并在 statusNote 说明原因。

                     重点关注：主题或正文涉及本人职责、系统、模块，或属于 bug / 权限 / 接口 / 数据 / 审批 / 需求澄清等技术或需求问题时为 true。
                     状态：有本人回复且对方无后续新消息 → 已闭环；问题已明确解决 → 已解决；证据不足 → 待确认。
                     会议类：若正文含具体会议日期，dueDate 用该日期（yyyy-MM-dd）。
                     如果最新回复（尤其同事）明确说已修复 / 已解决 / 已处理，status=已解决、needMe=否、todoTitle 留空；只是回复但问题仍在，保持未闭环。
                     如果主题以 Re: / 回复: / 答复: 开头，说明是同一会话的跟进：不要把它当成一条新任务，默认不要生成新的 todoTitle；只有正文明确提出新的、需要本人执行的行动时才生成。否则视为原会话进展，保持原待办不变。
                     如果正文最新消息是在请求同事/他人（例如点名 Ming、Sherry 等，而收件人里没有本人），不要归为待办，归 FYI、needMe=否、todoTitle 留空；不要只因为标题里有 “pending your action” 就生成待办。
                     只有需要本人采取行动时才生成 todoTitle；FYI 的 todoTitle 留空。

                     硬性要求：
                     - 不要编造邮件里没有的事实、人员、数字或链接。
                     - 不要输出密码、令牌等敏感信息。
                     - 只输出一个 JSON 对象。
                     """;

        var builder = new StringBuilder();
        builder.AppendLine($"当前日期：{context.Now.ToLocalTime():yyyy-MM-dd HH:mm}");
        builder.AppendLine($"统计窗口：{context.WindowStart.ToLocalTime():yyyy-MM-dd HH:mm} 至 {context.Now.ToLocalTime():yyyy-MM-dd HH:mm}");

        if (!string.IsNullOrWhiteSpace(context.AccountName))
            builder.AppendLine($"本人账户名：{context.AccountName.Trim()}");

        if (!string.IsNullOrWhiteSpace(options.Role))
            builder.AppendLine($"本人职责：{options.Role.Trim()}");

        if (options.FocusKeywords.Count > 0)
            builder.AppendLine($"重点关注关键词：{string.Join(", ", options.FocusKeywords)}");

        if (context.SentSubjects.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("本人已发送主题（用于判断是否已回复；主题匹配且对方无更晚消息时可判已闭环）：");
            foreach (var subject in context.SentSubjects.Take(30))
                builder.AppendLine("- " + subject);
        }

        builder.AppendLine();
        if (mail.IsReply)
            builder.AppendLine("这是一封会话回复：不要单独新增待办；除非正文提出新的行动，否则只更新原会话状态。");

        builder.AppendLine("邮件如下：");
        builder.AppendLine($"主题：{mail.Subject}");
        builder.AppendLine($"发件人：{(mail.From.Length == 0 ? "未知" : mail.From)}");
        if (mail.To.Length > 0) builder.AppendLine($"收件人：{mail.To}");
        if (mail.Cc.Length > 0) builder.AppendLine($"抄送：{mail.Cc}");
        builder.AppendLine($"时间：{mail.DisplayDate}");
        if (mail.AttachmentCount > 0) builder.AppendLine($"附件数量：{mail.AttachmentCount}");
        builder.AppendLine();
        builder.AppendLine("正文：");

        var body = mail.Body.Length > MaxBodyChars
            ? mail.Body[..MaxBodyChars] + "\n…（正文已截断）"
            : mail.Body;

        builder.AppendLine(body.Length == 0 ? "（无正文）" : body);

        return (system, builder.ToString());
    }
}
