using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace TodoPlugin.Mail;

/// <summary>
/// 轻量 EML 解析器：只关心日报需要的主题 / 发件人 / 时间 / 正文 / 附件数量。
/// 支持 multipart、base64、quoted-printable 和常见字符集（UTF-8 / GBK / GB2312）。
/// 复杂格式解析失败时返回空正文而不是抛异常，保证一封坏邮件不会拖垮整份日报。
/// </summary>
public static class EmlReader
{
    private static readonly Regex EncodedWord = new(
        @"=\?(?<charset>[^?]+)\?(?<encoding>[BbQq])\?(?<text>[^?]*)\?=",
        RegexOptions.Compiled);

    private static readonly Regex OutlookLink = new(
        @"https?://outlook\.(?:cloud\.microsoft|office\.com|office365\.com|live\.com)/mail/[^\s""'<>)\]]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ScriptOrStyle = new(
        @"<(script|style)[^>]*>.*?</\1>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex HtmlTag = new(@"<[^>]+>", RegexOptions.Compiled);

    private static readonly Regex HtmlBreak = new(
        @"<br\s*/?>|</(?:p|div|tr|li|h[1-6]|table)\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static EmlReader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static MailItem Read(string path) => Read(File.ReadAllBytes(path), path);

    public static MailItem Read(byte[] bytes, string path)
    {
        var entity = ParseEntity(bytes);

        var subject = DecodeHeader(Header(entity, "subject")).Trim();
        if (subject.Length == 0) subject = Path.GetFileNameWithoutExtension(path);

        var from = DecodeHeader(Header(entity, "from")).Trim();
        var to = DecodeHeader(Header(entity, "to")).Trim();
        var cc = DecodeHeader(Header(entity, "cc")).Trim();
        var date = ParseDate(Header(entity, "date"));

        var rawBody = entity.Plain ?? HtmlToText(entity.Html ?? "");
        var body = CleanBody(rawBody);
        var url = FindOutlookLink(entity.Plain) ?? FindOutlookLink(entity.Html);

        return new MailItem
        {
            Id = MailItem.CreateId(Header(entity, "message-id"), subject, from, date),
            Subject = subject,
            From = from,
            To = to,
            Cc = cc,
            Date = date,
            Body = body,
            SourcePath = path,
            Url = url,
            AttachmentCount = entity.Attachments,
        };
    }

    private sealed class Entity
    {
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? Plain { get; set; }
        public string? Html { get; set; }
        public int Attachments { get; set; }
    }

    private static Entity ParseEntity(byte[] content)
    {
        var (headerBytes, bodyBytes) = SplitHeaderBody(content);
        var headers = ParseHeaders(Encoding.Latin1.GetString(headerBytes));

        var entity = new Entity();
        foreach (var (key, value) in headers)
            entity.Headers[key] = value;

        var (mediaType, parameters) = ParseParameters(Header(entity, "content-type"));
        mediaType = string.IsNullOrWhiteSpace(mediaType) ? "text/plain" : mediaType.Trim().ToLowerInvariant();

        if (mediaType.StartsWith("multipart/", StringComparison.Ordinal))
        {
            var boundary = parameters.GetValueOrDefault("boundary");
            if (!string.IsNullOrWhiteSpace(boundary))
            {
                foreach (var part in SplitMultipart(bodyBytes, boundary))
                {
                    var child = ParseEntity(part);
                    entity.Plain ??= child.Plain;
                    entity.Html ??= child.Html;
                    entity.Attachments += child.Attachments;
                }
            }

            return entity;
        }

        var decoded = DecodeTransfer(bodyBytes, Header(entity, "content-transfer-encoding"));
        var text = DecodeCharset(decoded, parameters.GetValueOrDefault("charset"));

        var (_, dispositionParameters) = ParseParameters(Header(entity, "content-disposition"));
        var disposition = Header(entity, "content-disposition") ?? "";
        var fileName = dispositionParameters.GetValueOrDefault("filename")
                       ?? parameters.GetValueOrDefault("name");

        if (disposition.Contains("attachment", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(fileName))
        {
            entity.Attachments++;
            return entity;
        }

        if (mediaType == "text/plain")
            entity.Plain = text;
        else if (mediaType == "text/html")
            entity.Html = text;

        return entity;
    }

    private static (byte[] Headers, byte[] Body) SplitHeaderBody(byte[] content)
    {
        for (var i = 0; i < content.Length - 1; i++)
        {
            if (content[i] == '\r' && content[i + 1] == '\n'
                && i + 3 < content.Length && content[i + 2] == '\r' && content[i + 3] == '\n')
            {
                return (content[..i], content[(i + 4)..]);
            }

            if (content[i] == '\n' && i + 1 < content.Length && content[i + 1] == '\n')
                return (content[..i], content[(i + 2)..]);
        }

        return (content, Array.Empty<byte>());
    }

    private static Dictionary<string, string> ParseHeaders(string text)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var currentKey = "";
        var currentValue = new StringBuilder();

        void Flush()
        {
            if (currentKey.Length > 0 && !headers.ContainsKey(currentKey))
                headers[currentKey] = currentValue.ToString().Trim();
            currentKey = "";
            currentValue.Clear();
        }

        foreach (var rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (rawLine.Length == 0)
            {
                Flush();
                break;
            }

            if ((rawLine[0] == ' ' || rawLine[0] == '\t') && currentKey.Length > 0)
            {
                currentValue.Append(' ').Append(rawLine.Trim());
                continue;
            }

            Flush();
            var colon = rawLine.IndexOf(':');
            if (colon <= 0) continue;

            currentKey = rawLine[..colon].Trim();
            currentValue.Append(rawLine[(colon + 1)..].Trim());
        }

        Flush();
        return headers;
    }

    private static string? Header(Entity entity, string key) =>
        entity.Headers.TryGetValue(key, out var value) ? value : null;

    private static (string MediaType, Dictionary<string, string> Parameters) ParseParameters(string? value)
    {
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(value)) return ("", parameters);

        var parts = value.Split(';');
        var mediaType = parts[0].Trim();

        for (var i = 1; i < parts.Length; i++)
        {
            var part = parts[i].Trim();
            var equals = part.IndexOf('=');
            if (equals <= 0) continue;

            var key = part[..equals].Trim();
            var raw = part[(equals + 1)..].Trim().Trim('"');
            parameters[key] = raw;
        }

        return (mediaType, parameters);
    }

    private static IEnumerable<byte[]> SplitMultipart(byte[] body, string boundary)
    {
        var marker = "--" + boundary.Trim().Trim('"');
        var text = Encoding.Latin1.GetString(body);
        var segments = text.Split(marker, StringSplitOptions.None);

        for (var i = 1; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.StartsWith("--", StringComparison.Ordinal)) break;

            if (segment.StartsWith("\r\n", StringComparison.Ordinal)) segment = segment[2..];
            else if (segment.StartsWith("\n", StringComparison.Ordinal)) segment = segment[1..];

            segment = segment.TrimEnd('\r', '\n');
            if (segment.Length == 0) continue;

            yield return Encoding.Latin1.GetBytes(segment);
        }
    }

