using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Xunit;
using yopet.Services;
using yopet.UI;

namespace yopet.Tests;

public class PluginServiceRegistryTests
{
    private interface IFakeService
    {
        string Name { get; }
    }

    private sealed class FakeService(string name) : IFakeService
    {
        public string Name { get; } = name;
    }

    [Fact]
    public void Register_get_and_owner_scoped_unregister()
    {
        var registry = new PluginServiceRegistry();

        registry.Register<IFakeService>(new FakeService("first"), "owner-a");
        Assert.Equal("first", registry.Get<IFakeService>()?.Name);
        Assert.True(registry.IsRegistered<IFakeService>());

        // 非 owner 不能误删
        registry.Unregister<IFakeService>("owner-b");
        Assert.NotNull(registry.Get<IFakeService>());

        registry.Unregister<IFakeService>("owner-a");
        Assert.Null(registry.Get<IFakeService>());
        Assert.False(registry.IsRegistered<IFakeService>());
    }

    [Fact]
    public void Later_registration_replaces_earlier_one()
    {
        var registry = new PluginServiceRegistry();

        registry.Register<IFakeService>(new FakeService("first"), "a");
        registry.Register<IFakeService>(new FakeService("second"), "b");

        Assert.Equal("second", registry.Get<IFakeService>()?.Name);

        registry.Unregister<IFakeService>("a");
        Assert.Equal("second", registry.Get<IFakeService>()?.Name);
    }
}

public class FontFamilySettingTests
{
    [AvaloniaFact]
    public void Apply_font_family_updates_application_resource()
    {
        ArcUi.ApplyFontFamily("Arial");

        var font = Assert.IsType<FontFamily>(Application.Current!.Resources["AppFontFamily"]);
        Assert.Equal("Arial", font.Name);

        ArcUi.ApplyFontFamily("");

        var fallback = Assert.IsType<FontFamily>(Application.Current.Resources["AppFontFamily"]);
        Assert.Equal(ArcUi.DefaultFontFamily, fallback.Name);
    }
}
