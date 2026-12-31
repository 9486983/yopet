using Microsoft.Extensions.DependencyInjection;
using Xunit;
using yopet.Core.Interfaces;
using yopet.Core.Models;
using yopet.Services.DependencyInjection;
using yopet.ViewModels;

namespace yopet.Tests;

/// <summary>
/// Petdex 卸载回归：服务层只删宠物自己的目录（不会越界），
/// 视图模型在卸载当前宠物后自动切到剩下的第一只；最后一只被卸载则清空。
/// </summary>
public class PetdexUninstallTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "yopet-petdex-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string CreatePet(string root, string petId)
    {
        var dir = Path.Combine(root, petId);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "pet.json"), "{}");
        return dir;
    }

    private string NewRoot(string name)
    {
        var root = Path.Combine(_root, name);
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact]
    public void Uninstall_removes_only_the_requested_pet_directory()
    {
        var root = NewRoot("pets");
        var kirby = CreatePet(root, "kirby");
        var pika = CreatePet(root, "pikachu");
        var service = new PetdexService([root]);

        Assert.True(service.UninstallPet("kirby"));
        Assert.False(Directory.Exists(kirby));
        Assert.True(Directory.Exists(pika));
        Assert.Equal(["pikachu"], service.GetInstalledPetIds());
    }

    [Fact]
    public void Uninstall_removes_the_pet_from_every_root()
    {
        var codexRoot = NewRoot("codex-pets");
        var petdexRoot = NewRoot("petdex-pets");
        var inCodex = CreatePet(codexRoot, "kirby");
        var inPetdex = CreatePet(petdexRoot, "kirby");
        var service = new PetdexService([codexRoot, petdexRoot]);

        Assert.True(service.UninstallPet("kirby"));
        Assert.False(Directory.Exists(inCodex));
        Assert.False(Directory.Exists(inPetdex));
        Assert.Empty(service.GetInstalledPetIds());
    }

    [Fact]
    public void Uninstall_unknown_pet_reports_false_without_touching_disk()
    {
        var root = NewRoot("pets");
        var other = CreatePet(root, "kirby");
        var service = new PetdexService([root]);

        Assert.False(service.UninstallPet("ghost"));
        Assert.True(Directory.Exists(other));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../victim")]
    [InlineData(@"..\victim")]
    [InlineData("")]
    [InlineData("   ")]
    public void Uninstall_rejects_ids_that_are_not_plain_pet_names(string petId)
    {
        var root = NewRoot("pets");
        var victim = Path.Combine(_root, "victim");
        Directory.CreateDirectory(victim);
        var service = new PetdexService([root]);

        Assert.False(service.UninstallPet(petId));
        Assert.True(Directory.Exists(victim));
    }

    [Fact]
    public void Production_container_resolves_petdex_service()
    {
        var services = new ServiceCollection();
        services.AddAutoRegistered(typeof(PetdexService).Assembly);
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IPetdexService>());
        Assert.NotNull(provider.GetRequiredService<PetdexService>());
    }

    // ── PetViewModel 卸载后的当前宠物切换 ──

    private sealed class FakeConfigService : IConfigService
    {
        public AppConfig Config { get; } = new();
        public int SaveCount { get; private set; }
        public void Save() => SaveCount++;
        public string? GetPluginValue(string key) => null;
        public void SetPluginValue(string key, string value) { }
        public void SetPluginValuesBatch(IEnumerable<KeyValuePair<string, string?>> values) { }
    }

    private sealed class ImmediateDispatcher : IDispatcherService
    {
        public bool CheckAccess() => true;
        public void Post(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());
        public Task InvokeAsync(Func<Task> action) => action();
        public Task<T> InvokeAsync<T>(Func<Task<T>> func) => func();
    }

    private sealed class FakePetdexService : IPetdexService
    {
        public List<PetDefinition> Pets { get; } = [];

        public FakePetdexService(params string[] ids)
        {
            foreach (var id in ids)
                Pets.Add(new PetDefinition { Id = $"petdex:{id}", Name = id, SpritesheetPath = $@"C:\fake\{id}.png" });
        }

        public List<string> GetInstalledPetIds() =>
            Pets.Select(p => p.Id["petdex:".Length..]).ToList();

        public PetdexManifest? LoadManifest(string petId) => null;

        public string? GetSpritesheetPath(string petId) => null;

        public PetDefinition? ToPetDefinition(string petId) =>
            Pets.FirstOrDefault(p => p.Id == $"petdex:{petId}");

        public bool UninstallPet(string petId) =>
            Pets.RemoveAll(p => p.Id == $"petdex:{petId}") > 0;
    }

    private static PetViewModel CreateViewModel(IConfigService config, IPetdexService petdex) =>
        new(config, new ImmediateDispatcher(), petdex);

    [Fact]
    public void Uninstalling_the_current_pet_switches_to_the_first_remaining_one()
    {
        var config = new FakeConfigService();
        config.Config.CurrentPetId = "petdex:kirby";
        var petdex = new FakePetdexService("kirby", "pikachu");
        var vm = CreateViewModel(config, petdex);

        Assert.True(vm.UninstallPet("petdex:kirby"));

        Assert.Equal("petdex:pikachu", vm.CurrentPet?.Id);
        Assert.Equal("pikachu", vm.PetName);
        Assert.Equal(@"C:\fake\pikachu.png", vm.SpritesheetPath);
        Assert.Equal("petdex:pikachu", config.Config.CurrentPetId);
        Assert.Single(vm.PetdexPets);
        vm.Cleanup();
    }

    [Fact]
    public void Uninstalling_another_pet_keeps_the_current_one()
    {
        var config = new FakeConfigService();
        config.Config.CurrentPetId = "petdex:kirby";
        var petdex = new FakePetdexService("kirby", "pikachu");
        var vm = CreateViewModel(config, petdex);

        Assert.True(vm.UninstallPet("petdex:pikachu"));

        Assert.Equal("petdex:kirby", vm.CurrentPet?.Id);
        Assert.Equal("kirby", vm.PetName);
        Assert.Equal("petdex:kirby", config.Config.CurrentPetId);
        vm.Cleanup();
    }

    [Fact]
    public void Uninstalling_the_last_pet_clears_the_current_pet()
    {
        var config = new FakeConfigService();
        config.Config.CurrentPetId = "petdex:kirby";
        var petdex = new FakePetdexService("kirby");
        var vm = CreateViewModel(config, petdex);

        Assert.True(vm.UninstallPet("petdex:kirby"));

        Assert.Null(vm.CurrentPet);
        Assert.Equal("", vm.PetName);
        Assert.Equal("", vm.SpritesheetPath);
        Assert.Empty(vm.PetdexPets);
        Assert.Equal("", config.Config.CurrentPetId);
        Assert.Equal("", config.Config.PetName);
        vm.Cleanup();
    }

    [Fact]
    public void Uninstalling_an_unknown_or_foreign_id_reports_false()
    {
        var config = new FakeConfigService();
        config.Config.CurrentPetId = "petdex:kirby";
        var petdex = new FakePetdexService("kirby");
        var vm = CreateViewModel(config, petdex);

        Assert.False(vm.UninstallPet("kirby"));
        Assert.False(vm.UninstallPet("petdex:ghost"));
        Assert.Equal("petdex:kirby", vm.CurrentPet?.Id);
        vm.Cleanup();
    }
}
