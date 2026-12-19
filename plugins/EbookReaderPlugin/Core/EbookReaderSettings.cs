using System.Globalization;

namespace EbookReaderPlugin.Core;

/// <summary>
/// 阅读器偏好设置（字体 / 字号 / 行距 / 背景透明度 / 图片显示 / 书架模式）——
/// 统一收口配置键、默认值、范围校验与读写通道，不依赖任何 UI 控件，可单独测试。
/// </summary>
internal sealed class EbookReaderSettings
{
    private const string FontFamilyKey = "ebook.font_family";
    private const string FontSizeKey = "ebook.font_size";
    private const string LineSpacingKey = "ebook.line_spacing";
    private const string ShelfModeKey = "ebook.shelf_mode";
    private const string PageOpacityKey = "ebook.page_opacity";
    private const string CloseOnOutsideClickKey = "ebook.close_on_outside_click";
    private const string ShowImagesKey = "ebook.show_images";
    private const string GrayscaleImagesKey = "ebook.grayscale_images";

    private readonly Func<string, string?> _get;
    private readonly Action<string, string> _set;
    private readonly Action<IReadOnlyDictionary<string, string?>> _saveBatch;
    private readonly Dictionary<string, string> _pending = new(StringComparer.OrdinalIgnoreCase);

    private double _fontSize = 16;
    private double _lineSpacing = 1.7;
    private double _pageOpacity = 0.9;
    private int _shelfMode;

    public EbookReaderSettings(
        Func<string, string?> get,
        Action<string, string> set,
        Action<IReadOnlyDictionary<string, string?>> saveBatch)
    {
        _get = get;
        _set = set;
        _saveBatch = saveBatch;
    }

    /// <summary>设计器/无宿主场景的空实现。</summary>
    public static EbookReaderSettings Detached { get; } = new(_ => null, (_, _) => { }, _ => { });

    public double FontSize
    {
        get => _fontSize;
        set => _fontSize = Math.Clamp(value, 12, 28);
    }

    public double LineSpacing
    {
        get => _lineSpacing;
        set => _lineSpacing = Math.Clamp(value, 1.4, 2.0);
    }

    public double PageOpacity
    {
        get => _pageOpacity;
        set => _pageOpacity = Math.Clamp(value, 0.1, 1.0);
    }

    public bool CloseOnOutsideClick { get; set; } = true;

    public bool ShowImages { get; set; } = true;

    public bool GrayscaleImages { get; set; }

    public string? FontFamily { get; set; }

    public int ShelfMode
    {
        get => _shelfMode;
        set => _shelfMode = Math.Clamp(value, 0, 1);
    }

    public void Load()
    {
        if (double.TryParse(_get(FontSizeKey), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedSize))
            FontSize = parsedSize;

        if (double.TryParse(_get(LineSpacingKey), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedSpacing))
            LineSpacing = parsedSpacing;

        var family = _get(FontFamilyKey);
        if (!string.IsNullOrWhiteSpace(family))
            FontFamily = family.Trim();

        if (double.TryParse(_get(PageOpacityKey), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedOpacity))
            PageOpacity = parsedOpacity;

        if (bool.TryParse(_get(CloseOnOutsideClickKey), out var parsedCloseOnOutside))
            CloseOnOutsideClick = parsedCloseOnOutside;

        if (bool.TryParse(_get(ShowImagesKey), out var parsedShowImages))
            ShowImages = parsedShowImages;

        if (bool.TryParse(_get(GrayscaleImagesKey), out var parsedGrayscaleImages))
            GrayscaleImages = parsedGrayscaleImages;

        if (int.TryParse(_get(ShelfModeKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedShelfMode))
            ShelfMode = parsedShelfMode;
    }

    public void PersistFontSize() => _set(FontSizeKey, FontSize.ToString(CultureInfo.InvariantCulture));

    public void PersistLineSpacing() => _set(LineSpacingKey, LineSpacing.ToString(CultureInfo.InvariantCulture));

    public void PersistFontFamily() => _set(FontFamilyKey, FontFamily ?? "");

    public void PersistShelfMode() => _set(ShelfModeKey, ShelfMode.ToString(CultureInfo.InvariantCulture));

    public void PersistCloseOnOutsideClick() => _set(CloseOnOutsideClickKey, CloseOnOutsideClick ? "true" : "false");

    public void PersistShowImages() => _set(ShowImagesKey, ShowImages ? "true" : "false");

    public void PersistGrayscaleImages() => _set(GrayscaleImagesKey, GrayscaleImages ? "true" : "false");

    /// <summary>拖动透明度滑块时高频触发，先攒批，等 UI 定时器统一落盘。</summary>
    public void QueuePageOpacity()
    {
        _pending[PageOpacityKey] = PageOpacity.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>把攒批的设置一次写入（无待写项时不调用宿主）。</summary>
    public void Flush()
    {
        if (_pending.Count == 0) return;

        var values = _pending.ToDictionary(
            pair => pair.Key,
            pair => (string?)pair.Value,
            StringComparer.OrdinalIgnoreCase);
        _pending.Clear();
        _saveBatch(values);
    }
}
