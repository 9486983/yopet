using Microsoft.Extensions.DependencyInjection;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Sdk;
using yopet.Services;
using Xunit;

namespace yopet.Tests;

/// <summary>
/// 扩展模型 v2 的回归测试：文件管线（Chain of Responsibility）与强类型事件总线。
/// </summary>
public class ExtensionModelTests
{
    private sealed class FakeConfig : IConfigService
    {
        public AppConfig Config { get; } = new();
        public void Save() { }
        public string? GetPluginValue(string key) => null;
        public void SetPluginValue(string key, string value) { }
        public void SetPluginValuesBatch(IEnumerable<KeyValuePair<string, string?>> values) { }
    }

    private static PluginHostImpl CreateHost()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var loader = new PluginLoader(services, NullPluginScheduler.Instance);
        return new PluginHostImpl(
            new FakeConfig(),
            NullPluginScheduler.Instance,
            NullPluginLogger.Instance,
            NullLocalizer.Instance,
            new PluginEventBus(),
            loader);
    }

    private sealed class RecordingHandler : IFileDropHandler
    {
        private readonly List<string> _log;
        private readonly string _name;
        private readonly Func<FileDropContext, bool> _claims;
        private readonly Action<FileDropContext>? _after;

        public RecordingHandler(List<string> log, string name, int priority,
            Func<FileDropContext, bool> claims, Action<FileDropContext>? after = null)
        {
            _log = log;
            _name = name;
            Priority = priority;
            _claims = claims;
            _after = after;
        }

        public int Priority { get; }

        public bool CanHandle(FileDropContext context) => _claims(context);

        public Task HandleAsync(FileDropContext context, CancellationToken cancellationToken)
        {
            _log.Add(_name);
            _after?.Invoke(context);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Handlers_run_in_priority_order_and_stop_when_handled()
    {
        var host = CreateHost();
        var log = new List<string>();

        host.RegisterFileHandler(new RecordingHandler(log, "low", 1, _ => true));
        host.RegisterFileHandler(new RecordingHandler(log, "high", 10, _ => true,
            ctx => { ctx.Handled = true; ctx.Result = "high 处理完了"; }));
        host.RegisterFileHandler(new RecordingHandler(log, "never", 99, _ => true));

        var handled = await host.RunFileHandlersAsync(new[] { @"C:\a\b.txt" }, ItemType.File, TestContext.Current.CancellationToken);

        Assert.True(handled);
        Assert.Equal(new[] { "never", "high" }, log);   // 优先级降序，及时终止
    }

    [Fact]
    public async Task No_handler_means_caller_falls_back_to_radial_menu()
    {
        var host = CreateHost();
        var log = new List<string>();
        host.RegisterFileHandler(new RecordingHandler(log, "pdf-only", 1,
            ctx => ctx.Extensions.Contains(".pdf")));

        var handled = await host.RunFileHandlersAsync(new[] { @"C:\a\b.txt" }, ItemType.File, TestContext.Current.CancellationToken);

        Assert.False(handled);
        Assert.Empty(log);
    }

    [Fact]
    public async Task Handler_exception_does_not_break_the_chain()
    {
        var host = CreateHost();
        var log = new List<string>();

        host.RegisterFileHandler(new ThrowingHandler(priority: 10));
        host.RegisterFileHandler(new RecordingHandler(log, "next", 5, _ => true,
            ctx => ctx.Handled = true));

        var handled = await host.RunFileHandlersAsync(new[] { @"C:\a\b.txt" }, ItemType.File, TestContext.Current.CancellationToken);

        Assert.True(handled);
        Assert.Equal(new[] { "next" }, log);
    }

    [Fact]
    public void Drop_context_collects_extensions_and_keeps_state()
    {
        var context = new FileDropContext(
            new[] { @"C:\a\Report.PDF", @"C:\a\b.eml" }, ItemType.File);

        Assert.Contains(".pdf", context.Extensions);
        Assert.Contains(".eml", context.Extensions);
        Assert.False(context.Handled);

        context.State["dir"] = @"C:\out";
        Assert.Equal(@"C:\out", context.State["dir"]);
    }

    [Fact]
    public void Typed_event_bus_delivers_payload_and_honours_unsubscribe()
    {
        var bus = new PluginEventBus();
        var received = new List<string>();

        var subscription = bus.Subscribe<PluginWorkDoneEvent>(e => received.Add(e.Summary));
        bus.Publish(new PluginWorkDoneEvent("demo", "第一次"));
        subscription.Dispose();
        bus.Publish(new PluginWorkDoneEvent("demo", "第二次"));

        Assert.Equal(new[] { "第一次" }, received);
    }

    [Fact]
    public void Typed_event_bus_isolates_failing_handlers()
    {
        var bus = new PluginEventBus();
        var ok = 0;

        bus.Subscribe<PetClickedEvent>(_ => throw new InvalidOperationException("boom"));
        bus.Subscribe<PetClickedEvent>(_ => ok++);

        bus.Publish(new PetClickedEvent(DateTimeOffset.Now));

        Assert.Equal(1, ok);
    }

    [Fact]
    public void UnregisterAll_removes_only_that_owner()
    {
        var bus = new PluginEventBus();
        var a = 0;
        var b = 0;

        bus.Subscribe("pluginA", new Action<PetClickedEvent>(_ => a++));
        bus.Subscribe("pluginB", new Action<PetClickedEvent>(_ => b++));

        bus.UnregisterAll("pluginA");
        bus.Publish(new PetClickedEvent(DateTimeOffset.Now));

        Assert.Equal(0, a);
        Assert.Equal(1, b);
    }

    private sealed class ThrowingHandler : IFileDropHandler
    {
        public ThrowingHandler(int priority) => Priority = priority;

        public int Priority { get; }

        public bool CanHandle(FileDropContext context) => true;

        public Task HandleAsync(FileDropContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("handler boom");
    }
}
