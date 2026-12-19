using Avalonia;
using Xunit;
using yopet.Views;

namespace yopet.Tests;

/// <summary>径向菜单纯几何布局回归：方向选择、贴边平移、包围盒与命中检测。</summary>
public class RadialMenuLayoutTests
{
    private const double StepRad = RadialMenuLayout.FanStepDeg * Math.PI / 180;

    private static double HalfSpan(int slots) => slots > 1 ? StepRad * (slots - 1) / 2 : 0;

    [Fact]
    public void Flips_to_left_when_right_side_has_no_room()
    {
        var work = new PixelRect(0, 0, 1920, 1080);

        var leftEdge = RadialMenuLayout.ComputePlacement(
            200, 500, work, scaling: 1, RadialMenuLayout.MinRadius,
            HalfSpan(5), StepRad, slotCount: 5, paged: false);
        Assert.Equal(0, leftEdge.BaseAngle);
        Assert.Equal(1, leftEdge.Facing);

        var rightEdge = RadialMenuLayout.ComputePlacement(
            1900, 500, work, scaling: 1, RadialMenuLayout.MinRadius,
            HalfSpan(5), StepRad, slotCount: 5, paged: false);
        Assert.Equal(Math.PI, rightEdge.BaseAngle, 6);
        Assert.Equal(-1, rightEdge.Facing);
    }

    [Fact]
    public void Corner_anchor_shifts_fan_inside_working_area()
    {
        var work = new PixelRect(0, 0, 1920, 1080);
        var placement = RadialMenuLayout.ComputePlacement(
            20, 20, work, scaling: 1, RadialMenuLayout.MinRadius,
            HalfSpan(3), StepRad, slotCount: 3, paged: false);

        var (minX, maxX, minY, maxY) = RadialMenuLayout.FanBounds(
            placement.BaseAngle, placement.Facing, RadialMenuLayout.MinRadius,
            HalfSpan(3), StepRad, slotCount: 3, paged: false);

        Assert.True(minX + placement.OffsetX >= placement.AllowMinX - 0.001);
        Assert.True(maxX + placement.OffsetX <= placement.AllowMaxX + 0.001);
        Assert.True(placement.OffsetX >= 0);
        Assert.True(placement.OffsetY >= 0);
    }

    [Fact]
    public void Null_working_area_falls_back_to_default_placement()
    {
        var placement = RadialMenuLayout.ComputePlacement(
            0, 0, null, scaling: 1, RadialMenuLayout.MinRadius,
            HalfSpan(2), StepRad, slotCount: 2, paged: false);

        Assert.Equal(RadialMenuLayout.Placement.Default, placement);
    }

    [Fact]
    public void Paged_fan_bounds_include_badges()
    {
        var unpaged = RadialMenuLayout.FanBounds(0, 1, 120, HalfSpan(5), StepRad, 5, paged: false);
        var paged = RadialMenuLayout.FanBounds(0, 1, 120, HalfSpan(5), StepRad, 5, paged: true);

        // 翻页圆点排在最外两端，纵向必然比不翻页的包围盒更向外扩
        Assert.True(paged.MinY < unpaged.MinY);
        Assert.True(paged.MaxY > unpaged.MaxY);
        Assert.True(paged.MinY <= -RadialMenuLayout.BadgeExtra);
    }

    [Fact]
    public void Ellipse_hit_test_reports_hits_and_misses()
    {
        Assert.Equal(0, RadialMenuLayout.HitTestEllipse(new Point(50, 16), 0, 0, 100, 32, 0, 0));

        Assert.True(RadialMenuLayout.HitTestEllipse(new Point(50, 16), 0, 0, 100, 32, 0, 0) >= 0);
        Assert.True(RadialMenuLayout.HitTestEllipse(new Point(95, 16), 0, 0, 100, 32, 0, 0) >= 0);
        Assert.Equal(-1, RadialMenuLayout.HitTestEllipse(new Point(200, 16), 0, 0, 100, 32, 0, 0));

        // 加上 pad 后边缘外一点也能命中
        Assert.Equal(-1, RadialMenuLayout.HitTestEllipse(new Point(102, 16), 0, 0, 100, 32, 0, 0));
        Assert.True(RadialMenuLayout.HitTestEllipse(new Point(102, 16), 0, 0, 100, 32, 0, 8) >= 0);
    }
}
