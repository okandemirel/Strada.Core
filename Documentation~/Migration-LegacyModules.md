# Migration: legacy module system → ModuleConfig

The legacy module system — `IModuleInstaller`, `ModuleRegistry` and `ModuleBootstrapper` —
is marked `[Obsolete]` and will be removed before the v2.0 release (the package is at
`2.0.0-alpha.1`; the types are still present). This guide maps each legacy piece onto the
current one: `ModuleConfig` ScriptableObjects listed in a `GameBootstrapperConfig` and run
by `GameBootstrapper`.

| Legacy | Current |
|--------|---------|
| `IModuleInstaller.Install(IContainerBuilder)` | `ModuleConfig.Configure(IModuleBuilder)` |
| `IModuleInstaller.Initialize(IContainer)` | `ModuleConfig.Initialize(IServiceLocator)` |
| `[ModulePriority(n)]` | `_priority` field on the ModuleConfig asset (Inspector) |
| `[ModuleDependsOn(typeof(X))]` | `_dependencies` list on the asset (drag the other ModuleConfig in) |
| `ModuleRegistry.DiscoverModules()` (reflection scan) | The `_modules` list of `GameBootstrapperConfig` — explicit, no scanning |
| `ModuleRegistry.RegisterModule(installer, priority)` | Add the asset to the bootstrapper config (the module generator does this for you) |
| `ModuleRegistry.Sort()` / `Validate()` | `GameBootstrapperConfig.Validate` and its topological sort at bootstrap |
| `ModuleBootstrapper` (MonoBehaviour per module) | Not needed: one `GameBootstrapper` in the entry scene runs every module |
| `ModuleBootstrapper<TConfig>._config` | The ModuleConfig asset's own serialized fields, or a `CD_*` ConfigData asset registered with `RegisterInstance` |
| `OnInstall` / `OnConfigure` / `OnInitialize` / `OnShutdown` | `Configure` / `Initialize` / `Shutdown` on `ModuleConfig` |
| Systems added in `OnInitialize` | The `_systems` list on the asset (`SystemEntry`), run by `SystemRunner` |

## Before

```csharp
[ModulePriority(10)]
[ModuleDependsOn(typeof(CoreModuleInstaller))]
public class PlayerModuleInstaller : IModuleInstaller
{
    public void Install(IContainerBuilder builder)
    {
        builder.Register<IPlayerModel, PlayerModel>();
        builder.Register<PlayerController>();
    }
}

public class PlayerModuleBootstrapper : ModuleBootstrapper<PlayerSettings>
{
    protected override void InstallBindings(IContainerBuilder builder) => builder.RegisterInstance(_config);
    protected override void OnInitialize(IContainer container) => container.Resolve<PlayerController>();
}
```

## After

```csharp
// doc-sample: compiles
using Strada.Core.Modules;

public interface IPlayerModel { }
public class PlayerModel : IPlayerModel { }
public class PlayerController : Strada.Core.Patterns.Controller { }

[UnityEngine.CreateAssetMenu(menuName = "Modules/Player")]
public class PlayerModuleConfig : ModuleConfig
{
    [UnityEngine.SerializeField] private int _startingLives = 3;

    protected override void Configure(IModuleBuilder builder)
    {
        builder.RegisterModel<IPlayerModel, PlayerModel>();
        builder.RegisterController<PlayerController>();
    }

    public override void Initialize(IServiceLocator services)
    {
        // Controllers registered through RegisterController are created, injected and
        // initialized by the bootstrapper's PatternManager; resolve here only what you
        // need to touch yourself.
        var model = services.Get<IPlayerModel>();
    }

    public override void Shutdown() { }
}
```

Then create the asset (Create ▸ Modules ▸ Player), set its priority and dependencies in the
Inspector, and add it to the `GameBootstrapperConfig` asset the entry scene's
`GameBootstrapper` references. The module generator (Strada ▸ Module Generator) produces
this class, the asset and the registration in one step.

## Behavioural differences to check

- **No reflection discovery.** A module that is not in the bootstrapper's list does not
  run. Auto-discovery of installers across assemblies is gone; the list is the contract.
- **One container.** Legacy `ModuleBootstrapper`s each held a reference to the parent
  container and could resolve anything at any time. `Initialize` now receives an
  `IServiceLocator` (`Get<T>` / `TryGet<T>`), which cannot register.
- **Lifecycle is owned by the bootstrapper.** Controllers and services registered with
  `RegisterController` / `RegisterService` are recorded by the `ModuleBuilder` and enrolled in
  the bootstrapper's `PatternManager` once the container is built, in module order. Only
  implementations that are an `IController` (or an `IService`) are enrolled; a plain class
  registered this way is just a container registration. They are created and member-injected by the container,
  then initialized, ticked and disposed by the single `PatternManager` (before the container,
  so their cleanup can still use what it serves); do not `new` them or call `Initialize` yourself.
- **Config assets register under their concrete type.** Two assets of the same
  `ModuleConfig` class in one bootstrapper is an error (each module is one asset).
- **State is observable.** `GameBootstrapper.State` reports NotStarted / Initializing / Ready /
  Degraded / Failed / ShutDown; a module that throws in `Initialize` fails the bootstrap and still
  receives `Shutdown`.
- **Systems come from the asset.** ECS systems are listed on the ModuleConfig
  (`SystemEntry`), not added in code; the bootstrapper's `SystemRunner` runs them in phase
  order and lists any whose `Initialize` threw in `InitializationFailures`.

## Removal timeline

`IModuleInstaller`, `ModuleRegistry` and `ModuleInfo` are marked `[Obsolete]`;
`ModuleBootstrapper` belongs to the same legacy path but carries no `[Obsolete]` yet. All four
are planned for removal before the v2.0 release (the package is at `2.0.0-alpha.1`). Their tests (`ModulePropertyTests`) stay until then to keep
the sort correct for projects mid-migration.
