using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using SkiaSharp;
using yopet.Controls;
using yopet.UI;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(yopet.Tests.TestAppBuilder))]

namespace yopet.Tests;

public class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions())
            // 只注册 Arc 主题（不含 FluentTheme）—— 与运行时目标状态保持一致
            .UseYopetArc();
}

/// <summary>
/// 精灵图控件回归测试。
///
/// 这里验证的是「解码 → 逐帧空帧探测 → 直接生成可绘制位图」这条被重写过的路径：
/// 之前是「解码 → 编码整图 PNG → 再解码」，一旦写错，表现是宠物变成空白或颜色错乱。
/// </summary>
public class SpritesheetViewTests
{
    private const int FrameWidth = 32;
    private const int FrameHeight = 32;
    private const int Columns = 4;
    private const int Rows = 2;

    /// <summary>造一张精灵图：第 0 行画 3 帧（第 4 帧留空），第 1 行画满 4 帧。</summary>
    private static string CreateSpritesheet()
    {
        var info = new SKImageInfo(FrameWidth * Columns, FrameHeight * Rows,
            SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);

            var red = new SKPaint { Color = new SKColor(255, 0, 0, 255) };
            // 第 0 行：3 帧内容
            for (var c = 0; c < 3; c++)
                canvas.DrawRect(c * FrameWidth, 0, FrameWidth - 2, FrameHeight, red);

            var blue = new SKPaint { Color = new SKColor(0, 0, 255, 255) };
            // 第 1 行：4 帧内容
            for (var c = 0; c < Columns; c++)
                canvas.DrawRect(c * FrameWidth, FrameHeight, FrameWidth - 2, FrameHeight, blue);
        }

        var path = Path.Combine(Path.GetTempPath(), $"yopet-spritesheet-{Guid.NewGuid():N}.png");
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(path);
        data.SaveTo(stream);
        return path;
    }

    [AvaloniaFact]
    public void Loads_sheet_and_detects_trimmed_frame_counts()
    {
        var path = CreateSpritesheet();
        try
        {
            var view = new SpritesheetView
            {
                Spritesheet = path,
                FrameWidth = FrameWidth,
                FrameHeight = FrameHeight,
                Columns = Columns,
            };

            Assert.True(view.IsSheetLoaded, "精灵图应当被解码为可绘制位图: " + view.LoadError);
            Assert.Equal(2, view.FramesPerRow.Count);
            Assert.Equal(3, view.FramesPerRow[0]);   // 第 4 帧为空，应被裁掉
            Assert.Equal(4, view.FramesPerRow[1]);
            Assert.Equal(0, view.ContentTopY);       // 第 0 帧从顶部就有内容
        }
        finally
        {
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public void Missing_file_does_not_throw_and_leaves_control_empty()
    {
        var view = new SpritesheetView
        {
            Spritesheet = Path.Combine(Path.GetTempPath(), "yopet-missing-" + Guid.NewGuid().ToString("N") + ".png"),
            FrameWidth = FrameWidth,
            FrameHeight = FrameHeight,
        };

        Assert.False(view.IsSheetLoaded);
        Assert.Equal(-1, view.ContentTopY);
    }

    [AvaloniaFact]
    public void Fully_transparent_sheet_yields_one_frame_per_row()
    {
        var info = new SKImageInfo(FrameWidth * Columns, FrameHeight * Rows,
            SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(SKColors.Transparent);

        var path = Path.Combine(Path.GetTempPath(), $"yopet-blank-{Guid.NewGuid():N}.png");
        using (var image = SKImage.FromBitmap(bitmap))
        using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
        using (var stream = File.Create(path))
            data.SaveTo(stream);

        try
        {
            var view = new SpritesheetView
            {
                Spritesheet = path,
                FrameWidth = FrameWidth,
                FrameHeight = FrameHeight,
                Columns = Columns,
            };

            Assert.True(view.IsSheetLoaded, view.LoadError);
            Assert.All(view.FramesPerRow, frames => Assert.Equal(1, frames));   // 至少保留 1 帧
            Assert.Equal(-1, view.ContentTopY);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
