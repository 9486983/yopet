namespace yopet.Services.Scheduling;

/// <summary>
/// 轻量 cron 解析与「下一次触发时间」计算。
///
/// 支持的语法（覆盖项目实际用到的全部写法）：
///   - 5 字段 Unix：<c>分 时 日 月 周</c>（周：0-6，0=周日，7 也接受为周日）
///   - 6 字段 Quartz：<c>秒 分 时 日 月 周</c>（周：1-7，1=周日）
///   - 7 字段 Quartz：再加一位年份（少见，作为过滤器支持）
///   - 每个字段支持：<c>*</c> <c>?</c>（等价 *）、单值、<c>a-b</c> 范围、<c>/n</c> 步长、<c>a-b/n</c>、逗号列表
///   - 月/周支持英文缩写：JAN-DEC、SUN-SAT
///
/// 不支持的（Quartz 特有）：<c>L</c>、<c>W</c>、<c>#</c>。遇到会抛出带字段名的
/// <see cref="FormatException"/>，而不是静默算错时间——定时器静默失效是最难排查的故障。
///
/// 日/周语义遵循 Unix cron：两者都被限制时取「或」，只限制一个时按该字段判断。
/// 时间按本地墙钟解释（和原来 Quartz 使用本地时区的行为一致）。
/// </summary>
public sealed class CronSchedule
{
    /// <summary>最多向后找 5 年，超过认为永不触发（如 2 月 30 日）。</summary>
    private static readonly TimeSpan SearchHorizon = TimeSpan.FromDays(366 * 5);

    private readonly bool[] _seconds;
    private readonly bool[] _minutes;
    private readonly bool[] _hours;
    private readonly bool[] _daysOfMonth;   // 1-31
    private readonly bool[] _months;        // 1-12
    private readonly bool[] _daysOfWeek;    // 0-6（0=周日）
    private readonly bool[]? _years;        // 只有 7 字段表达式才有
    private readonly bool _dayOfMonthRestricted;
    private readonly bool _dayOfWeekRestricted;

    private CronSchedule(bool[] seconds, bool[] minutes, bool[] hours, bool[] daysOfMonth,
        bool[] months, bool[] daysOfWeek, bool[]? years,
        bool dayOfMonthRestricted, bool dayOfWeekRestricted)
    {
        _seconds = seconds;
        _minutes = minutes;
        _hours = hours;
        _daysOfMonth = daysOfMonth;
        _months = months;
        _daysOfWeek = daysOfWeek;
        _years = years;
        _dayOfMonthRestricted = dayOfMonthRestricted;
        _dayOfWeekRestricted = dayOfWeekRestricted;
    }

    public static CronSchedule Parse(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            throw new FormatException("cron 表达式为空");

        var fields = expression.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length is < 5 or > 7)
            throw new FormatException(
                $"cron 表达式字段数必须是 5-7，实际 {fields.Length}：\"{expression}\"（5=Unix，6/7=Quartz）");

        var isQuartz = fields.Length >= 6;
        var offset = isQuartz ? 1 : 0;   // Quartz 多一个秒字段

        var seconds = isQuartz ? ParseField(fields[0], 0, 59, "秒") : SingleZero();
        var minutes = ParseField(fields[offset], 0, 59, "分");
        var hours = ParseField(fields[offset + 1], 0, 23, "时");
        var dom = ParseField(fields[offset + 2], 1, 31, "日");
        var months = ParseField(fields[offset + 3], 1, 12, "月", MonthNames);
        var dowRaw = ParseField(fields[offset + 4],
            isQuartz ? 1 : 0, 7, "周",
            isQuartz ? DayNamesQuartz : DayNamesUnix);
        var dow = NormalizeDayOfWeek(dowRaw, isQuartz);
        var years = fields.Length == 7 ? ParseField(fields[6], 1970, 9999, "年") : null;

