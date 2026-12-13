using Avalonia;
using Avalonia.Controls;
using TKCode.Arc;

namespace yopet.UI.Components;

/// <summary>
/// 统一的加载骨架占位。给列表 / 看板在等数据时用，占位块的高度和真实卡片对齐，
/// 这样数据回来时页面尺寸不会跳。
/// </summary>
public static class SkeletonPlaceholder
{
    /// <summary>一张与真实内容同高的骨架卡。</summary>
    public static Control Card(double height, int lines = 2, bool avatar = true) => new YopetSurface
    {
        Padding = new Thickness(10, 9, 10, 9),
        Height = height,
        Child = new TKCode.Arc.Skeleton
        {
            IsLoading = true,
            Lines = lines,
            IsAvatarVisible = avatar,
        },
    };

    /// <summary>若干等高骨架行（列表用）。</summary>
    public static Control Rows(int count, double rowHeight = 34, double spacing = 8)
    {
        var stack = new StackPanel { Spacing = spacing };
        for (var i = 0; i < count; i++)
            stack.Children.Add(Card(rowHeight, lines: 1, avatar: false));
        return stack;
    }

    /// <summary>若干骨架卡（看板用），高度逐个指定。</summary>
    public static Control Cards(params double[] heights)
    {
        var stack = new StackPanel { Spacing = 8 };
        foreach (var height in heights)
            stack.Children.Add(Card(height));
        return stack;
    }
}
