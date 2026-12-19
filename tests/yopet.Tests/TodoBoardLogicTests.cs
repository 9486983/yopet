using Xunit;
using TodoPlugin.Core;
using TodoPlugin.Views;

namespace yopet.Tests;

public class TodoBoardLogicTests
{
    private static TodoRowData Row(string id, bool done, string created, string priority = "normal") =>
        new(id, "title-" + id, "meta", done, "", created, created, priority);

    [Fact]
    public void Status_filter_matches_all_done_and_active()
    {
        var active = Row("1", false, "2026-12-19");
        var done = Row("2", true, "2026-12-19");

        Assert.True(TodoBoardLogic.MatchesStatus(active, "all"));
        Assert.True(TodoBoardLogic.MatchesStatus(active, "active"));
        Assert.False(TodoBoardLogic.MatchesStatus(active, "done"));
        Assert.True(TodoBoardLogic.MatchesStatus(done, "done"));
        Assert.False(TodoBoardLogic.MatchesStatus(done, "active"));
    }

    [Fact]
    public void Date_filter_ignores_selection_when_null()
    {
        var item = Row("1", false, "2026-12-18");

        Assert.True(TodoBoardLogic.MatchesDate(item, null));
        Assert.True(TodoBoardLogic.MatchesDate(item, "2026-12-18"));
        Assert.False(TodoBoardLogic.MatchesDate(item, "2026-12-19"));
    }

    [Fact]
    public void Health_is_red_for_high_priority_open_green_when_all_done_yellow_otherwise()
    {
        var day = "2026-12-19";
        var all = new[]
        {
            Row("a", false, day, TodoPriority.High),
            Row("b", true, day),
        };
        Assert.Equal(TodoDateHealth.Red, TodoBoardLogic.HealthFor(all, day));

        var allDone = new[] { Row("a", true, day) };
        Assert.Equal(TodoDateHealth.Green, TodoBoardLogic.HealthFor(allDone, day));

        var mixed = new[] { Row("a", false, day), Row("b", true, day) };
        Assert.Equal(TodoDateHealth.Yellow, TodoBoardLogic.HealthFor(mixed, day));

        Assert.Null(TodoBoardLogic.HealthFor(all, null));
        Assert.Null(TodoBoardLogic.HealthFor(all, "2026-01-01"));
    }

    [Fact]
    public void Date_formatting_and_alpha_blending()
    {
        Assert.Equal("12-19", TodoBoardLogic.FormatDate("2026-12-19"));
        Assert.Equal("bad", TodoBoardLogic.FormatDate("bad"));

        var color = TodoBoardLogic.HealthColor(TodoDateHealth.Green);
        Assert.Equal((byte)40, TodoBoardLogic.WithAlpha(color, 40).A);
        Assert.Equal(color.R, TodoBoardLogic.WithAlpha(color, 40).R);
    }
}
