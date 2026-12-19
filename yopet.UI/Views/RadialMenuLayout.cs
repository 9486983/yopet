using Avalonia;

namespace yopet.Views;

/// <summary>
/// 径向菜单纯几何布局 —— 扇形尺寸、方向选择、贴边平移、包围盒与椭圆命中检测。
/// 不依赖任何控件/窗口实例，便于单测与后续跨平台（不同 DPI / 窗口系统）复用。
/// </summary>
public static class RadialMenuLayout
{
    public const double ItemWidth = 88;
    public const double ItemHeight = 32;
    public const double MaxExpandedWidth = 320; // 悬停拉宽上限（屏幕空间足够时）
    public const int PageSize = 5;              // 每页最多展示的选项数
    public const double FanStepDeg = 22;        // 相邻选项的夹角
    public const double MinRadius = 120;
    public const double EdgePad = 12;
    public const double BadgeSize = ItemHeight;  // 翻页提示圆点直径与选项高度一致
    public const double BadgeExtra = 16;         // 翻页圆点比选项更向外偏一点，避免和末尾胶囊重叠

    /// <summary>扇形方向与平移结果（相对宠物中心 DIP）。</summary>
    public readonly record struct Placement(
        double BaseAngle,
        double Facing,
        double AllowMinX,
        double AllowMaxX,
        double OffsetX,
        double OffsetY)
    {
        public static Placement Default { get; } =
            new(0, 1, double.NegativeInfinity, double.PositiveInfinity, 0, 0);
    }

    /// <summary>
    /// 根据宠物在屏幕工作区中的位置决定扇形朝左还是朝右；
    /// 贴在屏幕边缘/角落时把整条扇形往屏幕内侧平移，保证全部选项完整可见。
    /// </summary>
    public static Placement ComputePlacement(
        int anchorX, int anchorY, PixelRect? workingArea, double scaling,
        double radius, double halfSpan, double stepRad, int slotCount, bool paged)
    {
        if (workingArea is not { } area) return Placement.Default;

        var spaceRight = (area.Right - anchorX) / scaling - EdgePad;
        var spaceLeft = (anchorX - area.X) / scaling - EdgePad;
        var spaceTop = (anchorY - area.Y) / scaling - EdgePad;
        var spaceBottom = (area.Bottom - anchorY) / scaling - EdgePad;

        // 屏幕内水平可用区域（相对宠物中心），悬停拉宽时用来限制展开宽度与方向
        var allowMinX = -spaceLeft;
        var allowMaxX = spaceRight;

        // 1) 选边：默认朝右；右边放不下且左边更宽时翻到左侧
        double baseAngle = 0, facing = 1;
        var need = radius + ItemWidth / 2 + 4;
        if (spaceRight < need && spaceLeft > spaceRight)
        {
            baseAngle = Math.PI;
            facing = -1;
        }

        // 2) 贴边整体平移：不把扇形转歪，而是把整条扇形往屏幕内侧推，
        //    这样四个角落也能完整落在屏幕内，且胶囊之间的间距保持不变、不会互相遮挡
        var (minX, maxX, minY, maxY) = FanBounds(baseAngle, facing, radius, halfSpan, stepRad, slotCount, paged);
        var allowMinY = -spaceTop;
        var allowMaxY = spaceBottom;
        double offsetX = 0, offsetY = 0;
        if (minX < allowMinX) offsetX = allowMinX - minX;
        else if (maxX > allowMaxX) offsetX = allowMaxX - maxX;
        if (minY < allowMinY) offsetY = allowMinY - minY;
        else if (maxY > allowMaxY) offsetY = allowMaxY - maxY;

        return new Placement(baseAngle, facing, allowMinX, allowMaxX, offsetX, offsetY);
    }

    /// <summary>扇形容器（含两端翻页圆点）相对宠物中心的包围盒。</summary>
    public static (double MinX, double MaxX, double MinY, double MaxY) FanBounds(
        double baseRad, double facing, double radius, double halfSpan, double stepRad,
        int slotCount, bool paged)
    {
        double minX = double.MaxValue, maxX = double.MinValue;
        double minY = double.MaxValue, maxY = double.MinValue;
        for (var k = 0; k < (paged ? slotCount + 2 : slotCount); k++)
        {
            var slot = paged ? k - 1 : k;
            var a = baseRad + facing * (-halfSpan + slot * stepRad);
            var isBadge = slot < 0 || slot >= slotCount;
            var r = isBadge ? radius + BadgeExtra : radius;
            var x = r * Math.Cos(a);
            var y = r * Math.Sin(a);
            var hx = isBadge ? BadgeSize / 2 + 2 : ItemWidth / 2;
            var hy = isBadge ? BadgeSize / 2 + 2 : ItemHeight / 2;
            minX = Math.Min(minX, x - hx);
            maxX = Math.Max(maxX, x + hx);
            minY = Math.Min(minY, y - hy);
            maxY = Math.Max(maxY, y + hy);
        }
        return (minX, maxX, minY, maxY);
    }

    /// <summary>水平胶囊按弧线排布时，相邻两项是否已互不重叠（横向或纵向任一方向留出空隙即可）。</summary>
    public static bool SlotsSeparated(
        double radius, int slotCount, double halfSpan, double stepRad)
    {
        for (var s = 0; s < slotCount - 1; s++)
        {
            var a1 = -halfSpan + s * stepRad;
            var a2 = a1 + stepRad;
            var dx = Math.Abs(radius * (Math.Cos(a2) - Math.Cos(a1)));
            var dy = Math.Abs(radius * (Math.Sin(a2) - Math.Sin(a1)));
            if (dy < ItemHeight + 6 && dx < ItemWidth + 6) return false;
        }
        return true;
    }

    /// <summary>椭圆命中检测：命中返回归一化 score（≤1），未命中返回 -1；pad 为外扩命中余量。</summary>
    public static double HitTestEllipse(
        Point pt, double left, double top, double width, double height,
        double rotation, double pad)
    {
        var cx = left + width / 2;
        var cy = top + height / 2;
        var dx = pt.X - cx;
        var dy = pt.Y - cy;
        var lx = dx;
        var ly = dy;
        if (rotation != 0)
        {
            var cos = Math.Cos(rotation);
            var sin = Math.Sin(rotation);
            lx = dx * cos + dy * sin;
            ly = -dx * sin + dy * cos;
        }
        var nx = lx / (width / 2 + pad);
        var ny = ly / (height / 2 + pad);
        var score = nx * nx + ny * ny;
        return score <= 1 ? score : -1;
    }
}
