using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using TKCode.Arc.Motion;

namespace yopet.Controls;

/// <summary>
/// 精灵图表动画控件 —— 实时裁切帧，无需预缓存全部 Bitmap。
/// </summary>
public class SpritesheetView : Control
{
    private Bitmap? _sheet;
    private int[] _framesPerRow = [];
    private int _currentFrame;
    // Arc 共享帧批（LiveLoop）：按真实 dt 累积到 FrameDurationMs 再切帧，
    // 控件不可见/离屏时自动暂停并保留相位，动效等级 Off 时停在静帧。
    private LiveLoop? _loop;
    private double _frameClockMs;

    // ── 依赖属性 ──

    public static readonly StyledProperty<string> SpritesheetProperty =
        AvaloniaProperty.Register<SpritesheetView, string>(nameof(Spritesheet));

    public static readonly StyledProperty<int> CurrentRowProperty =
        AvaloniaProperty.Register<SpritesheetView, int>(nameof(CurrentRow), 0);

    public static readonly StyledProperty<int> FrameWidthProperty =
        AvaloniaProperty.Register<SpritesheetView, int>(nameof(FrameWidth), 192);

    public static readonly StyledProperty<int> FrameHeightProperty =
        AvaloniaProperty.Register<SpritesheetView, int>(nameof(FrameHeight), 208);

    public static readonly StyledProperty<int> ColumnsProperty =
        AvaloniaProperty.Register<SpritesheetView, int>(nameof(Columns), 8);

    public static readonly StyledProperty<int> FrameDurationMsProperty =
        AvaloniaProperty.Register<SpritesheetView, int>(nameof(FrameDurationMs), 100);

    public string Spritesheet
    {
        get => GetValue(SpritesheetProperty);
        set => SetValue(SpritesheetProperty, value);
    }

    public int CurrentRow
    {
        get => GetValue(CurrentRowProperty);
        set => SetValue(CurrentRowProperty, value);
    }

    public int FrameWidth
    {
        get => GetValue(FrameWidthProperty);
        set => SetValue(FrameWidthProperty, value);
    }

    public int FrameHeight
    {
        get => GetValue(FrameHeightProperty);
        set => SetValue(FrameHeightProperty, value);
    }

    public int Columns
    {
        get => GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public int FrameDurationMs
    {
        get => GetValue(FrameDurationMsProperty);
        set => SetValue(FrameDurationMsProperty, value);
    }

    private int CurrentRowFrameCount
    {
        get
        {
            var row = CurrentRow;
            if (row >= 0 && row < _framesPerRow.Length && _framesPerRow[row] > 0)
                return _framesPerRow[row];
            return Columns;
        }
    }

    /// <summary>第一帧非空白像素在帧坐标系中的 Y 坐标</summary>
    public int ContentTopY { get; private set; } = -1;

    /// <summary>精灵图是否已成功解码为可绘制位图（自检 / 测试用）。</summary>
    public bool IsSheetLoaded => _sheet != null;

    /// <summary>每一行的有效帧数（自检 / 测试用）。</summary>
    public IReadOnlyList<int> FramesPerRow => _framesPerRow;

    /// <summary>最近一次加载失败的原因（成功时为 null；自检 / 测试用）。</summary>
    public string? LoadError { get; private set; }

    public SpritesheetView() { ClipToBounds = true; }

    static SpritesheetView()
    {
        AffectsRender<SpritesheetView>(SpritesheetProperty, CurrentRowProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SpritesheetProperty)
            OnSpritesheetChanged();
        else if (change.Property == FrameWidthProperty || change.Property == FrameHeightProperty)
        {
            // 帧尺寸决定「怎么切帧」，后设也要重新解码：
            // 否则 XAML/代码里属性赋值顺序不同就会静默加载失败（原来就是这样）。
            if (!string.IsNullOrEmpty(Spritesheet))
                OnSpritesheetChanged();
        }
        else if (change.Property == CurrentRowProperty)
        {
            _currentFrame = 0;
            InvalidateVisual();
        }
        // FrameDurationMsProperty：帧间隔由循环回调实时读取，改属性即刻生效，无需重建定时器
    }

    // ── 加载精灵图（同步，安全边界保护）──

    private void OnSpritesheetChanged()
    {
        StopAnimation();
        FreeSheet();
        _currentFrame = 0;
        _framesPerRow = [];
        ContentTopY = -1;

        LoadError = null;
        var path = Spritesheet;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            LoadError = $"文件不存在: {path}";
            InvalidateVisual();
            return;
        }

        try
        {
            using var decoded = SKBitmap.Decode(path);
            if (decoded == null) { LoadError = "SKBitmap.Decode 返回 null"; InvalidateVisual(); return; }

            var fw = FrameWidth;
            var fh = FrameHeight;
            if (fw <= 0 || fh <= 0) { LoadError = $"帧尺寸非法: {fw}x{fh}"; InvalidateVisual(); return; }

            // 动态计算实际行列数，不硬编码
            var width = decoded.Width;
            var height = decoded.Height;
            var actualRows = height / fh;
            var actualCols = width / fw;
            if (actualRows < 1 || actualCols < 1)
            {
                LoadError = $"精灵图 {width}x{height} 小于单帧 {fw}x{fh}";
                InvalidateVisual();
                return;
            }

            // 统一成 BGRA/Premul：直接读像素，不再「解码 → 编码 PNG → 再解码」
            SKBitmap? converted = null;
            var src = decoded;
            if (decoded.ColorType != SKColorType.Bgra8888 || decoded.AlphaType != SKAlphaType.Premul)
            {
                converted = new SKBitmap(new SKImageInfo(width, height,
                    SKColorType.Bgra8888, SKAlphaType.Premul));
                if (decoded.CopyTo(converted, SKColorType.Bgra8888))
                    src = converted;
                else
                {
                    // 转换失败就不要继续：按 Bgra8888 解释别的排布会画错颜色
                    LoadError = $"像素格式转换失败: {decoded.ColorType}/{decoded.AlphaType}";
                    converted.Dispose();
                    InvalidateVisual();
                    return;
                }
            }

            try
            {
                var pixels = src.GetPixelSpan();
                _framesPerRow = ComputeFramesPerRow(pixels, width, height, fw, fh, actualRows, actualCols);
                ContentTopY = FindContentTopY(pixels, width, height, 0, 0, fw, fh);
                _sheet = ToWriteableBitmap(src, width, height);
            }
            finally
            {
                converted?.Dispose();
            }

            InvalidateVisual();
            StartAnimation();
        }
        catch (Exception ex)
        {
            LoadError = ex.ToString();
            System.Diagnostics.Debug.WriteLine($"[SpritesheetView] 加载失败: {ex}");
        }
    }

