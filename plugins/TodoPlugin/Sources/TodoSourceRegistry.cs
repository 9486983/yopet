namespace TodoPlugin.Sources;

/// <summary>
/// 发现当前程序集里所有 <see cref="ITodoSource"/> 实现。
/// 新增来源只需加一个类（构造函数接收 HttpClient 或无参），无需修改插件主体。
/// </summary>
public static class TodoSourceRegistry
{
    public static IReadOnlyList<ITodoSource> Discover(HttpClient http)
    {
        var sources = new List<ITodoSource>();

        foreach (var type in typeof(TodoSourceRegistry).Assembly.GetTypes())
        {
            if (type.IsAbstract || type.IsInterface || !typeof(ITodoSource).IsAssignableFrom(type))
                continue;

            try
            {
                object? instance = null;

                var httpConstructor = type.GetConstructor(new[] { typeof(HttpClient) });
                if (httpConstructor is not null)
                    instance = httpConstructor.Invoke(new object[] { http });
                else if (type.GetConstructor(Type.EmptyTypes) is not null)
                    instance = Activator.CreateInstance(type);

                if (instance is ITodoSource source) sources.Add(source);
            }
            catch (Exception)
            {
                // 单个来源构造失败不影响其它来源
            }
        }

        return sources.OrderBy(source => source.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
