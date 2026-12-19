using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace yopet.Services.DependencyInjection;

/// <summary>
/// 基于 Attribute 的 DI 自动注册扫描器 —— 业务代码不写 <c>AddSingleton&lt;xxx&gt;</c>，
/// 只在类上标注 <see cref="AutoRegisterAttribute"/> 或工厂方法上标注 <see cref="AutoRegisterFactoryAttribute"/>。
/// </summary>
public static class AutoRegistrationExtensions
{
    public static IServiceCollection AddAutoRegistered(
        this IServiceCollection services, params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(services);

        var types = assemblies
            .Distinct()
            .SelectMany(GetLoadableTypes)
            .OrderBy(type => type.FullName, StringComparer.Ordinal);

        foreach (var type in types)
        {
            if (type.GetCustomAttribute<AutoRegisterAttribute>(inherit: false) is { } auto)
                RegisterClass(services, type, auto);

            foreach (var method in type.GetMethods(
                         BindingFlags.Public | BindingFlags.NonPublic |
                         BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (method.GetCustomAttribute<AutoRegisterFactoryAttribute>(inherit: false) is { } factory)
                    RegisterFactory(services, method, factory);
            }
        }

        return services;
    }

    private static void RegisterClass(IServiceCollection services, Type implementation, AutoRegisterAttribute auto)
    {
        if (implementation.IsAbstract || implementation.IsInterface || implementation.ContainsGenericParameters)
            throw new InvalidOperationException($"[AutoRegister] 只能标注在可实例化的非泛型类上: {implementation.FullName}");

        var lifetime = ToLifetime(auto.Lifetime);

        // 实现类自身永远可解析
        services.Add(new ServiceDescriptor(implementation, implementation, lifetime));

        var serviceTypes = auto.ServiceTypes.Length > 0
            ? auto.ServiceTypes
            : implementation.GetInterfaces()
                .Where(i => i != typeof(IDisposable) && i != typeof(IAsyncDisposable))
                .ToArray();

        foreach (var serviceType in serviceTypes)
        {
            if (serviceType == implementation) continue;
            if (!serviceType.IsAssignableFrom(implementation))
                throw new InvalidOperationException(
                    $"[AutoRegister] {implementation.FullName} 未实现声明的服务类型 {serviceType.FullName}");

            services.Add(new ServiceDescriptor(
                serviceType,
                sp => sp.GetRequiredService(implementation),
                lifetime));
        }
    }

    private static void RegisterFactory(IServiceCollection services, MethodInfo method, AutoRegisterFactoryAttribute factory)
    {
        if (!method.IsStatic)
            throw new InvalidOperationException(
                $"[AutoRegisterFactory] 工厂方法必须是 static: {method.DeclaringType?.FullName}.{method.Name}");

        var parameters = method.GetParameters();
        if (parameters.Length > 1 ||
            (parameters.Length == 1 && parameters[0].ParameterType != typeof(IServiceProvider)))
            throw new InvalidOperationException(
                $"[AutoRegisterFactory] 工厂方法只能无参或接收 IServiceProvider: {method.DeclaringType?.FullName}.{method.Name}");

        if (!factory.ServiceType.IsAssignableFrom(method.ReturnType))
            throw new InvalidOperationException(
                $"[AutoRegisterFactory] {method.Name} 返回类型 {method.ReturnType.FullName} 不兼容 {factory.ServiceType.FullName}");

        Func<IServiceProvider, object> factoryDelegate = parameters.Length == 0
            ? _ => method.Invoke(null, null)
                ?? throw new InvalidOperationException($"[AutoRegisterFactory] {method.Name} 返回 null")
            : sp => method.Invoke(null, [sp])
                ?? throw new InvalidOperationException($"[AutoRegisterFactory] {method.Name} 返回 null");

        services.Add(new ServiceDescriptor(
            factory.ServiceType, factoryDelegate, ToLifetime(factory.Lifetime)));
    }

    private static ServiceLifetime ToLifetime(ServiceLifetimeKind kind) => kind switch
    {
        ServiceLifetimeKind.Transient => ServiceLifetime.Transient,
        ServiceLifetimeKind.Scoped => ServiceLifetime.Scoped,
        _ => ServiceLifetime.Singleton,
    };

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(type => type != null)!;
        }
    }
}
