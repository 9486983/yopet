# yopet Plugin SDK Guide

yopet (formerly MyPersonalTool) is a cross-platform desktop pet app built with **Avalonia 12** (.NET 10, Windows / macOS / Linux).
A plugin is an independent .NET 10 class library that references `yopet.Sdk` and is hot-loaded by the host from the app's `plugins/` directory at startup.

- Source repo: `D:\A_MyFile\Backend\yopet`
  - `yopet.Sdk/` — the only assembly a plugin needs to reference (namespace `yopet.Sdk`)
  - `yopet.Core/` — shared models (`ItemType`, `LocalizedDisplay`, `PluginInfo`, etc.)
  - `plugins/<XxxPlugin>/` — built-in plugin sources, good references
  - `docs/` — design docs (`product-principles.md`, `plugin-custom-ui-guideline.md`, etc.)
  - `yopet/I18n/zh-CN.json`, `en-US.json` — unified localization key store

> ## ⚠️ Cross-Platform Requirement (Mandatory)
>
> 1. **No bare platform-specific API calls**: never directly use the Windows Registry, P/Invoke into `user32.dll` / `gdi32.dll`, or Windows-only commands such as `powershell`, `cmd.exe`, `explorer.exe`, `notepad.exe`, `shutdown` / `powercfg`, or hard-coded Windows paths.
> 2. **Prefer cross-platform solutions**: use Avalonia's built-in `Clipboard` for clipboard; use `Process.Start` with per-platform branching for opening files/directories/URLs (`open` on macOS, `explorer.exe` on Windows, etc.).
> 3. **Guard platform-specific APIs**: wrap them with `OperatingSystem.IsWindows()` / `IsMacOS()` and provide a fallback (return false or skip the feature) — never let the whole plugin fail to initialize.
> 4. **Cross-platform paths & processes**: always use `Path.Combine`; never hard-code `\`, `C:\`, `python.exe`; executable detection must cover per-platform names (`python` / `python3` / `py`, etc.).
> 5. **Degrade gracefully instead of relying on exceptions**: a platform being unavailable must be handled explicitly in code, not by letting the host catch exceptions.

---

## 1. Project Structure & Loading

```
yopet.Sdk/
├── Hosting/        PluginBase, PluginContext, PluginAttribute, PluginPermissions
├── Interfaces/     IPlugin, IPluginHost, IPluginLogger, ILocalizer, IPluginScheduler,
│                   IPluginConfig, IPluginEvents, ISession
│   └── Host/       capability view interfaces: IPluginServices, IPluginActionRegistry,
│                   IPluginConfigHost, IPetSurface, IPluginDialogHost,
│                   IPluginSessionHost, IHostSettings
├── Configuration/  PluginConfigSection / Field / FieldType / Group / Option
├── Events/         PluginEventPool, EventNames, PluginEventScope, IEventBus, NullPluginEvents
├── Files/          IFileDropHandler, FileDropContext
├── Ai/             AiProviderInfo, AiChatMessage, AiChatRequest, AiChatResult, IAiChatService
├── UI/             PluginAction, PetAnimation, ThoughtMessage, PromptDialogConfig,
│                   ListDialogConfig / ListColumn / ListRowAction / ListToolbarAction,
│                   IDialogView, DialogViewOptions, DialogChrome, AgentApprovalConfig
├── Scheduling/     NullPluginScheduler
├── Logging/        NullPluginLogger
└── Localization/   Localization
```

**Dependency chain**: plugin → `yopet.Sdk` → `yopet.Core` (`ItemType`, `LocalizedDisplay`, `PluginInfo`, etc.) + `Lang.Avalonia`.

**Loading mechanism**:
- The host scans every `*.dll` in `plugins/`; each DLL is loaded into its own collectible `AssemblyLoadContext(isCollectible: true)` (enables hot reload);
- Every non-abstract class implementing `IPlugin` in the assembly is constructed via `ActivatorUtilities` (can inject `PluginContext` and other host services) and initialized with `InitializeAsync(host)`;
- One plugin failing to initialize only affects itself (recorded in `PluginInfo.Error`);
- Plugins run in-process: **an uncaught exception can take the whole app down — always try/catch in your callbacks**.

---

## 2. Quick Start

### 2.1 Project File

```xml
<!-- plugins/MyPlugin/MyPlugin.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\yopet.Sdk\yopet.Sdk.csproj" />
    <!-- Required when writing compiled XAML / custom pages in the plugin; match the host version (12.1.4) -->
    <PackageReference Include="Avalonia" Version="12.1.4" />
    <!-- Optional: Arc control library (used by several built-in plugins) -->
    <PackageReference Include="TKCode.Arc" Version="0.4.0-preview.1" />
  </ItemGroup>
  <!-- Copy the DLL to the host's plugins/ directory after build -->
  <Target Name="CopyToPlugins" AfterTargets="Build">
    <MakeDir Directories="..\..\yopet\bin\$(Configuration)\net10.0\plugins" />
    <Copy SourceFiles="$(OutputPath)$(AssemblyName).dll"
          DestinationFolder="..\..\yopet\bin\$(Configuration)\net10.0\plugins" />
  </Target>
