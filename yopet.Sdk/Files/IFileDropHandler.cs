namespace yopet.Sdk;

/// <summary>
/// 文件拖放处理器 —— 插件声明「这类文件我能处理」。
///
/// 与旧的 <see cref="PluginAction"/>（径向菜单里让用户点一下）的区别：
///   - 管线是**自动**的：拖进来就按优先级依次跑，不需要用户选；
///   - 可以**串联**：解压 → 转 Markdown → 入库，每个插件只管自己那一步；
///   - 可以**终止**：把 <see cref="FileDropContext.Handled"/> 置 true，后面的不再执行。
///
/// 没有处理器认领时，宿主回退到原来的径向菜单行为（不会改变现有插件的交互）。
/// </summary>
public interface IFileDropHandler
{
    /// <summary>优先级：数值大的先执行（例如「解压」应在「转 Markdown」之前）</summary>
    int Priority { get; }

    /// <summary>快速判定是否认领（不要在这里做耗时 I/O）</summary>
    bool CanHandle(FileDropContext context);

    /// <summary>执行处理；需要终止链条就设置 <see cref="FileDropContext.Handled"/></summary>
    Task HandleAsync(FileDropContext context, CancellationToken cancellationToken);
}
