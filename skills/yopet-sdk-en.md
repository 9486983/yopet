# yopet Plugin SDK Guide

yopet (formerly MyPersonalTool) is a cross-platform desktop pet app built with **Avalonia 12** (.NET 10, Windows / macOS / Linux).
A plugin is an independent .NET 10 class library that references `yopet.Sdk` and is hot-loaded by the host from the app's `plugins/` directory at startup.

- Source repo: `D:\A_MyFile\Backend\yopet`
  - `yopet.Sdk/` — the only assembly a plugin needs to reference (namespace `yopet.Sdk`)
  - `yopet.Core/` — shared models (`ItemType`, `LocalizedDisplay`, `PluginInfo`, etc.)
  - `plugins/<XxxPlugin>/` — built-in plugin sources, good references
  - `docs/` — design docs (`product-principles.md`, `plugin-custom-ui-guideline.md`, etc.)
  - `yopet/I18n/zh-CN.json`, `en-US.json` — unified localization key store

> **Doc snapshot: 2026-12-21**. Covers `IPluginCatalog`, `[McpAction]` / `[McpParameter]`, `ActionTarget.Api`, `PluginPlatforms`, `PluginBase.InvokeAsync`, and the MCP gateway (now inside `plugins/AgentHubPlugin`'s Gateway module). When the SDK changes, the source in `yopet.Sdk/` wins — update this doc in the same change.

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
├── Hosting/        PluginBase, PluginContext, PluginAttribute, PluginPermissions, PluginPlatforms
├── Interfaces/     IPlugin, IPluginHost, IPluginLogger, ILocalizer, IPluginScheduler,
│                   IPluginConfig, IPluginEvents, ISession, IPluginCatalog
│   └── Host/       narrow capability views: IPluginServices, IPluginActionRegistry,
│                   IPluginConfigHost, IPetSurface, IPluginDialogHost,
│                   IPluginSessionHost, IHostSettings, IPluginServiceRegistry
├── Configuration/  PluginConfigSection / Field / FieldType / Group / Option
├── Events/         PluginEventPool, EventNames, PluginEventScope, IEventBus, NullPluginEvents
├── Files/          IFileDropHandler, FileDropContext
├── Ai/             AiProviderInfo, AiChatMessage, AiChatRequest, AiChatResult, IAiChatService
├── UI/             PluginAction, PluginActionParameter, McpActionAttribute / McpParameterAttribute,
│                   PetAnimation, ThoughtMessage, PromptDialogConfig, AgentApprovalConfig,
│                   ListDialogConfig / ListColumn / ListRowAction / ListToolbarAction,
│                   IDialogView, DialogViewOptions, DialogChrome, NullDispatcherService
├── Scheduling/     NullPluginScheduler
├── Logging/        NullPluginLogger
└── Localization/   Localization, NullLocalizer
```

Every interface ships with a null implementation (`NullPluginLogger` / `NullLocalizer` / `NullPluginScheduler` / `NullPluginConfig` / `NullPluginEvents` / `NullDispatcherService`): when the host isn't wired yet, in unit tests, or with a parameterless `PluginBase`, they are used instead of throwing null references.

**Dependency chain**: plugin → `yopet.Sdk` → `yopet.Core` (`ItemType`, `LocalizedDisplay`, `PluginInfo`, etc.) + `Lang.Avalonia`.

**Loading mechanism**:
1. The host scans every `*.dll` in `plugins/`; each DLL is loaded into its own collectible `AssemblyLoadContext(isCollectible: true)` (enables hot reload);
2. Every non-abstract class implementing `IPlugin` goes through two admission gates **before** instantiation:
   - **Platform check**: `[Plugin(SupportedPlatforms = ...)]` does not include the current platform → the type is skipped (not instantiated) and recorded as rejected;
   - **Permission audit**: the DLL's reference metadata (no code execution) is compared with `[Plugin(Permissions = ...)]`; policy `Block` rejects a plugin with undeclared permissions, `Warn` (default) only logs a warning;
3. The instance is created with `ActivatorUtilities` (constructor parameters may inject `PluginContext`, the narrow SDK interfaces, and host DI services such as `IPluginCatalog`);
4. Methods marked **`[McpAction]`** on the instance are scanned and wrapped as `PluginAction(Target = Api)` registered into the unified catalog (before `InitializeAsync`);
5. `InitializeAsync(host)` is called;
6. If no type in a DLL passes admission (platform mismatch / permission rejection / construction failure), its ALC is unloaded; such plugins show up in `IPluginCatalog.GetPlugins()` as `rejected:<name>` with `IsHealthy=false`.

One plugin failing to initialize only affects itself (recorded in `PluginInfo.Error`). Plugins run in-process: **an uncaught exception can take the whole app down — always try/catch in your callbacks**.

---

## 2. Quick Start

### 2.1 Project File

In-repo plugins (`plugins/<XxxPlugin>/`) are covered by the **centralized build pipeline** — the csproj only lists extra references:

```xml
<!-- plugins/MyPlugin/MyPlugin.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <!-- Only needed for custom pages / compiled XAML; versions come from Directory.Packages.props (never write Version) -->
    <PackageReference Include="Avalonia" />
    <!-- Optional: Arc control library / host UI base classes (YopetPageView lives in yopet.UI) -->
    <PackageReference Include="TKCode.Arc" />
    <ProjectReference Include="..\..\yopet.UI\yopet.UI.csproj" />
  </ItemGroup>
</Project>
```

Provided automatically by repo-level config — **do not repeat per plugin**:

| Convention | Source | Notes |
|------------|--------|-------|
| `TargetFramework=net10.0`, `ImplicitUsings`, `Nullable`, `LangVersion=latest`, `Deterministic` | root `Directory.Build.props` | shared by the whole solution |
| Package versions (Avalonia 12.1.4, TKCode.Arc 0.4.0-preview.1, …) | root `Directory.Packages.props` | central package management; csproj writes `PackageReference` without `Version` |
| `yopet.Sdk` project reference, `CopyLocalLockFileAssemblies=true`, `IsYopetPlugin=true`, `YopetPluginsOutputDir` | `plugins/Directory.Build.props` | applies to everything under `plugins/` |
| Copy `$(OutputPath)$(AssemblyName).dll` to `yopet/bin/$(Configuration)/net10.0/plugins/` after build | `plugins/Directory.Build.targets` | set `SkipPluginCopy=true` to opt out |

Notes:
- The host targets `net10.0` and Avalonia **12.1.4**;
- SDK-only plugins (bubbles, actions, config, scheduling, dialogs) do not need an Avalonia reference; writing `.axaml` or `Control`-based custom pages requires an explicit `Avalonia` reference (Lang.Avalonia excludes build targets, otherwise you get `No precompiled XAML found`);
- **Assembly name = plugin ID**: `IPluginCatalog`'s `PluginId`, the default localization prefix `Localization.<Assembly>.` and the scheduler jobId scope are all derived from it (folder name matches assembly name by default) — renaming means changing the ID and the i18n prefix;
- Add new plugins to the `Plugins` solution folder in `yopet.sln` so they build with the solution;
- Out-of-repo plugins must spell everything out themselves: `TargetFramework=net10.0`, `ProjectReference yopet.Sdk`, `Avalonia 12.1.4` (if XAML), and their own copy step.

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
| `InvokeAsync(Action)` / `InvokeAsync<T>(Func<T>)` / `InvokeAsync(Func<Task>)` / `InvokeAsync<T>(Func<Task<T>>)` | Run on the UI thread and await (the awaitable twin of `Post`, forwards to `Dispatcher.InvokeAsync`) |

`IPlugin` interface (for non-`PluginBase` implementations): `Name`, `Version`, `Description`, `InitializeAsync(IPluginHost)`, `CleanupAsync()`.

> Scope details: the scheduler's jobId isolation prefix uses the **plugin type name** (`{TypeName}:jobId`), the localization prefix uses the **assembly name**, and the event scope (`Events`) is owned by the plugin type name. The host cleans up those `Events` / `Scheduler` registrations on unload.

### Injecting other host services

Append extra parameters to the constructor; the host resolves them through `ActivatorUtilities`. `PluginServiceProvider` returns plugin-scoped instances for the types below and **falls through to the root container for everything else** (e.g. `IPluginCatalog`):

| Constructor parameter type | Instance |
|----------------------------|----------|
| `PluginContext` | Aggregated context (Logger / Localizer / Scheduler / Config / Dispatcher / Events / Host) |
| `IPluginLogger` / `ILocalizer` / `IPluginScheduler` / `IPluginConfig` / `IDispatcherService` / `IPluginEvents` / `IEventBus` | Plugin-scoped (prefixed jobIds, subscriptions detach on unload) |
| `IPluginHost` | Host facade (`PluginHostImpl`, also implements `IPluginCatalog` and the capability views) |
| `IPluginCatalog` and other root-container services | Host singletons (see §5.13) |

```csharp
public MyPlugin(PluginContext context, IPetdexService petdex) : base(context) { }

// When you need the unified plugin catalog (e.g. Agent Hub's MCP module):
public AgentHubPlugin(PluginContext context, IPluginCatalog catalog) : base(context) { }
```

---

## 4. `[Plugin]` Attribute & Permissions

```csharp
[Plugin("Display Name", Version = "1.0.0", Description = "What it does",
    Permissions = PluginPermissions.Filesystem | PluginPermissions.Network | PluginPermissions.Ui,
    SupportedPlatforms = PluginPlatforms.Windows | PluginPlatforms.MacOS)]
public class MyPlugin : PluginBase { }
```

`Version` defaults to `"1.0.0"`; `Description` is optional and read automatically by `PluginBase.Description`.

### SupportedPlatforms (`[Flags]`, declares supported OS platforms)

| Value | Meaning |
|-------|---------|
| `Windows` / `MacOS` / `Linux` | The matching platform (combinable) |
| `All` | All three (**default**, keeps legacy plugins without a declaration loading) |
| `None` | No platform at all (never loads) |

- The host checks `SupportedPlatforms.SupportsCurrent()` **before** instantiating; if the current platform is not in the set the type is skipped and recorded as rejected (with the reason visible through `IPluginCatalog`);
- Declare it **explicitly** for new plugins: use `PluginPlatforms.Windows` etc. when the plugin genuinely depends on platform-only paths/commands; use `All` only for portable code (`AgentHubPlugin` is `All`; its Reasonix hook installer is PowerShell-only and is guarded at runtime with `OperatingSystem.IsWindows()`);
- Helpers: `PluginPlatformsExtensions.Current`, `declared.Supports(platform)`, `declared.SupportsCurrent()`, `ToDisplayString()`;
- Relation to the cross-platform rule: if you can guard with `OperatingSystem.IsXxx()` and degrade, keep `All`; narrow the declaration only when the **whole plugin** cannot live without a platform.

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
    Key = "query_balance",               // stable action ID (for Agent / MCP); falls back to Name when empty
    Name = "Query balance",
    Emoji = "💰",
    Description = "Query API balance",
    Group = "🔑 My Service",              // actions with the same Group fold together in the context menu
    Target = ActionTarget.ContextMenu,    // ContextMenu / RadialMenu / Api
    Callback = async () => { /* ... */ },
    // FileCallback = async paths => { /* RadialMenu */ },
    // AcceptType = ItemType.Both,         // File / Folder / Both
    // FileExtensions = new[] { ".txt", ".md" },
    // CanActivate = true,                 // allow becoming the default drop action
    // Display = LocalizedDisplay.Of(...)  // dynamic name/group/description (refreshes on language switch)
    // PluginId = "MyPlugin",              // owning plugin ID; usually left empty (inferred from the callback's assembly)
    // Parameters = new[] { new PluginActionParameter("account", "string", "Account name", Required: false) },
    // InvokeCallback = async args => { /* invoked with arguments via IPluginCatalog */ return "Balance 12.3"; },
});

host.UpdateActionName("old name", "new name");  // dynamically update a registered action's display name
```

| Target | Where it appears | Callback |
|--------|------------------|----------|
| `ActionTarget.ContextMenu` | Right-click menu on the pet | `Callback: Func<Task>` |
| `ActionTarget.RadialMenu` | Radial menu when files are dropped | `FileCallback: Func<string[], Task>` |
| `ActionTarget.Api` | **Not in any menu** — only in the unified catalog for Agent / MCP / other plugins via `IPluginCatalog` | `InvokeCallback: Func<IReadOnlyDictionary<string, string?>, Task<string?>>` |

`PluginAction` properties: `Key`, `PluginId`, `Name`, `Emoji`, `Description`, `Group`, `Display` (`LocalizedDisplay?`), `Target`, `FileExtensions`, `AcceptType`, `Callback`, `FileCallback`, `Parameters` (`IReadOnlyList<PluginActionParameter>?`), `InvokeCallback`, `CanActivate`.

- `PluginActionParameter(Name, Type = "string", Description = "", Required = false, DefaultValue = null)` feeds the Agent / MCP argument schema;
- `InvokeCallback` returns readable result text (empty = success with no extra info); throw on failure and the host turns it into `PluginActionResult(Ok=false, Message=exception message)`;
- Invocation fallback order through `IPluginCatalog`: `InvokeCallback` → (`RadialMenu`) `FileCallback` → `Callback`;
- To expose a method to the Agent with zero registration code, use `[McpAction]` (see §5.12) instead of hand-writing `RegisterAction`.

### 5.2 Bubble Messages

```csharp
host.ShowThought("📌 Pinned", "Notepad");      // shows immediately, replaces the current bubble
host.ShowThought("⚠️ Important", "Must see now", prioritize: true); // jump queue: default false; true interrupts a non-interactive bubble/pending text (never an approval dialog)

host.EnqueueThought(new ThoughtMessage         // queued, never interrupts the previous one
{
    Title = "💬 First",
    Text = "Important message",
    DurationMs = 8000,                         // default 5000
});
host.ClearThoughtQueue();                      // clear pending messages

// Custom bubble content: embed any Avalonia control inside the pet bubble (keeps its width), optionally auto-dismiss
// Create the control on the UI thread (plugins can use `await InvokeAsync(() => BuildCard())`);
// If an interactive dialog bubble (approval/confirm) is active, this call is ignored so it never interrupts the user.
host.ShowBubbleContent(cardControl, "📊 Quota", TimeSpan.FromSeconds(8)); // default prioritize=false: queued after the current bubble
host.ShowBubbleContent(cardControl, "📊 Quota", TimeSpan.FromSeconds(8), prioritize: true); // user-triggered jump queue (never interrupts interactive bubbles)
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
// Option A (recommended): PluginBase.Events, type IPluginEvents — already bound to the plugin name, auto-unregistered on unload
// The third argument declares the effect channel for conflict detection:
//   EventChannelCatalog.UiBubble (exclusive, foreground bubble display)
//   EventChannelCatalog.BackgroundAction (additive, background script/task)
Events.Register(EventNames.PetClicked, new Action(() => { /* single click on the pet */ }), EventChannelCatalog.UiBubble);
Events.Register(EventNames.PetDoubleClicked, new Action(() => { }));
Events.Register(EventNames.PetHoverEntered, new Action(() => { }), EventChannelCatalog.UiBubble);
Events.Register(EventNames.PetHoverExited, new Action(() => { }), EventChannelCatalog.UiBubble);
Events.Unregister(EventNames.PetClicked);
Events.UnregisterAll();

// Option B: talk to the pool directly via host.Events (type PluginEventPool) — you must pass the plugin name explicitly
host.Events.Register(Name, EventNames.PetHoverEntered, new Action(() => { }), EventChannelCatalog.UiBubble);
host.Events.Unregister(Name, EventNames.PetHoverEntered);
IReadOnlyList<(string PluginName, Delegate Handler)> handlers = host.Events.GetHandlers(EventNames.PetClicked);
host.Events.Publish(EventNames.PetClicked);                // calls every Action subscriber in order
string merged = host.Events.InvokeCombinedText(EventNames.PetHoverEntered);  // joins every Func<string> result
IReadOnlyList<PluginEventConflict> conflicts = host.Events.GetConflicts();   // current conflict snapshot
host.Events.ConflictsChanged += (_, e) => { /* e.Conflicts: event + channel + plugins; host localizes the text */ };

// Strongly typed event bus: domain events with payloads, compile-time typed
using var sub = host.Bus.Subscribe<PetClickedEvent>(e => { /* e.At */ });   // host.Bus is the root bus — dispose it yourself
host.Bus.Publish(new PluginWorkDoneEvent("MyPlugin", "done"));
```

> Scope reminder: the constructor-injected `IEventBus` is **plugin-scoped** (subscriptions are owned by this plugin and removed on unload) — prefer it; `host.Bus` is the root bus (subscriptions are not owned), so hold the `IDisposable` in a `using`.

`EventNames`: `PetHoverEntered` = `"pet.hover.entered"`, `PetHoverExited` = `"pet.hover.exited"`, `PetClicked` = `"pet.clicked"`, `PetDoubleClicked` = `"pet.doubleclicked"` (handler type `Action`). Pool rules: the same plugin re-registering the same event silently replaces the old handler; multiple plugins on the same event are combined in registration order; conflicts are decided by **same event + same exclusive effect channel** (`EventChannelCatalog`: `UiBubble` exclusive, `BackgroundAction` additive; an omitted channel falls back to the conservative `generic` exclusive channel). Conflict changes are published as a structured snapshot via `ConflictsChanged`; the host localizes the message — the SDK no longer embeds UI text. Event/channel display metadata lives in `EventCatalog` / `EventChannelCatalog`.

Built-in bus payloads: `PetClickedEvent(DateTimeOffset At)`, `PetDoubleClickedEvent(DateTimeOffset At)`, `FilesDroppedEvent(IReadOnlyList<string> Paths, bool Handled)`, `PluginWorkDoneEvent(string PluginName, string Summary)`; plugins may define their own event record types.

### 5.10 Plugin Service Registry (share capabilities, never credentials)

```csharp
// Provider: register / unregister (unregister your own capability in Cleanup)
// Use a STABLE owner string (assembly-name constant), never a localized Name — otherwise a language switch leaks the registration
const string Owner = "MyPlugin";
host.Services.Register<IAiChatService>(_aiChatService, Owner);
host.Services.Unregister<IAiChatService>(Owner);   // only unregisters if the current implementation is still owned by Owner

// Consumer: resolve by interface; returns null when unregistered — must degrade
var ai = host.Services.Get<IAiChatService>();
bool available = host.Services.IsRegistered<IAiChatService>();
```

**AI capability contract** (`yopet.Sdk.Ai`, implemented and registered by AgentHubPlugin — Agent Hub's quota module, formerly AiQuotaPlugin):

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

Providers are **data-driven** (Agent Hub · quota module): `%APPDATA%\yopet\ai-providers.json` (a commented template is generated on first launch) can add / field-override / `disabled`-disable AI providers — `kind=http` runs through the generic `HttpChatProvider` (OpenAI-compatible client), `kind=agent` through the generic `CliChatProvider` (local CLI subprocess). Credentials support `config:key` / `env:VAR` / `auth:file#a.b` / a literal key. Built-ins keep only `opencode-go` / `deepseek` / `agent` plus auto-detected entries for `claude` / `codex` / `gemini` / `opencode` (`detect: command:xxx` / `path:~/xxx`) — adding a provider needs no code change.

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

### 5.12 Declarative Agent / MCP Actions (`[McpAction]`)

Put it on a plugin method and the host scans it before `InitializeAsync`, registering it as a `PluginAction(Target = Api)` in `IPluginCatalog` for Agent / MCP calls. It never appears in the right-click or radial menu and needs **no manual `RegisterAction`**.

```csharp
using yopet.Sdk;

public class MyPlugin : PluginBase
{
    public MyPlugin(PluginContext context) : base(context) { }

    [McpAction("set_shutdown", Name = "Schedule shutdown", Description = "Shut the computer down after N minutes", Emoji = "⏻")]
    public async Task<string> SetShutdownAsync(
        [McpParameter("Delay in minutes")] int minutes,
        [McpParameter("Optional reason")] string? reason = null,
        CancellationToken cancellationToken = default)
    {
        // ... do the work
        return $"Shutdown scheduled in {minutes} minute(s)";
    }
}
```

| Rule | Details |
|------|---------|
| Method | Instance or static, public or non-public; sync or async |
| Return value | `void` / `Task` (no extra info), `string` / `Task<string?>` / `ValueTask<string?>` (returned as the result text); other values are returned via `ToString()` |
| Argument binding | By parameter name from the `arguments` dictionary (case-insensitive); missing + default → default; nullable/reference → null; otherwise throws "missing required argument" |
| Parameter types | `string` / `bool` (also accepts `1`/`0`) / integers & floats / enums (case-insensitive) / `Guid` / `string[]` (JSON array, or newline / semicolon / pipe separated) / nullable wrappers |
| `CancellationToken` | Injected as `CancellationToken.None`; not in the schema, never required |
| `[McpAction(key)]` | Stable action ID, defaults to the method name; `Name` falls back to `Key`; `Description` is what the Agent reads to pick the tool; `Emoji` optional |
| `[McpParameter("description")]` | Argument description, goes into the schema to help the Agent fill it correctly |
| Generated descriptor | `Target = ActionTarget.Api`, `PluginId = assembly name`, `Parameters = inferred PluginActionParameter[]` (types `boolean` / `integer` / `number` / `array` / `string`, `Required` and `DefaultValue` filled in) |
| Calling thread | `Api` actions invoked via `IPluginCatalog` run **on the caller's thread** (not marshalled to UI); use `Dispatcher.InvokeAsync` yourself if you touch UI |
| Failure | Exception → `PluginActionResult(Ok=false, Message=exception message)`; never escapes |
| Lifecycle | Rescanned on every initialization (including hot reload); no need to unregister in `CleanupAsync` |

> Do not put both `[McpAction]` and a manual `RegisterAction` on the same action (duplicate actions make invocation fail with "matched multiple implementations").

### 5.13 Unified Plugin Catalog (`IPluginCatalog`)

A read-only plugin directory + action invocation service provided by the host (`PluginHostImpl` / `HostPluginCatalog`, root-container singleton). Inject it via the constructor:

```csharp
public class MyPlugin : PluginBase
{
    private readonly IPluginCatalog _catalog;
    public MyPlugin(PluginContext context, IPluginCatalog catalog) : base(context) => _catalog = catalog;
}
```

```csharp
// Record types
public sealed record PluginDescriptor(string Id, string Name, string Version, string Description,
    bool IsHealthy, string? Error, int ActionCount);
public sealed record PluginActionDescriptor(string PluginId, string PluginName, string Id, string Name,
    string Description, string Target, string Group, string Emoji, bool AcceptsArguments,
    IReadOnlyList<PluginActionParameter> Parameters);
public sealed record PluginActionResult(bool Ok, string Message);

public interface IPluginCatalog
{
    IReadOnlyList<PluginDescriptor> GetPlugins();
    IReadOnlyList<PluginActionDescriptor> GetActions(string? plugin = null);
    Task<PluginActionResult> InvokeActionAsync(string action, string? plugin = null,
        IReadOnlyDictionary<string, string?>? arguments = null, CancellationToken cancellationToken = default);
}
```

Semantics:

- `GetPlugins()`: loaded plugins plus rejected ones (`Id = "rejected:<name>"`, `IsHealthy = false`, `Error` holds the reason); `ActionCount` counts by the **owning assembly name**;
- `GetActions(plugin)`: `plugin` accepts a plugin ID (assembly name) or display name, case-insensitive; empty/null returns everything. `Target` is serialized as `context_menu` / `radial_menu` / `api`; `Id` = `PluginAction.Key ?? Name`; radial actions without a `files` parameter get a required `files` appended (newline/semicolon/pipe separated, or a JSON string array); `AcceptsArguments` = has `InvokeCallback` or any parameters;
- `InvokeActionAsync(action, plugin, arguments, ct)`: filter by plugin first (ID or name), then match the action by `Key ?? Name` or `Name`, case-insensitive:
  - plugin not found → returns the available plugin list; action not found → returns the available action list; ambiguous action → asks for `plugin`;
  - `InvokeCallback` first, then the radial `FileCallback` (via `files`), then the parameterless `Callback`;
  - `Target = Api` runs on the calling thread; every other target is marshalled to the UI thread through the host `IDispatcherService`;
  - every error collapses into `PluginActionResult(false, message)`, never thrown;
- Other plugins can call it directly (no MCP needed); Agent Hub's MCP module is its first consumer.

**MCP gateway (`plugins/AgentHubPlugin/Modules/Gateway`, formerly `McpPlugin`)**: wraps `IPluginCatalog` as MCP tools — the generic trio `list_plugins`, `list_actions {plugin?}`, `invoke_action {plugin?, action, arguments?}` plus Agent Hub's own `get_quota` (subscription summary) and `get_agent_status` (whether each agent is enabled / running / working); plugin Api actions declared with `[McpAction]` (automation `list_program_rules` / `run_program_rule` / `run_script`, todo `list_todos` / `add_todo` / `update_todo` / `delete_todo`, settings `get_settings` / `set_setting`) automatically appear in `list_actions` and are callable through `invoke_action` — over local HTTP Streamable JSON-RPC (`POST http://127.0.0.1:<port>/mcp`, `GET /health` for health checks; port defaults to `5188`, overridable via env `YOPET_MCP_PORT` or config key `mcp_port`; config key `hub_mcp_enabled=false`, or the legacy `mcp_enabled=false`, turns the whole service off). The protocol layer supports `initialize`, `ping`, `tools/list`, `tools/call` and notifications (no id → HTTP 202). After the MCP server starts, `AlmaMcpRegistration` writes `http://127.0.0.1:<port>/mcp` (`transport: streamable-http`) into Alma's `~/.config/alma/mcp.json` (only the `mcpServers.yopet` entry; backs up to `.yopet.bak`, preserves other entries; skips when the directory is absent or the JSON is invalid) and refreshes Alma's MCP client through `/api/mcp-servers` when Alma is running, so yopet appears in Alma's MCP settings; if Alma is not running it picks the entry up on next start.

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
public enum DialogPresentation { Window, Bubble } // Window = default separate popup; Bubble = embed in the pet bubble
public sealed class DialogViewOptions { public bool ShowClose { get; init; } = true; public Func<double>? BottomInset { get; init; } public DialogPresentation Presentation { get; init; } public string? BubbleTitle { get; init; } }
```

`DialogChrome` provides attached properties (`Inset`, `HostDragBar`, `CloseTop`, `ButtonInset`) to align custom view headers with the host close button. With `Presentation = DialogPresentation.Bubble` no separate window is opened: `IDialogView.View` is embedded directly in the pet bubble (the bubble becomes a generic content host, yields its text area, and keeps its original width; `ShowClose`/`BottomInset` do not apply; replacing existing content cancels the previous dialog). When `BubbleTitle` is set, the bubble's native title row displays it (independent from thought-bubble titles, same font/position as the original bubble) — don't draw another title inside the view. `AgentApprovalConfig` is the model for permission approval dialogs; the host does not ship a fixed approval view — plugins implement `IDialogView<string?>` themselves (see `plugins/AgentHubPlugin/Modules/Hooks/Views/AgentApprovalView.cs`, shown inside the bubble).

---

## 9. Localization (i18n)

- Keys live in the host `yopet/I18n/`: `zh-CN.json`, `en-US.json` — new keys must be added to **both**;
- Key naming: `Localization.<PluginName>.<Category>.<Name>`, e.g. `Localization.SettingPlugin.AutoStart.Label`;
- **Never** create separate language files inside a plugin: Lang.Avalonia merges by `cultureName` with overwrite semantics;
- `PluginBase.T("Name")` auto-prefixes `Localization.<Assembly>.`; outside `PluginBase` use the injected `ILocalizer.Get("Localization....")`; static/UI classes may use the process-level `Localization.T(key)`;
- When one assembly hosts several modules (or keeps a legacy key prefix), take a sub-localizer with `ILocalizer.For("Localization.OldPrefix")` instead of relying on the default prefix;
- Do not access static `I18nManager` directly;
- For action names that must refresh on language switch, use `PluginAction.Display = LocalizedDisplay.Of(name: () => T("..."), group: ..., description: ...)` (evaluated per render, falls back to the static strings when null);
- The Agent / MCP sees `PluginAction.Key` (not the localized name) — keep `Key` stable English; the `Name` / `Description` of `[McpAction]` are read by the Agent directly, so write short meaningful phrases (or `T(...)` for the current language).

---

## 10. Built-in Plugin References (`plugins/`)

| Plugin | Highlights |
|--------|------------|
| `TodoPlugin/` | Custom pages via `ShowCustomViewAsync`, `host.Services.Get<IAiChatService>()`, config, complex lists |
| `AutomationPlugin/` | Multi-module plugin, list dialog with dropdown actions, config groups, jobs, process/script execution |
| `AgentHubPlugin/` | Agent Hub (former `AgentHooksPlugin` + `AiQuotaPlugin` + `McpPlugin` merged): three-tab `ShowCustomViewAsync` page, `ShowPromptDialog` (permission / questions), `ConfigValueChanged` provider toggles, `IAiChatService` provider (`Services.Register` with a stable constant owner), scheduling, `SupportedPlatforms = All` (agent detection via the cross-platform `CliLocator`; only the Reasonix hook script is still Windows-only), data-driven agent hooks (`%APPDATA%\yopet\agent-hooks.json`: built-in defaults + user overrides/additions/disable by id; identity/detection/source/hook wiring events & paths all come from the catalog, code keeps only `hooks.kind` adapters: claude-settings / alma-hooks / dsh-cordis / opencode-plugin / reasonix-windows), five agents (Reasonix / Claude Code / opencode / Alma / DeepSeek Harness), hooks wired automatically on detection, constructor-injected `IPluginCatalog`, local HTTP JSON-RPC MCP gateway (`McpPlugin.Protocol` / `Tools` / `Transport`, unit-testable), `[McpAction]`-exposed `get_quota` / `get_agent_status`, module switches `hub_hooks_enabled` / `hub_quota_enabled` / `hub_mcp_enabled` |
| `EbookReaderPlugin/` | Custom pages, file reading |
| `ImagePickerPlugin/` | Multi-step sessions via `StartSession` (file routing) |
| `PinTopPlugin/` | `ShowListDialog`, platform guards (Windows) |
| `MailToMarkdownPlugin/` | File conversion |
| `HealthReminder/` | Scheduler, config change listener, simplest plugin structure |
| `SettingPlugin/` | Unified settings page (`ShowCustomViewAsync`), host appearance APIs |
| `SystemUsagePlugin/` | Event pool `Events.Register(..., EventChannelCatalog.UiBubble)`, configurable trigger (single-click by default; double-click / hover selectable), dynamic re-subscription on `ConfigValueChanged`, two-column usage card |

> Folders such as `ApiUsagePlugin/`, `DeepSeekPlugin/`, `ProgramSchedulerPlugin/`, `ScriptManagerPlugin/`, `XamlDemoPlugin/` are leftovers: not in `yopet.sln`, not built, no `[Plugin]` class — do not use them as references.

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
9. **`Events` and the injected `IEventBus`** detach automatically on unload; `host.Bus` is the root bus and must be disposed by you; release other unmanaged resources in `CleanupAsync`;
10. **Always try/catch callbacks** — plugins run in-process and an exception can crash the app;
11. **Actions for the Agent**: prefer `[McpAction]` over manual `RegisterAction`; keep `Key` stable English and write a clear `Description` ("what it does, when to use it") plus `[McpParameter]` descriptions — the Agent picks tools from those alone;
12. **Declare `SupportedPlatforms`** so a Windows-only plugin doesn't load on other systems as "loaded but does nothing";
13. **Don't rename the assembly casually**: it is the `IPluginCatalog` plugin ID, the default localization prefix, and the key in rejected-plugin records.

**Product principles** (`docs/product-principles.md`, acceptance requirements)
- Visible settings fields ≤ 5; the rest use defaults; plain language; empty states tell users the next step;
- Shared capabilities need a user switch and a clear impact; no secrets in UI / logs / bubbles / errors;
- Network/AI failures must degrade to local logic and tell the user;
- Write data via temp file + atomic replace so failures never corrupt existing data;
- All UI copy available in both Chinese and English.

**Compatibility pitfalls**
- New `IPluginHost` members must be declared on the interface itself; never move old members to a base interface (breaks compiled plugins with `Method not found`);
- Match the host's Avalonia / Arc versions (currently Avalonia 12.1.4, Arc 0.4.0-preview.1); versions come from central package management — never write `Version` in a plugin csproj;
- Plugin DLLs go into `yopet/bin/<Config>/net10.0/plugins/`; every `IPlugin` class in a DLL is loaded;
- Public surface added in this snapshot: `IPluginCatalog` (`PluginDescriptor` / `PluginActionDescriptor` / `PluginActionResult` / `PluginActionParameter`), `[McpAction]` / `[McpParameter]`, `ActionTarget.Api`, `PluginAction.Key` / `PluginId` / `Parameters` / `InvokeCallback`, `PluginPlatforms` + `[Plugin(SupportedPlatforms = ...)]`, `PluginBase.InvokeAsync(...)`, `IDispatcherService.CheckAccess()`, font get/set on `IHostSettings`. Existing plugins are unaffected — just rebuild.