</Project>
```

Notes:
- The host targets `net10.0` and Avalonia **12.1.4**;
- SDK-only plugins (bubbles, actions, config, scheduling, dialogs) do not need an Avalonia reference; writing `.axaml` or `Control`-based custom pages requires an explicit `Avalonia` reference (Lang.Avalonia excludes build targets, otherwise you get `No precompiled XAML found`).

### 2.2 Minimal Plugin

```csharp
using yopet.Sdk;

namespace MyPlugin;

[Plugin("My Plugin", Version = "1.0.0", Description = "An example plugin",
    Permissions = PluginPermissions.None)]
public class MyPlugin : PluginBase
{
    // Recommended: inject PluginContext (aggregates Logger / Localizer / Scheduler / Config / Dispatcher / Events)
    public MyPlugin(PluginContext context) : base(context)
    {
    }

    public override string Name => "My Plugin";

    public override async Task InitializeAsync(IPluginHost host)
    {
        await base.InitializeAsync(host);   // stores Host; DI-injected services are kept

        host.RegisterAction(new PluginAction
        {
            Name = "Say hi",
            Emoji = "👋",
            Group = "🙋 My Plugin",
            Target = ActionTarget.ContextMenu,
            Callback = async () =>
            {
                host.ShowThought("👋 Hi!", "This is your first plugin!");
            },
        });

        Logger.Info("My plugin loaded");
    }

    public override Task CleanupAsync()
    {
        // release resources (called on host exit / before hot reload)
        return base.CleanupAsync();
    }
}
```

Legacy plugins without a DI constructor (parameterless `PluginBase` subclass) still work via `base.InitializeAsync(host)`.

---

## 3. PluginBase & PluginContext

`PluginContext` (constructor-injected):

| Member | Description |
|--------|-------------|
| `Logger` : `IPluginLogger` | Plugin-scoped logger, source defaults to plugin type name |
| `Localizer` : `ILocalizer` | Plugin-scoped localizer, key prefix auto-bound to `Localization.<Assembly>.` |
| `Scheduler` : `IPluginScheduler` | Plugin-isolated scheduler (jobId prefixed, cleaned up on unload) |
| `Config` : `IPluginConfig` | `Get` / `Set` / `SetMany` (keys kept as-is, no prefix) |
| `Dispatcher` : `IDispatcherService` | `Post(Action)` onto the UI thread |
| `Events` : `IPluginEvents` | Plugin-level event registration (auto-bound to plugin name, cleaned up on unload) |
| `Host` : `IPluginHost?` | Host interface; available right after DI construction |

Convenience members on `PluginBase` (protected):

| Member | Description |
|--------|-------------|
| `Host` : `IPluginHost?` | Available after `InitializeAsync` |
| `Logger` / `Localizer` | Same as PluginContext |
| `Scheduler` / `Config` / `Dispatcher` / `Events` | Same as PluginContext |
| `LocalizationPrefix` | Defaults to the plugin assembly name; overridable |
| `T(string key)` | Reads localized text, auto-prefixes `Localization.<prefix>.` |
| `GetConfig(key)` / `SetConfig(key, value)` / `SaveConfigValues(kv)` | Config access |
| `Post(Action)` | Marshal to UI thread |

`IPlugin` interface (for non-`PluginBase` implementations): `Name`, `Version`, `Description`, `InitializeAsync(IPluginHost)`, `CleanupAsync()`.

### Injecting other host services

Append extra parameters to the constructor; the host resolves them through `ActivatorUtilities`:

```csharp
public MyPlugin(PluginContext context, IPetdexService petdex) : base(context) { }
```

---

## 4. `[Plugin]` Attribute & Permissions

```csharp
[Plugin("Display Name", Version = "1.0.0", Description = "What it does",
    Permissions = PluginPermissions.Filesystem | PluginPermissions.Network | PluginPermissions.Ui)]