    private static byte[] DecodeTransfer(byte[] body, string? transferEncoding)
    {
        var encoding = (transferEncoding ?? "").Trim().ToLowerInvariant();

        if (encoding.Contains("base64", StringComparison.Ordinal))
        {
            var text = Encoding.Latin1.GetString(body);
            var filtered = new string(text.Where(c => char.IsLetterOrDigit(c) || c is '+' or '/' or '=').ToArray());
            if (filtered.Length == 0) return Array.Empty<byte>();

            var padded = filtered.Length % 4 == 0 ? filtered : filtered.PadRight(filtered.Length + (4 - filtered.Length % 4), '=');
            try
            {
                return Convert.FromBase64String(padded);
            }
            catch (FormatException)
            {
                return Array.Empty<byte>();
            }
        }

        if (encoding.Contains("quoted-printable", StringComparison.Ordinal))
            return DecodeQuotedPrintable(body);

        return body;
    }

    private static byte[] DecodeQuotedPrintable(byte[] input)
    {
        var output = new List<byte>(input.Length);

        for (var i = 0; i < input.Length; i++)
        {
            var current = input[i];
            if (current != '=' || i + 1 >= input.Length)
            {
                output.Add(current);
                continue;
            }

            if (i + 2 < input.Length && IsHex(input[i + 1]) && IsHex(input[i + 2]))
            {
                output.Add((byte)((HexValue(input[i + 1]) << 4) | HexValue(input[i + 2])));
                i += 2;
                continue;
            }

            if (input[i + 1] == '\n')
            {
                i += 1;
                continue;
            }

            if (input[i + 1] == '\r')
            {
                i += i + 2 < input.Length && input[i + 2] == '\n' ? 2 : 1;
                continue;
            }

            output.Add(current);
        }

        return output.ToArray();
    }

