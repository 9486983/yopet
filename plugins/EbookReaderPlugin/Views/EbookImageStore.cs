using Avalonia.Media.Imaging;
using EbookReaderPlugin.Core;

namespace EbookReaderPlugin.Views;

/// <summary>
/// 阅读页图片缓存 —— 像素尺寸、原图/灰度位图缓存与释放集中管理，
/// 与页面控件解耦；灰度来源由调用方按当前设置传入。
/// </summary>
internal sealed class EbookImageStore
{
    private readonly Dictionary<BookImage, Bitmap> _bitmaps = new();
    private readonly Dictionary<BookImage, Bitmap> _grayscaleBitmaps = new();
    private readonly Dictionary<BookImage, (int Width, int Height)> _sizes = new();

    public double GetNaturalHeight(BookImage image, double width, double fontSize, double lineSpacing)
    {
        var size = GetPixelSize(image);
        if (size is null || size.Value.Width <= 0)
            return Math.Max(1, fontSize * lineSpacing);

        var scale = Math.Min(1.0, Math.Max(1, width) / size.Value.Width);
        return Math.Max(1, size.Value.Height * scale);
    }

    public Bitmap? GetBitmap(BookImage image, bool grayscale)
    {
        var cache = grayscale ? _grayscaleBitmaps : _bitmaps;
        if (cache.TryGetValue(image, out var cached))
            return cached;

        try
        {
            var data = grayscale ? EbookImageProcessor.ToGrayscale(image.Data) : image.Data;
            if (data is not { Length: > 0 })
                data = image.Data;
            if (data is not { Length: > 0 })
                return null;

            using var stream = new MemoryStream(data);
            var bitmap = new Bitmap(stream);
            cache[image] = bitmap;
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    public void Clear()
    {
        foreach (var bitmap in _bitmaps.Values)
            bitmap.Dispose();
        foreach (var bitmap in _grayscaleBitmaps.Values)
            bitmap.Dispose();
        _bitmaps.Clear();
        _grayscaleBitmaps.Clear();
        _sizes.Clear();
    }

    private (int Width, int Height)? GetPixelSize(BookImage image)
    {
        if (_sizes.TryGetValue(image, out var cached))
            return cached;

        var size = EbookImageProcessor.GetPixelSize(image.Data);
        if (size is not null)
            _sizes[image] = size.Value;
        return size;
    }
}
