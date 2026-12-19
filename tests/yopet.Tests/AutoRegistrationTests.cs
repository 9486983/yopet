using Microsoft.Extensions.DependencyInjection;
using Xunit;
using yopet.Core.Interfaces;
using yopet.Sdk;
using yopet.Services;
using yopet.Services.DependencyInjection;

namespace yopet.Tests;

/// <summary>Attribute 自动 DI 注册扫描器的回归测试。</summary>
public class AutoRegistrationTests
{
    public interface ITestAutoService
    {
        int Id { get; }
    }

    [AutoRegister]
    public sealed class TestAutoService : ITestAutoService
    {
        private static int _nextId;
        public int Id { get; } = Interlocked.Increment(ref _nextId);
    }

    public interface ITestFactoryService
    {
        string Value { get; }
    }

    private sealed class TestFactoryService(string value) : ITestFactoryService
    {
        public string Value { get; } = value;
    }

    private static class TestFactories
    {
        [AutoRegisterFactory(typeof(ITestFactoryService))]
        public static ITestFactoryService CreateFactory(IServiceProvider _) => new TestFactoryService("from-factory");
    }

    [Fact]
    public void Class_attribute_registers_implementation_and_interfaces_as_same_singleton()
    {
        var services = new ServiceCollection();
        services.AddAutoRegistered(typeof(AutoRegistrationTests).Assembly);
        using var provider = services.BuildServiceProvider();

        var byInterface = provider.GetRequiredService<ITestAutoService>();
        var bySelf = provider.GetRequiredService<TestAutoService>();

        Assert.Same(bySelf, byInterface);
        Assert.True(byInterface.Id > 0);
    }

    [Fact]
    public void Factory_attribute_registers_service_from_static_method()
    {
        var services = new ServiceCollection();
        services.AddAutoRegistered(typeof(AutoRegistrationTests).Assembly);
        using var provider = services.BuildServiceProvider();

        var service = provider.GetRequiredService<ITestFactoryService>();
        Assert.Equal("from-factory", service.Value);
    }

    [Fact]
    public void Production_services_are_discovered_without_manual_registration()
    {
        var services = new ServiceCollection();
        services.AddAutoRegistered(typeof(PluginHostImpl).Assembly);

        var registered = services.Select(d => d.ServiceType).ToHashSet();
        Assert.Contains(typeof(IConfigService), registered);
        Assert.Contains(typeof(ConfigService), registered);
        Assert.Contains(typeof(IPetdexService), registered);
        Assert.Contains(typeof(IPluginLogger), registered);
        Assert.Contains(typeof(ILocalizer), registered);
        Assert.Contains(typeof(ISchedulerService), registered);
        Assert.Contains(typeof(IPluginScheduler), registered);
        Assert.Contains(typeof(IEventBus), registered);
        Assert.Contains(typeof(PluginEventBus), registered);
        Assert.Contains(typeof(IPluginHost), registered);
        Assert.Contains(typeof(PluginHostImpl), registered);
        Assert.Contains(typeof(PluginLoader), registered);
    }
}