    private static bool IsHex(byte value) =>
        value is >= (byte)'0' and <= (byte)'9'
        or >= (byte)'a' and <= (byte)'f'
        or >= (byte)'A' and <= (byte)'F';

    private static int HexValue(byte value) => value switch
    {
        >= (byte)'0' and <= (byte)'9' => value - '0',
        >= (byte)'a' and <= (byte)'f' => value - 'a' + 10,
        _ => value - 'A' + 10,
    };

    private static string DecodeCharset(byte[] bytes, string? charset)
    {
        if (bytes.Length == 0) return "";

        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                return Encoding.GetEncoding(charset.Trim().Trim('"')).GetString(bytes);
            }
            catch (ArgumentException)
            {
                // 未知字符集，退回 UTF-8
            }
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>解码 RFC 2047 编码的邮件头（= ? charset ? B/Q ? text ? =）。</summary>
    public static string DecodeHeader(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";

        // 相邻编码词之间的折行空白应当直接丢掉
        var normalized = Regex.Replace(value, @"\?=\s+=\?", "?==?");

        return EncodedWord.Replace(normalized, match =>
        {
            var charset = match.Groups["charset"].Value;
            var encoding = match.Groups["encoding"].Value.ToUpperInvariant();
            var text = match.Groups["text"].Value;

            byte[] bytes;
            if (encoding == "B")
            {
                try
                {
                    bytes = Convert.FromBase64String(text);
                }
                catch (FormatException)
                {
                    return match.Value;
                }
            }
            else
            {
                bytes = DecodeQuotedPrintable(Encoding.Latin1.GetBytes(text.Replace('_', ' ')));
            }

            return DecodeCharset(bytes, charset);
        });
    }

    private static DateTimeOffset? ParseDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var value = raw.Trim();
        if (TryParseDate(value, out var date)) return date;

        // 有些邮件把星期写成中文或与日期不一致，去掉逗号前的星期再试一次
        var comma = value.IndexOf(',');
        if (comma >= 0 && TryParseDate(value[(comma + 1)..].Trim(), out date)) return date;

        return null;
    }

    private static bool TryParseDate(string value, out DateTimeOffset date) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal,
            out date);

    private static string HtmlToText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";

        var text = ScriptOrStyle.Replace(html, " ");
        text = HtmlBreak.Replace(text, "\n");
        text = HtmlTag.Replace(text, "");
        text = WebUtility.HtmlDecode(text);
        return text;
    }

    private static string? FindOutlookLink(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var match = OutlookLink.Match(text);
        return match.Success ? match.Value.TrimEnd('.', ',', ';') : null;
    }

    private static string CleanBody(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";

        var text = body.Replace("\r\n", "\n").Replace('\r', '\n');
        text = Regex.Replace(text, @"[ \t]+\n", "\n");
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        return text.Trim();
    }
}