public class MyPlugin : PluginBase { }
```

`Version` defaults to `"1.0.0"`; `Description` is optional and read automatically by `PluginBase.Description`.

### PluginPermissions (`[Flags]`, declares resources outside the host)

| Permission | Meaning |
|------------|---------|
| `None` | Only host capabilities (bubbles, config, scheduler) |
| `Filesystem` | Read/write user files (drop handling, directory scans, caches) |
| `Process` | Start/stop external processes (scripts, external programs) |
| `Network` | Network access (quota queries, update checks) |
| `Clipboard` | Clipboard read/write |
| `Ui` | Open own UI (custom pages, list dialogs) |
| `Scheduler` | Register scheduled tasks / background polling |

The host performs **static metadata auditing** on the plugin DLL (reads references only, no code execution) and compares it with the declaration:
- Detected but undeclared → handled by `PluginPermissionPolicy`: `Off` (no check) / `Warn` (warn and still load — default) / `Block` (reject loading);
- Declared but unused → hint to trim the declaration;
- Results are shown in the plugin list via `LoadedPlugins` (`PluginInfo.PermissionsText`, `UndeclaredPermissionsText`).
- This is "informed + auditable", not a sandbox — declare the minimum set; if a host capability can do it, don't request `Network` / `Process`.

---

## 5. IPluginHost API Reference

> Binary compatibility note: all members are declared directly on `IPluginHost` (not on base interfaces). The capability view interfaces (`IPluginServices`, `IPluginActionRegistry`, `IPluginConfigHost`, `IPetSurface`, `IPluginDialogHost`, `IPluginSessionHost`, `IHostSettings`) are **parallel narrow interfaces** for narrow dependencies — they are NOT parents of `IPluginHost`.

### 5.1 Registering Actions

```csharp
host.RegisterAction(new PluginAction
{
    Name = "Query balance",
    Emoji = "💰",
    Description = "Query API balance",
    Group = "🔑 My Service",              // actions with the same Group fold together in the context menu
    Target = ActionTarget.ContextMenu,    // ContextMenu / RadialMenu
    Callback = async () => { /* ... */ },
    // FileCallback = async paths => { /* RadialMenu */ },
    // AcceptType = ItemType.Both,         // File / Folder / Both
    // FileExtensions = new[] { ".txt", ".md" },
    // CanActivate = true,                 // allow becoming the default drop action
    // Display = LocalizedDisplay.Of(...)  // dynamic name/group/description (refreshes on language switch)
});

host.UpdateActionName("old name", "new name");  // dynamically update a registered action's display name
```

| Target | Where it appears | Callback |
|--------|------------------|----------|
| `ActionTarget.ContextMenu` | Right-click menu on the pet | `Callback: Func<Task>` |
| `ActionTarget.RadialMenu` | Radial menu when files are dropped | `FileCallback: Func<string[], Task>` |

`PluginAction` properties: `Name`, `Emoji`, `Description`, `Group`, `Display` (`LocalizedDisplay?`), `Target`, `FileExtensions`, `AcceptType`, `Callback`, `FileCallback`, `CanActivate`.

### 5.2 Bubble Messages

```csharp
host.ShowThought("📌 Pinned", "Notepad");      // shows immediately, replaces the current bubble

host.EnqueueThought(new ThoughtMessage         // queued, never interrupts the previous one
{
    Title = "💬 First",
    Text = "Important message",
    DurationMs = 8000,                         // default 5000
});
host.ClearThoughtQueue();                      // clear pending messages
```

### 5.3 Pet Animation

```csharp
host.ShowReaction("💰", PetAnimation.Jump);    // brief emoji reaction (default Wave)

