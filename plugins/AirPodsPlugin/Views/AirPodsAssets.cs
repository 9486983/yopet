using System.Reflection;
using Avalonia.Media.Imaging;

namespace AirPodsPlugin.Views;

/// <summary>
/// 一类外观型号的内嵌产品图（编译进 dll 的 PNG）：
/// - airpodsN_spin.png：360° 旋转动画，180 帧 @30fps，18 列 × 10 行图集，每帧 294×147
/// - airpodsN_bud_l.png / airpodsN_bud_r.png / airpodsN_case.png：取下耳机后的静态排列素材
/// 素材来自 AirPodsDesktop（SpriteOvO/AirPodsDesktop，GPL-3.0）的旋转动画与静帧，已抠掉动画的洋红底，
/// 并把原本按深色界面渲染的灰机身整体提亮（浅色气泡上不再发灰）。
/// </summary>
internal sealed class AirPodsModelAssets
{
    public const int FrameWidth = 294;
    public const int FrameHeight = 147;
    public const int FrameColumns = 18;
    public const int FrameCount = 180;
    public const double FrameSeconds = 6.0;

    private const string Prefix = "AirPodsPlugin.Resources.";

    private static AirPodsModelAssets? _thirdGen;
    private static AirPodsModelAssets? _firstGen;

    private readonly string _family;
    private CroppedBitmap[]? _spinFrames;
    private Bitmap? _budLeft;
    private Bitmap? _budRight;
    private Bitmap? _caseArt;

    private AirPodsModelAssets(string family)
    {
        _family = family;
    }

    /// <summary>
    /// 型号 → 素材组。没有对应素材的型号返回 null（走矢量图卡片）。
    /// AirPods 第 1 代（0x2002）与第 2 代（0x200F）外观相同，共用 airpods1 一套素材。
    /// </summary>
    public static AirPodsModelAssets? ForModel(ushort modelId) => modelId switch
    {
        0x2013 => _thirdGen ??= new AirPodsModelAssets("airpods3"),
        0x2002 or 0x200F => _firstGen ??= new AirPodsModelAssets("airpods1"),
        _ => null,
    };

    public CroppedBitmap[] SpinFrames => _spinFrames ??= BuildSpinFrames();

    public Bitmap BudLeft => _budLeft ??= Load($"{_family}_bud_l.png");

    public Bitmap BudRight => _budRight ??= Load($"{_family}_bud_r.png");

    public Bitmap CaseArt => _caseArt ??= Load($"{_family}_case.png");

    private CroppedBitmap[] BuildSpinFrames()
    {
        var atlas = Load($"{_family}_spin.png");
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
        var assembly = typeof(AirPodsModelAssets).Assembly;
        using var stream = assembly.GetManifestResourceStream(Prefix + fileName)
                           ?? throw new InvalidOperationException($"缺少内嵌资源 {Prefix}{fileName}");
        return new Bitmap(stream);
    }
}