        return new CronSchedule(seconds, minutes, hours, dom, months, dow, years,
            dayOfMonthRestricted: fields[offset + 2] is not ("*" or "?"),
            dayOfWeekRestricted: fields[offset + 4] is not ("*" or "?"));
    }

    /// <summary>返回严格晚于 <paramref name="afterLocal"/> 的下一次触发时间；永不可能时返回 null。</summary>
    public DateTime? GetNextOccurrence(DateTime afterLocal)
    {
        var limit = afterLocal.Add(SearchHorizon);
        var t = new DateTime(afterLocal.Year, afterLocal.Month, afterLocal.Day,
            afterLocal.Hour, afterLocal.Minute, afterLocal.Second, DateTimeKind.Unspecified)
            .AddSeconds(1);

        while (t <= limit)
        {
            if (_years != null && (t.Year >= _years.Length || !_years[t.Year]))
            {
                // 年份不匹配：直接跳到下一年年初
                if (t.Year + 1 >= _years.Length) return null;
                t = new DateTime(t.Year + 1, 1, 1);
                continue;
            }

            if (!_months[t.Month])
            {
                t = new DateTime(t.Year, t.Month, 1).AddMonths(1);
                continue;
            }

            if (!DayMatches(t))
            {
                t = t.Date.AddDays(1);
                continue;
            }

            if (!_hours[t.Hour])
            {
                t = t.Date.AddHours(t.Hour + 1);
                continue;
            }

            if (!_minutes[t.Minute])
            {
                t = new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0).AddMinutes(1);
                continue;
            }

            if (!_seconds[t.Second])
            {
                t = t.AddSeconds(1);
                continue;
            }

            return t;
        }

        return null;
    }

    private bool DayMatches(DateTime t)
    {
        var byMonthDay = _daysOfMonth[t.Day];
        var byWeekDay = _daysOfWeek[(int)t.DayOfWeek];

        return (_dayOfMonthRestricted, _dayOfWeekRestricted) switch
        {
            (true, true) => byMonthDay || byWeekDay,   // Unix 语义：取「或」
            (true, false) => byMonthDay,
            (false, true) => byWeekDay,
            _ => true,
        };
    }

    // ── 字段解析 ──

    private static readonly Dictionary<string, int> MonthNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["JAN"] = 1, ["FEB"] = 2, ["MAR"] = 3, ["APR"] = 4, ["MAY"] = 5, ["JUN"] = 6,
        ["JUL"] = 7, ["AUG"] = 8, ["SEP"] = 9, ["OCT"] = 10, ["NOV"] = 11, ["DEC"] = 12,
    };

    /// <summary>Unix 周字段：0=周日 ... 6=周六。</summary>
    private static readonly Dictionary<string, int> DayNamesUnix = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SUN"] = 0, ["MON"] = 1, ["TUE"] = 2, ["WED"] = 3, ["THU"] = 4, ["FRI"] = 5, ["SAT"] = 6,
    };

    /// <summary>Quartz 周字段：1=周日 ... 7=周六。</summary>
    private static readonly Dictionary<string, int> DayNamesQuartz = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SUN"] = 1, ["MON"] = 2, ["TUE"] = 3, ["WED"] = 4, ["THU"] = 5, ["FRI"] = 6, ["SAT"] = 7,
    };

    private static bool[] SingleZero()
    {
        var result = new bool[60];
        result[0] = true;
        return result;
    }

    private static bool[] ParseField(string field, int min, int max, string name,
        Dictionary<string, int>? aliases = null)
    {
        if (string.IsNullOrEmpty(field))
            throw new FormatException($"cron「{name}」字段为空");

        var result = new bool[max + 1];

        foreach (var part in field.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var token = part.Trim();
            if (token.Length == 0)
                throw new FormatException($"cron「{name}」字段含空项：\"{field}\"");

            // 步长
            var step = 1;
            var slash = token.IndexOf('/');
            if (slash >= 0)
            {
                var stepText = token[(slash + 1)..];
                if (!int.TryParse(stepText, out step) || step <= 0)
                    throw new FormatException($"cron「{name}」字段步长非法：\"{part}\"");
                token = token[..slash];
                if (token.Length == 0) token = "*";
            }

            if (token is "*" or "?")
            {
                for (var v = min; v <= max; v += step) result[v] = true;
                continue;
            }

            // 范围
            var dash = token.IndexOf('-');
            if (dash > 0)
            {
                var from = ParseValue(token[..dash], min, max, name, aliases);
                var to = ParseValue(token[(dash + 1)..], min, max, name, aliases);
                if (from > to)
                    throw new FormatException($"cron「{name}」字段范围反了：\"{part}\"");
                for (var v = from; v <= to; v += step) result[v] = true;
                continue;
            }

            var single = ParseValue(token, min, max, name, aliases);
            if (slash >= 0)
            {
                // "5/10" = 从 5 开始按步长递增到上限
                for (var v = single; v <= max; v += step) result[v] = true;
            }
            else
            {
                result[single] = true;
            }
        }

        return result;
    }

    private static int ParseValue(string text, int min, int max, string name,
        Dictionary<string, int>? aliases)
    {
        if (aliases != null && aliases.TryGetValue(text, out var aliasValue))
            return aliasValue;

        if (!int.TryParse(text, out var value))
            throw new FormatException($"cron「{name}」字段无法识别：\"{text}\"（不支持 L / W / # 语法）");

        if (value < min || value > max)
            throw new FormatException($"cron「{name}」字段超范围（{min}-{max}）：\"{text}\"");

        return value;
    }

    /// <summary>把周字段统一成 0-6（0=周日）：Quartz 用 1-7（1=周日），Unix 用 0-7（0/7=周日）。</summary>
    private static bool[] NormalizeDayOfWeek(bool[] raw, bool isQuartz)
    {
        var result = new bool[7];
        for (var v = 0; v < raw.Length; v++)
        {
            if (!raw[v]) continue;

            if (isQuartz)
            {
                if (v is < 1 or > 7) continue;
                result[(v - 1) % 7] = true;
            }
            else
            {
                if (v > 7) continue;
                result[v % 7] = true;
            }
        }
        return result;
    }
}