host.StartAnimation(PetAnimation.Running);     // sustained animation
host.StopAnimation();                          // back to idle
host.CancelCurrentTask();                      // cancel the current RunWithAnimation task

// Recommended: RunWithAnimation handles animation + cancellation + restore
await host.RunWithAnimation(PetAnimation.Running, async token =>
{
    for (int i = 0; i < 10; i++)
    {
        token.ThrowIfCancellationRequested();  // throws when the user cancels via the progress ring
        await Task.Delay(1000, token);
    }
});
await host.RunWithAnimation(new[] { PetAnimation.Running, PetAnimation.Wave, PetAnimation.Jump },
    async token => { /* rotate animations for long-running work */ });
```

`PetAnimation` (spritesheet row index):

| Value | Row | Meaning |
|-------|-----|---------|
| `Idle` | 0 | Idle / breathing |
| `RunningRight` | 1 | Running right (active, positive feedback) |
| `RunningLeft` | 2 | Running left (return, cancel) |
| `Wave` | 3 | Wave / greeting |
| `Jump` | 4 | Jump / surprise |
| `Failed` | 5 | Failure / frustrated |
| `Waiting` | 6 | Waiting |
| `Running` | 7 | Busy working (processing) |
| `Review` | 8 | Reviewing code (reading, analyzing) |

### 5.4 Dialogs

```csharp
// Input box: null when cancelled
string? input = await host.ShowInputDialog("Title", "Placeholder", "initial value");

// Confirm dialog: true = confirmed
bool ok = await host.ShowConfirmDialog("Confirm delete", "Are you sure?");

// Prompt / option dialog: null when cancelled; returns selected options or custom input
IReadOnlyList<string>? selected = await host.ShowPromptDialog(new PromptDialogConfig
{
    Title = "Pick an action",
    Description = "Multi-select or enter a custom answer.",
    Options =
    [
        new PromptOption { Label = "Allow once", Kind = PromptOptionKind.Primary },
        new PromptOption { Label = "Reject", Kind = PromptOptionKind.Danger },
    ],
    AllowMultiple = false,
    AllowCustom = true,
    CustomLabel = "Custom answer",
    ConfirmLabel = "Submit",
    CancelLabel = "Cancel",
});

// Custom interactive view (IDialogView<T>): returns its result, default on cancel
var chosen = await host.ShowDialogAsync(myDialogView);

// List dialog (see §7)
await host.ShowListDialog(listConfig);

// Custom page (see §8): show a Control / compiled XAML created by the plugin
await host.ShowCustomViewAsync(view, "Page title");
```

### 5.5 Config Read/Write

```csharp
host.RegisterConfig(section, Name);        // register config definition during init
host.ShowConfigDialog("my_config");        // matches Key first, then Title
string? v = host.GetConfig("key");
host.SetConfig("key", "value");
host.SaveConfigValues(new Dictionary<string, string?> { ["key"] = "value" });
host.ConfigValueChanged += (_, key) => { /* fired with the changed key after save */ };
```

### 5.6 Multi-Step Sessions (Drop Workflow)

```csharp
ISession? session = host.CurrentSession;     // active session or null
ISession s = host.StartSession("Image organizer");  // name must match the PluginAction.Name to auto-activate
```

`ISession`: `Title`, `Status` (shown in the bubble), `Progress` (0–1, -1 = indeterminate), `IsActive`, `Context` (`ConcurrentDictionary<string, object>`), `Complete()`, `Cancel()`, `OnCompleted`, `OnCancelled`.

### 5.7 Logging / Localization / Scheduler

```csharp
host.Logger.Info("info");  host.Logger.Warn("warn");  host.Logger.Debug("debug");
host.Logger.Error("error", ex);  host.Logger.LogPath = "...";  // default plugins/logs/
var sub = host.Logger.For("SubSource");

string text = host.Localizer.Get("Localization.Dialogs.Ok");

