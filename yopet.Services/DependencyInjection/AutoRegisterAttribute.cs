namespace yopet.Services.DependencyInjection;

/// <summary>自动注册生命周期（与 Microsoft.Extensions.DependencyInjection.ServiceLifetime 对应）。</summary>
public enum ServiceLifetimeKind
{
    Singleton,
    Transient,
    Scoped,
}

/// <summary>
/// 标记一个实现类由 <see cref="AutoRegistrationExtensions.AddAutoRegistered"/> 自动注册到 DI 容器。
/// 不传服务类型时：注册实现类自身 + 它实现的所有接口（排除 IDisposable/IAsyncDisposable）。
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class AutoRegisterAttribute(params Type[] serviceTypes) : Attribute
{
    /// <summary>显式指定要映射的服务类型；为空时自动取实现类接口。</summary>
    public Type[] ServiceTypes { get; } = serviceTypes;

    public ServiceLifetimeKind Lifetime { get; set; } = ServiceLifetimeKind.Singleton;
}

/// <summary>
/// 标记静态工厂方法并自动注册其返回值（用于需要复杂构造/外部路径的服务，避免手写注册代码）。
/// 方法必须为 static，无参或仅接受一个 <see cref="IServiceProvider"/> 参数。
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
public sealed class AutoRegisterFactoryAttribute(Type serviceType) : Attribute
{
    public Type ServiceType { get; } = serviceType;

    public ServiceLifetimeKind Lifetime { get; set; } = ServiceLifetimeKind.Singleton;
}
