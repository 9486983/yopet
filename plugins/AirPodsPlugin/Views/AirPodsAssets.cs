using System.Reflection;
using Avalonia.Media.Imaging;

namespace AirPodsPlugin.Views;

/// <summary>
/// 内嵌的产品图资源（编译进 dll 的 PNG）：
/// - airpods3_spin.png：AirPods 3 的 360° 旋转动画，180 帧 @30fps，18 列 × 10 行图集，每帧 294×147
/// - airpods3_bud_l.png / airpods3_bud_r.png / airpods3_case.png：取下耳机后的静态排列素材
/// 素材来自 AirPodsDesktop（SpriteOvO/AirPodsDesktop，GPL-3.0）的旋转动画与静帧，已抠掉动画的洋红底。
/// </summary>
internal static class AirPodsAssets
{
    public const int FrameWidth = 294;
    public const int FrameHeight = 147;
    public const int FrameColumns = 18;
    public const int FrameCount = 180;
    public const double FrameSeconds = 6.0;

    private const string Prefix = "AirPodsPlugin.Resources.";

    private static CroppedBitmap[]? _spinFrames;
    private static Bitmap? _budLeft;
    private static Bitmap? _budRight;
    private static Bitmap? _caseArt;

    /// <summary>目前有 3D 旋转素材的型号（AirPods 第 3 代 = 0x2013）。</summary>
    public static bool HasSpinAssets(ushort modelId) => modelId == 0x2013;

    public static CroppedBitmap[] SpinFrames => _spinFrames ??= BuildSpinFrames();

    public static Bitmap BudLeft => _budLeft ??= Load("airpods3_bud_l.png");

    public static Bitmap BudRight => _budRight ??= Load("airpods3_bud_r.png");

    public static Bitmap CaseArt => _caseArt ??= Load("airpods3_case.png");

    private static CroppedBitmap[] BuildSpinFrames()
    {
        var atlas = Load("airpods3_spin.png");
        var frames = new CroppedBitmap[FrameCount];
        for (var i = 0; i < FrameCount; i++)
        {
            var col = i % FrameColumns;
            var row = i / FrameColumns;
            frames[i] = new CroppedBitmap(atlas, new Avalonia.PixelRect(
                col * FrameWidth, row * FrameHeight, FrameWidth, FrameHeight));
        }
        return frames;
    }

    private static Bitmap Load(string fileName)
    {
        var assembly = typeof(AirPodsAssets).Assembly;
        using var stream = assembly.GetManifestResourceStream(Prefix + fileName)
                           ?? throw new InvalidOperationException($"缺少内嵌资源 {Prefix}{fileName}");
        return new Bitmap(stream);
    }
}