host.Scheduler.Register("job_id", "0 0 * * *", async () => { }, "description");          // cron (5-field Unix or 6/7-field Quartz)
host.Scheduler.RegisterInterval("job_id", 30, async () => { }, "description");          // seconds
host.Scheduler.RegisterInterval("job_id", TimeSpan.FromSeconds(1.5), async () => { }, "description", runImmediately: false);
host.Scheduler.RegisterOnce("job_id", TimeSpan.FromSeconds(15), async () => { }, "timeout recovery");
host.Scheduler.Pause("job_id");  host.Scheduler.Resume("job_id");
host.Scheduler.Unregister("job_id");
List<(string JobId, string Description, bool IsRunning)> jobs = host.Scheduler.GetJobs();
```

> **Mandatory**: the host uses a single built-in global scheduler (Quartz.NET has been replaced). Plugins may only access it via `host.Scheduler` or the base `Scheduler` (jobIds are auto-prefixed and cleaned up on unload). **Do not** create `Timer` / `PeriodicTimer` / `DispatcherTimer` or `Task.Delay` loops for periodic work. Brief `await Task.Delay(...)` inside a job callback for UI pacing / retry is allowed.

### 5.8 Host Appearance & State (for settings-type plugins)

```csharp
host.GetAnimationSpeedMs(); host.SetAnimationSpeedMs(120);
host.GetDarkTheme();        host.SetDarkTheme(true);
host.GetLanguage();         host.SetLanguage("en-US");   // e.g. zh-CN / en-US; raises LanguageChanged
host.GetFontFamily();       host.SetFontFamily("...");   // empty string restores default
host.LanguageChanged += (_, lang) => { };
IReadOnlyList<PluginInfo> loaded = host.LoadedPlugins;
IReadOnlyList<PluginConfigSection> sections = host.PluginConfigSections;
```

`PluginInfo`: `Name`, `Version`, `Description`, `LoadMs`, `InitMs`, `Error`, `IsHealthy`, `Permissions`, `PermissionsText`, `UndeclaredPermissions`, `UndeclaredPermissionsText`.

### 5.9 Event Pool (interaction events) & Event Bus (domain events)

```csharp
// Event pool: host-defined interaction events, registered by name (same plugin re-registering replaces the old handler;
// multiple plugins coexisting raise a conflict hint)
host.Events.Register(EventNames.PetClicked, new Action(() => { /* single click on the pet */ }));
host.Events.Register(EventNames.PetDoubleClicked, new Action(() => { }));
host.Events.Register(EventNames.PetHoverEntered, new Action(() => { }));
host.Events.Register(EventNames.PetHoverExited, new Action(() => { }));
host.Events.Unregister(EventNames.PetClicked);
host.Events.UnregisterAll();

// Strongly typed event bus: domain events with payloads, compile-time typed; subscriptions detach on unload
using var sub = host.Bus.Subscribe<PetClickedEvent>(e => { /* e.At */ });
host.Bus.Publish(new PluginWorkDoneEvent("MyPlugin", "done"));
```

`EventNames`: `PetHoverEntered` = `"pet.hover.entered"`, `PetHoverExited` = `"pet.hover.exited"`, `PetClicked` = `"pet.clicked"`, `PetDoubleClicked` = `"pet.doubleclicked"` (handler type `Action`).

Built-in bus payloads: `PetClickedEvent(DateTimeOffset At)`, `PetDoubleClickedEvent(DateTimeOffset At)`, `FilesDroppedEvent(IReadOnlyList<string> Paths, bool Handled)`, `PluginWorkDoneEvent(string PluginName, string Summary)`; plugins may define their own event record types.

### 5.10 Plugin Service Registry (share capabilities, never credentials)

```csharp
// Provider: register / unregister (unregister your own capability in Cleanup)
host.Services.Register<IAiChatService>(_aiChatService, Name);
host.Services.Unregister<IAiChatService>(Name);

// Consumer: resolve by interface; returns null when unregistered — must degrade
var ai = host.Services.Get<IAiChatService>();
bool available = host.Services.IsRegistered<IAiChatService>();
```

**AI capability contract** (`yopet.Sdk.Ai`, implemented and registered by AiQuotaPlugin / Quota Board):

```csharp
public enum AiProviderKind { Chat, Agent }
public sealed record AiProviderInfo(string Id, string Name, string Emoji, AiProviderKind Kind,
    bool Configured, IReadOnlyList<string> Models, string DefaultModel);
public sealed record AiChatMessage(string Role, string Content);
public sealed record AiChatRequest(IReadOnlyList<AiChatMessage> Messages,
    string? ProviderId = null, string? Model = null, double Temperature = 0.2, int TimeoutSeconds = 120);