    /// <summary>把 BGRA/Premul 的像素直接交给 Avalonia（零编解码）。</summary>
    private static WriteableBitmap ToWriteableBitmap(SKBitmap src, int width, int height)
    {
        var bitmap = new WriteableBitmap(new PixelSize(width, height),
            new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

        var bytes = src.Bytes;                 // 一次托管拷贝，替代整图 PNG 编码
        var sourceRowBytes = width * 4;

        using (var fb = bitmap.Lock())
        {
            if (fb.RowBytes == sourceRowBytes)
            {
                Marshal.Copy(bytes, 0, fb.Address, bytes.Length);
            }
            else
            {
                for (var y = 0; y < height; y++)
                    Marshal.Copy(bytes, y * sourceRowBytes,
                        IntPtr.Add(fb.Address, y * fb.RowBytes), sourceRowBytes);
            }
        }

        return bitmap;
    }

    /// <summary>计算每行有效帧数，根据精灵图实际尺寸动态计算行列（直接扫像素，零分配）</summary>
    private static int[] ComputeFramesPerRow(ReadOnlySpan<byte> pixels, int width, int height,
        int fw, int fh, int actualRows, int actualCols)
    {
        var result = new int[actualRows];

        for (var r = 0; r < actualRows; r++)
        {
            var lastNonBlank = -1;
            for (var c = 0; c < actualCols; c++)
            {
                // 边界检查：不超出精灵图大小
                if (c * fw + fw > width || r * fh + fh > height) break;
                if (FrameHasContent(pixels, width, c * fw, r * fh, fw, fh))
                    lastNonBlank = c;
            }
            result[r] = Math.Max(1, lastNonBlank + 1);
        }
        return result;
    }

    private static int FindContentTopY(ReadOnlySpan<byte> pixels, int width, int height,
        int left, int top, int fw, int fh)
    {
        if (left + fw > width || top + fh > height) return -1;

        var stepY = Math.Max(1, fh / 20);
        var stepX = Math.Max(1, fw / 10);
        for (var y = 0; y < fh; y += stepY)
            for (var x = 0; x < fw; x += stepX)
                if (pixels[((top + y) * width + left + x) * 4 + 3] > 30)
                    return y;
        return -1;
    }

    private static bool FrameHasContent(ReadOnlySpan<byte> pixels, int width,
        int left, int top, int fw, int fh)
    {
        var stepY = Math.Max(1, fh / 8);
        var stepX = Math.Max(1, fw / 8);
        for (var y = top; y < top + fh; y += stepY)
            for (var x = left; x < left + fw; x += stepX)
                if (pixels[(y * width + x) * 4 + 3] > 30)
                    return true;
        return false;
    }

    private void FreeSheet()
    {
        _sheet?.Dispose();
        _sheet = null;
    }

    // ── 帧动画循环（Arc LiveLoop） ──

    private void StartAnimation()
    {
        StopAnimation();
        _frameClockMs = 0;
        _loop = new LiveLoop(this, dt =>
        {
            if (_sheet == null) return false;

            _frameClockMs += dt * 1000.0;
            var duration = Math.Max(1, FrameDurationMs);
            if (_frameClockMs < duration) return true;

            // 一帧内可能跨过多个帧间隔（掉帧/恢复时），按整除补齐并保留余数
            var advance = (int)(_frameClockMs / duration);
            _frameClockMs -= advance * (double)duration;
            _currentFrame = (_currentFrame + advance) % CurrentRowFrameCount;
            InvalidateVisual();
            return true;
        })
        {
            // 宠物本体是核心内容：减弱动效（Reduced）下仍播放，只有关闭（Off）才停在静帧
            MinimumLevel = ArcMotionLevel.Reduced,
            TracksViewport = false,
        };
        _loop.Start();
    }

    private void StopAnimation()
    {
        _loop?.Dispose();
        _loop = null;
    }

    // ── 渲染（安全边界检查）──

    public override void Render(DrawingContext context)
    {
        if (_sheet == null) return;

        var fw = FrameWidth;
        var fh = FrameHeight;
        var sx = _currentFrame * fw;
        var sy = CurrentRow * fh;

        // 源矩形不超出精灵图实际大小
        if (sx + fw > (int)_sheet.Size.Width || sy + fh > (int)_sheet.Size.Height)
            return;

        context.DrawImage(_sheet,
            new Rect(sx, sy, fw, fh),
            new Rect(Bounds.Size));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopAnimation();
        FreeSheet();
    }
}
