using yopet.Services.Scheduling;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// cron 解析与「下一次触发时间」的回归测试。
///
/// 这些断言是换掉 Quartz.NET 之后唯一的正确性护栏：
/// 算错下一次触发时间的症状是「提醒偶尔不响」，界面上看不出来。
/// </summary>
public class CronScheduleTests
{
    private static readonly DateTime Sunday = new(2026, 12, 13, 13, 0, 0, DateTimeKind.Unspecified);

    private static DateTime Next(string cron, DateTime from)
    {
        var next = CronSchedule.Parse(cron).GetNextOccurrence(from);
        Assert.NotNull(next);
        return next!.Value;
    }

    [Fact]
    public void Every_ten_minutes()
    {
        var from = new DateTime(2026, 12, 13, 10, 3, 20, DateTimeKind.Unspecified);
        Assert.Equal(new DateTime(2026, 12, 13, 10, 10, 0), Next("*/10 * * * *", from));
    }

    [Fact]
    public void Daily_at_nine_rolls_to_next_day()
    {
        Assert.Equal(new DateTime(2026, 12, 14, 9, 0, 0), Next("0 9 * * *", Sunday));
    }

    [Fact]
    public void Daily_at_nine_same_day_when_not_passed()
    {
        var from = new DateTime(2026, 12, 13, 8, 0, 0, DateTimeKind.Unspecified);
        Assert.Equal(new DateTime(2026, 12, 13, 9, 0, 0), Next("0 9 * * *", from));
    }

    [Fact]
    public void Unix_day_of_week_one_is_monday()
    {
        // 2026-12-13 是周日；下一个「周一 9 点」应为 12-14
        Assert.Equal(DayOfWeek.Monday, Next("0 9 * * 1", Sunday).DayOfWeek);
        Assert.Equal(new DateTime(2026, 12, 14, 9, 0, 0), Next("0 9 * * 1", Sunday));
    }

    [Fact]
    public void Quartz_six_fields_with_question_mark_and_range()
    {
        // 周五 10:00 之后，下一个工作日 9 点 = 周一
        var friday = new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Unspecified);
        var next = Next("0 0 9 ? * MON-FRI", friday);
        Assert.Equal(new DateTime(2026, 12, 21, 9, 0, 0), next);
    }

    [Fact]
    public void Quartz_seconds_step()
    {
        var from = new DateTime(2026, 12, 13, 10, 0, 5, DateTimeKind.Unspecified);
        Assert.Equal(new DateTime(2026, 12, 13, 10, 0, 30), Next("0/30 * * * * ?", from));
    }

    [Fact]
    public void Day_of_month_only()
    {
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0), Next("0 0 1 * *", Sunday));
    }

    [Fact]
    public void Day_of_month_or_day_of_week()
    {
        // 13 号或周五：从周日 13 号起，13 号当天已经过了 0 点，下一次是周五 12-18
        Assert.Equal(new DateTime(2026, 12, 18, 0, 0, 0), Next("0 0 13 * 5", Sunday));
    }

    [Fact]
    public void Monthly_at_month_end_skips_short_months()
    {
        // 每月 31 日 23:00
        Assert.Equal(new DateTime(2026, 12, 31, 23, 0, 0), Next("0 23 31 * *", Sunday));
        var afterDecember = new DateTime(2026, 12, 31, 23, 30, 0, DateTimeKind.Unspecified);
        Assert.Equal(new DateTime(2027, 1, 31, 23, 0, 0), Next("0 23 31 * *", afterDecember));
    }

    [Fact]
    public void Impossible_date_returns_null()
    {
        Assert.Null(CronSchedule.Parse("0 0 30 2 *").GetNextOccurrence(Sunday));
    }

    [Fact]
    public void Unsupported_quartz_token_throws_instead_of_silently_wrong()
    {
        Assert.Throws<FormatException>(() => CronSchedule.Parse("0 0 9 * * L"));
        Assert.Throws<FormatException>(() => CronSchedule.Parse("0 0 9 ? * 6#3"));
    }

    [Fact]
    public void Out_of_range_value_throws()
    {
        Assert.Throws<FormatException>(() => CronSchedule.Parse("0 25 * * *"));
        Assert.Throws<FormatException>(() => CronSchedule.Parse("0 0 32 * *"));
    }

    [Fact]
    public void Wrong_field_count_throws()
    {
        Assert.Throws<FormatException>(() => CronSchedule.Parse("0 9 * *"));
        Assert.Throws<FormatException>(() => CronSchedule.Parse("0 0 9 * * ? 2026 1"));
    }
}