public sealed record AiChatResult(bool Success, string Content, string ProviderId, string Model, string? Error = null);

public interface IAiChatService
{
    IReadOnlyList<AiProviderInfo> Providers { get; }
    Task<AiChatResult> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default);
}
```

Security contract: callers never see API keys; users can turn off "allow other plugins to call AI" in Quota Board; error messages must be sanitized; call logs must not contain message bodies or credentials; `ChatAsync` returns `Success=false` on failure rather than throwing credential exceptions. When `IAiChatService` is unavailable, degrade (offline templates / cache / read-only view).

### 5.11 File Drop Pipeline

```csharp
// New style: automatic pipeline. Dropped files run through handlers in descending Priority order;
// when no handler claims them, the host falls back to the legacy radial menu.
host.RegisterFileHandler(new MyDropHandler());

public sealed class MyDropHandler : IFileDropHandler
{
    public int Priority => 100;
    public bool CanHandle(FileDropContext context)        // fast check, no slow I/O
        => context.Extensions.Contains(".md");
    public async Task HandleAsync(FileDropContext context, CancellationToken ct)
    {
        context.State["step"] = "...";     // pass intermediate results between handlers
        // ... process context.Paths
        context.Result = "Processed 1 file";  // summary shown in the bubble
        context.Handled = true;            // true = stop the chain
    }
}
```

`FileDropContext`: `Paths`, `ItemType`, `Extensions` (lowercase with dot), `State` (`IDictionary<string, object>`), `Handled`, `Result`. Unlike `PluginAction(RadialMenu)`, the pipeline is automatic/chained while the radial menu is user-selected.

---

## 6. Configuration System

```csharp
host.RegisterConfig(new PluginConfigSection
{
    Key = "my_config",              // stable English id (ShowConfigDialog still finds it after language switch)
    Title = T("ConfigTitle"),
    Emoji = "⚙️",
    Groups = new()                  // optional field grouping
    {
        new PluginConfigGroup
        {
            Title = "Basic settings",
            Emoji = "🖥️",
            FieldKeys = { "my_name", "my_count" },   // references keys in Fields
        },
    },
    Fields = new()
    {
        new() { Key = "my_name", Label = "Name", Type = PluginConfigFieldType.String, DefaultValue = "default", Placeholder = "Enter name", Description = "Help text" },
        new() { Key = "my_count", Label = "Count", Type = PluginConfigFieldType.Number, DefaultValue = "10", MinValue = 1, MaxValue = 100 },
        new() { Key = "my_enabled", Label = "Enabled", Type = PluginConfigFieldType.Boolean, DefaultValue = "true" },
        new() { Key = "my_mode", Label = "Mode", Type = PluginConfigFieldType.Dropdown, DefaultValue = "auto",
                Options = new() { new() { Label = "Auto", Value = "auto" }, new() { Label = "Manual", Value = "manual" } } },
        new() { Key = "my_path", Label = "File path", Type = PluginConfigFieldType.FilePath, FileFilter = "Images|*.png;*.jpg|All files|*.*" },
        new() { Key = "my_dir", Label = "Folder", Type = PluginConfigFieldType.FolderPath },
        new() { Key = "my_notes", Label = "Notes", Type = PluginConfigFieldType.TextArea, TextAreaRows = 4 },
        new() { Key = "my_cron", Label = "Schedule", Type = PluginConfigFieldType.CronExpression, CronPresets = new() { new() { Label = "Hourly", Value = "0 * * * *" } } },
        new() { Key = "my_color", Label = "Color", Type = PluginConfigFieldType.Color },
    },
    Validate = values =>            // pre-save validation: empty list = pass
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(values.GetValueOrDefault("my_name"))) errors.Add("Name cannot be empty");
        return errors;
    },
    // HideFromSettings = true,     // hide from the unified settings page (e.g. internal edit forms)
}, Name);
```

Field types: `String`, `Password`, `Number`, `Boolean`, `Dropdown`, `FilePath`, `FolderPath`, `TextArea`, `CronExpression`, `Color`.
`PluginConfigSection` also has `PluginName` (filled by the host) and `HideFromSettings`.

**Stable Key matters**: `ShowConfigDialog` matches `PluginConfigSection.Key` first, then `Title`. Always set an English `Key` when registering and pass that `Key` when opening the dialog — do not build the title with runtime `T()` (after a language switch it won't match).

---

## 7. List Dialog (ListDialogConfig)

```csharp
var config = new ListDialogConfig
{
    Title = "Script Manager",
    Emoji = "🐍",
    Width = 320,                          // default 320
    LayoutMode = ListDialogLayoutMode.Table,
    EmptyTitle = "No scripts",
    EmptyDescription = "Drop a script onto the pet to add one",
    ShowSkeleton = false,                 // enable skeleton placeholders for slow I/O sources

    DataSource = () => Task.FromResult(new List<Dictionary<string, string>>
    {
        new() { ["name"] = "hello.py", ["desc"] = "Hello World", ["status"] = "🟢" },
    }),                                   // mutually exclusive with Items; DataSource wins

    Columns = new()
    {
        new() { Key = "name", Header = "Name", Width = 120 },
        new() { Key = "desc", Header = "Description", Type = ListColumnType.Editable,
                OnCellEdit = async (row, newValue) => { /* save */ } },
        new()
        {
            Key = "actions", Header = "Actions", Type = ListColumnType.Action,
            RowActions = new()
            {
                new() { Label = "Run", Emoji = "▶", Callback = row => { /* row["name"] */ return Task.CompletedTask; } },
                new()
                {
                    Label = "More", Emoji = "⚙️", Type = ListRowActionType.Dropdown,
                    Children = new()
                    {
                        new() { Label = "Edit", Emoji = "📝", Callback = async row => { } },
                        new() { Label = "Delete", Emoji = "🗑", Callback = async row => { } },
                    },
                },
            },
        },
    },
    ToolbarActions = new()
    {
        new() { Label = "Refresh", Emoji = "🔄", Callback = async () => { config.NotifyDataChanged(); return; } },
    },
};

