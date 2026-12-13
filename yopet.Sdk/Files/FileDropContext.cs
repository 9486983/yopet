using yopet.Core.Models;

namespace yopet.Sdk;

/// <summary>
/// 文件拖放管线的上下文 —— 在多个 <see cref="IFileDropHandler"/> 之间传递数据。
///
/// 这是「一个文件被多个处理器顺序加工」的载体：
/// 拖入 → 按优先级串起来 → 每个处理器可读 <see cref="State"/> 里上一步的结果，
/// 处理完置 <see cref="Handled"/> 即终止链条。
/// </summary>
public sealed class FileDropContext
{
    public FileDropContext(IReadOnlyList<string> paths, ItemType itemType)
    {
        Paths = paths;
        ItemType = itemType;

        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var ext = Path.GetExtension(path);
            if (!string.IsNullOrEmpty(ext)) extensions.Add(ext);
        }
        Extensions = extensions;
    }

    /// <summary>拖入的文件/文件夹绝对路径</summary>
    public IReadOnlyList<string> Paths { get; }

    /// <summary>拖入项类型</summary>
    public ItemType ItemType { get; }

    /// <summary>所有项的扩展名（小写、带点），便于快速匹配</summary>
    public IReadOnlyCollection<string> Extensions { get; }

    /// <summary>处理器之间共享的中间结果（如「解压后的目录」）</summary>
    public IDictionary<string, object> State { get; } =
        new Dictionary<string, object>(StringComparer.Ordinal);

    /// <summary>置 true 表示此文件已被处理完，后续处理器不再执行</summary>
    public bool Handled { get; set; }

    /// <summary>可回填给气泡展示的结果摘要</summary>
    public string? Result { get; set; }
}