await host.ShowListDialog(config);
```

- Column types: `ListColumnType.Text` / `Editable` / `Action`; `Width = double.NaN` means auto width.
- Row actions: `ListRowAction` supports `Compact` (icon only), `Type = Button / Dropdown`, `Children`, `Tooltip`.
- Toolbar: `ListToolbarAction` supports `Type = Button / Dropdown`, `IsPrimary`, `Children`, `Callback`.
- Data changes: call `config.NotifyDataChanged()` from any thread to refresh the list.
- Card grid: `LayoutMode = ListDialogLayoutMode.CardGrid`, `CardTextKey`, `CardFallbackEmoji`, `CardImageProvider = row => path`, `OnCardClick = async row => true/false` (true = close and select).

---

## 8. Plugin Custom Pages (compiled XAML or code-built Control)

```csharp
// The page is created by the plugin; the host only displays it. Clicking outside closes it.
await host.ShowCustomViewAsync(new MyPanel(), "My Panel");
await host.ShowCustomViewAsync(view, null);   // pass null when the page has its own title
```

Constraints (see `docs/plugin-custom-ui-guideline.md`):
- Plugin pages inherit `yopet.UI.Components.YopetPageView` (a `UserControl` subclass) instead of `UserControl`: default width is 300 DIP, fonts follow `AppFontFamily`, and icon-button/font-size/spacing conventions live in the base class, so pages no longer write `Width = 300`; override `PageWidth` / `PageHeight` only when a different size is needed. For `.axaml` pages use `<ui:YopetPageView xmlns:ui="clr-namespace:yopet.UI.Components;assembly=yopet.UI">` as the root;
- All sizes are in DIP and DPI scaling is handled by Avalonia (`app.manifest` declares PerMonitorV2); the base class clamps max width/height to the screen work area;
- The plugin csproj **must explicitly reference `Avalonia` (12.1.4)** so `.axaml` gets compiled;
- The host does not load plugin resources via `avares://`; page instances are created by plugin factory methods;
- Release page references after closing; otherwise hot reload unload times out.

Custom interactive views can implement `IDialogView<T>` and use `host.ShowDialogAsync<T>(dialog)`:

```csharp
public interface IDialogView
{
    Control View { get; }
    DialogViewOptions Options { get; }
    void Cancel();
}
public interface IDialogView<T> : IDialogView
{
    Task<T?> Result { get; }
}
public sealed class DialogViewOptions { public bool ShowClose { get; init; } = true; public Func<double>? BottomInset { get; init; } }
```

`DialogChrome` provides attached properties (`Inset`, `HostDragBar`, `CloseTop`, `ButtonInset`) to align custom view headers with the host close button. `AgentApprovalConfig` is the model for permission approval dialogs.

---

## 9. Localization (i18n)

- Keys live in the host `yopet/I18n/`: `zh-CN.json`, `en-US.json` — new keys must be added to **both**;
- Key naming: `Localization.<PluginName>.<Category>.<Name>`, e.g. `Localization.SettingPlugin.AutoStart.Label`;
- **Never** create separate language files inside a plugin: Lang.Avalonia merges by `cultureName` with overwrite semantics;
- `PluginBase.T("Name")` auto-prefixes `Localization.<Assembly>.`; outside `PluginBase` use the injected `ILocalizer.Get("Localization....")`; static/UI classes may use the process-level `Localization.T(key)`;
- Do not access static `I18nManager` directly;
- For action names that must refresh on language switch, use `PluginAction.Display = LocalizedDisplay.Of(name: () => T("..."), group: ..., description: ...)` (evaluated per render, falls back to the static strings when null).

---

## 10. Built-in Plugin References (`plugins/`)

| Plugin | Highlights |
|--------|------------|
| `TodoPlugin/` | Custom pages via `ShowCustomViewAsync`, `host.Services.Get<IAiChatService>()`, config, complex lists |
| `AiQuotaPlugin/` | Quota board, `IAiChatService` provider (`Services.Register`), scheduling, network |
| `AutomationPlugin/` | Multi-module plugin, list dialog with dropdown actions, config groups, jobs, process/script execution |
| `AgentHooksPlugin/` | `ShowDialogAsync` + `IDialogView<T>`, `ShowCustomViewAsync`, list refresh |
| `EbookReaderPlugin/` | Custom pages, file reading |
| `HealthReminder/` | Scheduler, config change listener, simplest plugin structure |
| `SettingPlugin/` | Unified settings page (`ShowCustomViewAsync`), host appearance APIs |
| `SystemUsagePlugin/` | Event pool `Events.Register(EventNames.PetHoverEntered, ...)`, hover display |

---

## 11. Best Practices & Pitfalls

**Development**
1. **Use `RunWithAnimation`** instead of manual `StartAnimation` / `StopAnimation`; check `token.ThrowIfCancellationRequested()` in loops;
2. **Give config fields sensible defaults** so the plugin works unconfigured; subscribe to `ConfigValueChanged` for instant effect;
3. **Use `EnqueueThought`** for multiple messages so they don't overwrite each other;
4. **Inject `PluginContext`** in the constructor and use base `Logger` / `Localizer` / `Scheduler` / `Config` / `Dispatcher` / `Events`;
5. **Long tasks** show progress/status and allow cancellation;
6. **Register config with a stable `Key`** and use it for `ShowConfigDialog`;
7. **Always use `Scheduler`** for timed work (never create Timers);
8. **Share capabilities, not credentials** (`host.Services`); degrade when unavailable;
9. **`Events` / `Bus` subscriptions** detach automatically on unload; release other resources in `CleanupAsync`;
10. **Always try/catch callbacks** — plugins run in-process and an exception can crash the app.

**Product principles** (`docs/product-principles.md`, acceptance requirements)
- Visible settings fields ≤ 5; the rest use defaults; plain language; empty states tell users the next step;
- Shared capabilities need a user switch and a clear impact; no secrets in UI / logs / bubbles / errors;
- Network/AI failures must degrade to local logic and tell the user;
- Write data via temp file + atomic replace so failures never corrupt existing data;
- All UI copy available in both Chinese and English.

**Compatibility pitfalls**
- New `IPluginHost` members must be declared on the interface itself; never move old members to a base interface (breaks compiled plugins with `Method not found`);
- Match the host's Avalonia / Arc versions (currently Avalonia 12.1.4, Arc 0.4.0-preview.1);
- Plugin DLLs go into `yopet/bin/<Config>/net10.0/plugins/`; every `IPlugin` class in a DLL is loaded.
