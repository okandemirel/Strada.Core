# Changelog

All notable changes to Strada Core are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### iOS simulator exports

- `StradaPlayerBuilder -stradaIosSdk device|simulator` (ios target only) picks the SDK of one
  export, with this Mac's simulator architecture for `simulator`, and puts the project's own
  values back. The result file states the export's SDK in `iosSdk`, with or without the
  argument.
- An editor killed or crashed during such a build cannot put them back at that moment: the
  project keeps the overridden values until it next loads in an editor (or runs a
  `StradaPlayerBuilder` build), which restores them from a journal in `Library/`. Deleting
  `Library/` before that loses the journal.

### Correction plan, September 2026 (audit findings BLD/PLAY/DI/ECS/RT/ED/EDX/SG/CFG/DOC, H-01..H-07)

#### Changed contracts

- **ComponentStorage sync access completes pending jobs.** `Get`/`Set`/`Add`/`Remove`,
  queries and `ForEach` on a storage with a scheduled job now `Complete` that job first
  (`PendingJobs`); a second scheduled job takes the first as a dependency. Code that relied
  on reading stale data while a job ran now waits (ECS-01).
- **`IModuleBuilder.RegisterService<T>()` / `RegisterController<T>()`** register with member
  injection; `IModuleBuilder`/`IContainerBuilder` gain `RegisterInstance(Type, object)`, and
  `ModuleConfig.Install` registers the config under its concrete type — two assets of the
  same config type in one bootstrapper are an error (DI-02).
- **`IPoolable<T>.Pool`** replaces the pool lookup by GameObject: a pooled view is returned to
  the pool that created it, and `ViewPool.Dispose` releases active views (RT-02/03).
- **Reactive operator ownership.** Operators built through `Select`/`Where`/`CombineLatest`/
  `Throttle`/`DistinctUntilChanged` are owned by the chain: a shared intermediate stays
  alive while any branch or subscription uses it and disposes itself when the last one
  goes. An operator constructed with `new` is never disposed by the chain (RT-05).
- **`EventBus`**: tokens unsubscribe from the channel they subscribed to (a token issued
  before `Clear()` can no longer remove a later subscription); `Clear()` empties retired
  channels; new `Observer` hook (`IMessageObserver`) for tooling (RT-07, EDX-04).
  A publish is stated to walk a snapshot of the handlers subscribed when it began:
  subscribing or unsubscribing from inside a handler — including another handler's token —
  takes effect on the next publish, never the current one. An `IMessageObserver` is told
  about every publish, including one of an event type nobody has ever subscribed to on that
  bus.
- **`ContainerBuilder.Build()`** is serialised against another `Build()` on the same builder.
  Two concurrent builds of one builder could report a circular dependency that does not
  exist. `Register` also refuses every open type — an array of an open generic and a bare
  generic parameter as well as the definition itself.
- **`EntityHandleRegistry`** attached to an `EntityManager` (as the bootstrapper and
  `ECSBuilder` do) invalidates handles of destroyed entities (RT-06).
- **`GameBootstrapper.State`** (`BootstrapState`: NotStarted/Initializing/Ready/Degraded/
  Failed/ShutDown) replaces the single `IsInitialized` flag; a system that throws in
  `Initialize` leaves the bootstrap `Degraded` and is listed in `InitializationFailures`;
  a module that throws in `Initialize` still receives `Shutdown` (DI-07/08).
- **Restore APIs** (`ComponentStore.RestoreComponentBoxed`, `EntityManager.ValidateRestoreState`,
  Time Machine `WorldSnapshot.Restore`) validate the snapshot against the live world and
  refuse a mismatch instead of writing a partial state (EDX-01).
- **`ISystemTimingSource`** on `SystemScheduler` and `SystemRunner`; editor tools read both.
- **Module generator layout** (CFG-01/02/03): one table, `ModuleLayout`, drives folders, files,
  preview and validator. `ComponentType` values are explicit; **Commands is removed** (a
  module has Controllers), its value 6 stays reserved; signal files are written to the
  Events folder and the Signals folder entry is gone. `DirectoryStructureConfig` carries a
  schema stamp; an unstamped asset that matches a default list the package once wrote is
  migrated on load, anything else is left untouched and offered a migration window
  (Strada ▸ Module Generator ▸ Migrate Directory Config).
- **Generated `I{Name}Service` extends `IService`** (see Modules.md, best practice 6).
- **Play-through runner moved to `Strada.Core.Play`** (`Runtime/Playthrough/`), compiled only
  under `STRADA_PLAYTHROUGH`; `StradaPlayerBuilder -stradaPlaythrough 1` sets it for a build.
  The contracts stay in `Strada.Core` (H-05).
- **Source generators**: STRADA005 (by-ref constructor parameter) and STRADA006 (private/
  protected containing type) replace a generated factory that did not compile; generated
  9–16 component queries check for structural changes like the hand-written ones (SG-01/02).
- **package.json**: minimum Unity 6000.3.22f1, entities 1.3.8, burst 1.8.24, collections
  2.5.1, mathematics 1.3.2 — the versions the package is tested with; the three `Samples~`
  entries that pointed at folders that do not exist are removed (DOC-02).

#### Performance

Measured on Apple M1 Pro, Unity 6000.3.22f1, Editor/Mono, against the pre-correction
baseline (`Tests/Runtime/Performance`, `Tests/Benchmarks`) and against VContainer, Reflex,
Zenject, MessagePipe and Unity Entities (`Tools/comparative-bench~/`).

- **Container build no longer pays reflection per registration.** `TypeRegistry.GetId(Type)`
  allocates an id straight from the counter instead of instantiating `TypeId<T>` through
  `MakeGenericType` + `GetField` + `GetValue`; `ConstructorPlan` caches the constructor, its
  parameters and their type ids once per implementation type; `ContainerBuilder` caches
  `IsAbstract`/`IsInterface`/`ContainsGenericParameters` per type and marks cycle-detection
  state on the registration instead of in two `HashSet<Type>`s; a `Build()` shares one
  `ConstructorPlan` across cycle detection, captive detection and the factory build, and the
  factory resolves each constructor parameter through the integer type-id map rather than two
  `Type`-keyed dictionary lookups. A generic `Register<T>()` records the service's type id at
  registration time, where it is a static field read.
- **Constructor factories tier up instead of compiling at build.** A type registration's
  factory invokes the constructor reflectively for its first few calls and moves to a compiled
  call only once the type proves hot, so a hundred-type container no longer compiles a hundred
  expression trees before anything is resolved. The compiled call is made **once per type per
  process** (after the fourth completed construction of the type, in any container; a
  constructor that keeps failing never earns one) and shared by every container, each passing
  it its own dependency indices. Concurrent first compiles of one type wait for one another
  rather than compiling copies. A container used to compile its own
  copy at the fourth resolve, so every container built paid an expression compile for each
  type it resolved a few times. The cache lives as long as the type's other per-type data
  (`ConstructorPlan`), i.e. for the process. Where code can be emitted (Editor, Mono players)
  the call is written as IL through a `DynamicMethod`, which costs a fraction of
  `Expression.Compile`'s time and garbage.
- **IL2CPP DI: no interpreted activator.** On a backend without dynamic code (IL2CPP, or a
  runtime that reports it cannot compile dynamic code) a factory never tiers up: a compiled
  expression there runs in the `System.Linq.Expressions` interpreter, which is slower than the
  reflection it would replace. Construction stays on `ConstructorInfo.Invoke` with one reused
  argument array per factory; the array is taken atomically, cleared after the call and put
  back, so re-entrant and concurrent constructions use their own. Mono and the Editor keep the
  IL-emit tier-up.
- **Behaviour change: a constructor that throws now always surfaces as
  `TargetInvocationException`**, with the constructor's original exception as `InnerException`.
  Before, this was true only for a type's first few constructions in a container (the
  reflective ones, and every singleton); once a transient had been resolved often enough in
  one container to get its compiled factory, the original exception came through unwrapped.
  Code that catches the constructor's own exception type around `Resolve` should catch
  `TargetInvocationException` and inspect `InnerException`. Constructors registered inside a
  scope (`CreateScope(Action<IScopeBuilder>)`) now follow the same rule on the compiled path
  too; before, a scope's compiled factory let the original exception through unwrapped.
- **Container build indexes registrations by type id.** `ContainerBuilder` keeps its
  registrations in a list instead of a `Type`-keyed dictionary, and the container's own
  type-id table makes the last registration of a key win, in the first one's position, as
  before. A type's id, registration checks and constructor plan sit behind one process-wide
  lookup (`TypeMeta`) that `Register` already makes, so `Build()` hashes no `Type`. The
  self registration no longer copies the registration dictionary, validation walks the
  container's index tables instead of hashing each dependency's `Type`, and each
  registration's factory is made by a method of its own kind, so a plain type registration
  allocates its constructor call and that call's delegate, not a closure per lifetime.
  Validation still runs inside `Build()`, before any factory exists.
- **Generated factories are found by dictionary lookup.** `DirectFactoryTable` replaces the
  `GetMethod` + `MakeGenericMethod` + `Invoke` probe that ran for every registration, and a
  lock-free count makes the lookup free when no generator ran.
- **EventBus publish.** Each channel keeps an `Action<T>[]` that is exactly as long as its
  handler count instead of a multicast delegate. The array is replaced, never mutated, so a
  publish still walks the snapshot it started on; publishing allocates nothing, tests no
  terminator per handler, and goes straight to the handler when there is one.
  `Publish` reinterprets the channel slot instead of a type check, and the observer hook is
  off the path entirely when no observer is attached.
- **EventBus publish on IL2CPP takes no barrier reads.** IL2CPP compiles every volatile read to
  a load plus a full fence. A publish now reads the observer plainly, moves observed publishes
  out of line, and delivers through a present channel without reading the disposed flag:
  `Dispose` clears every channel under the same lock that sets the flag, and `Subscribe`
  re-checks the flag under that lock.
- **Container build on IL2CPP takes fewer barrier reads.** A build paid about nine volatile
  accesses (each a load plus a full fence on IL2CPP) per registration. `TypeRegistry` now puts
  a copy-on-write identity table in front of its `ConcurrentDictionary`, so a type lookup
  pays one acquire read instead of three; only canonical `Type` objects enter the table.
  `TypeMeta`'s id and facts are plain reads of self-contained ints (the constructor plan
  keeps its acquire read), the generated-factory count and the factory's guarded-constructor
  store pay no barrier, and validation skips dependencies it has already finished and
  resolves aliases only when one exists. Validation order, messages and the reported defect
  are unchanged.
- **Two-component parallel jobs.** When both storages share a dense entity order
  (`ComponentStorage.IsAlignedWith`), `ComponentJobParallelAligned` indexes both arrays
  directly instead of looking the second component up per entity. **Registering the aligned
  job type for AOT is required** alongside `ComponentJobParallel` — see
  `Documentation~/ECS.md` and `AotJobRegistrationTests`.
- **Job scheduling** combines dependencies only when a storage actually has pending jobs, and
  the default batch size is fixed at 64 (an adaptive size measured 3x slower).
- **`SubscriptionToken`** gained a two-state constructor so a token that needs a subscriber and
  its channel no longer allocates a closure.
- **Generated constructor calls for plain registrations.** The source generator emits, per
  assembly, a typed `new` for each class registered with `Register<T>` (and the other generic
  registration calls), handed to the new public `GeneratedConstructors` API
  (`Register(Type, Func<object[], object>, params Type[])`, `Clear(Type)`). Where code is not compiled
  at run time (IL2CPP), the container uses it in place of `ConstructorInfo.Invoke`; it still
  chooses the constructor, resolves the arguments and wraps a throwing constructor in
  `TargetInvocationException` as before. A type the generator cannot prove equivalent stays on
  reflection. Skipped: non-classes, abstract, static and generic types, inaccessible
  constructors, by-ref/pointer/dynamic/varargs parameters, `[Obsolete]`/`[Experimental]` names,
  required members, file-local and partial types (or partial bases), names that do not bind to
  the intended symbol, and a constructor with a parameter that can hold `Type.Missing`.

#### Documentation

- README and `Documentation~/Messaging.md` describe `EventBus` (events/signals/queries);
  the `MessageBus`/`RegisterCommandHandler`/pooled `ICommand` examples never matched the
  package. Marked samples are compiled against the shipped assembly in CI (DOC-01).
- `Documentation~/Playthrough.md` documents the contracts, the runner, exit codes and the
  headless builder (H-07).

#### Tooling

- Comparative benchmark: the `comparative-results.md` header reports the real platform and
  backend (Editor or Player; Mono or IL2CPP; Development or Release for a player) instead of
  a fixed "Editor/Mono".
- `BridgePerformanceTests.Benchmark_ViewPool_SpawnDespawn`: the untimed reset replaces its
  pool roots with `DestroyImmediate` instead of `Object.Destroy`, which waited for the end of
  the frame and let about 10k objects pile up under the shared root. The timed bodies and the
  bound are unchanged.
- CI: script gates (57 scenarios), generator DLL verification, Unity-free tests, naming gate
  (`Tools/ci/naming-gate.sh`), whitespace format on the play-through sources; Unity job on
  dispatch or `vars.STRADA_UNITY_CI`.

### Remaining audit findings, December 2026 (MEDIUM/LOW)

All are additive or fix behaviour that was wrong; no public member was renamed or removed.

#### Added

- `StradaTemplates.CreateFileFromTemplate(type, className, folderPath, namespaceName)` overload.
- `StradaConfigDataManagerWindow.ValidationResult.NoValidator`.
- Log settings page warns when no `StradaLogSettings` asset exists in Resources and offers to
  create one. Module validation reports two configs with one module name and system entries
  with no type.

#### Changed

- **`[AutoRegister]` factories wrap a throwing constructor** in `TargetInvocationException`,
  like every other construction path; a failing dependency still surfaces unchanged. This
  closes the former "known inconsistency".
- `ObjectPool`/`ViewPool` `Prewarm` and `initialSize` stop at `maxSize`; `ViewPool` ignores a
  despawn of a prewarmed view and stops counting a view it destroys over the cap.
- Disposed `ArchetypeManager`/`ReactiveEntityManager` throw `ObjectDisposedException`.
- `ModuleConfig` keeps empty dependency slots; validation tolerates them and reports two
  assets of one `ModuleConfig` type.
- Hot Reload settings moved from Project Settings to Preferences (Strada/Hot Reload
  (Experimental)), matching their per-user storage.
- Templates and module/namespace validation reject C# keywords; templates take the enclosing
  asmdef's `rootNamespace`; the Config template derives from `ConfigData`.
- Architecture rules also validate classes implementing `IView`/`IController`/`IService`
  directly; the Module Generator and structure validator scan the configured target path; the
  system registry generator orders systems as the runtime does.
- Bus tooling shows the kind formerly labelled "Command" as "Signal" (`MessageKind` unchanged).
  The System Profiler shortcut has no default binding (it was Alt+F4).
- The FsCheck property tests (74 tests, `Tests/Properties`) live in their own Editor-only
  assembly, `Strada.Core.Tests.Properties`; `Strada.Core.Tests` no longer references
  FsCheck or FSharp.Core and stays on every platform, so the IL2CPP player tests keep running.
  A project that ships its own editor-only FSharp.Core (Photon Quantum 3.x) no longer breaks
  the test assembly with CS0012. The property tests now run in EditMode.
- CI: the Unity jobs assemble the host project under `$RUNNER_TEMP`, and also compile the
  package without `STRADA_PLAYTHROUGH`.

#### Fixed

- Runtime: `Register(Type, Type)` refuses a value-type service; a typed `SystemBase` keeps its
  `deltaTime` across a re-entrant `Update`; `EntityManager.RestoreState` applies the arrays it
  validated; `ECSBuilder.WithSystem(null)` throws `ArgumentNullException`; `StradaLog`'s buffer
  stays oldest-first when `MaxLogEntries` changes; `RuntimeSystemDiscovery` skips open generic
  systems, no longer skips assemblies such as `Systems.Combat`, and returns snapshots; the
  play-through frame ceiling holds every session's end frame.
- Editor windows: Bus Debugger chains include messages published from a handler, follow a
  replaced World and list every subscribed struct; `BusDataProvider.GetSubscriberCount(Type)`
  returns the real count; module and container providers follow the bootstrapper's order and
  the constructor the container picks; System Profiler, Time Machine, Query Tester, Entity
  Inspector, Log window, Reactive Property Watcher, Config Data Manager, inspectors, Dashboard
  and About window fixes (stale results, NaN bars, culture-invariant values, Cmd shortcuts on
  macOS, scrolling, configs without `Validate()` reported as not checked).
- Editor tooling: headless result JSON escapes every control character; business-logic name
  checks match whole words; generated module initializers find moved configs by GUID; code-gen
  imports are no longer dropped by the debounce; hot reload keeps a quick second save; module
  graph and entry drawers match the runtime order.
- Unity-free tests compile runtime templates and doc samples without UnityEditor/NUnit, use the
  editor's own CoreModule and frozen migration fixtures; CI gate scripts exit 2 when they
  cannot create a temp directory; the docs check covers paths containing `~`.
- About thirty weak, vacuous or flaky tests now fail when the behaviour they name breaks;
  FsCheck failures print their replay seed.
- Docs: module layout, README `UNITY` wording, API parameter names, Messaging logging,
  Migration obsolete status, Debugging sample and Hot Reload location match the code.

### BREAKING CHANGES — Phase 2B (v2.0)

**This release drops the legacy reference-based unsubscribe API.** The
following methods are removed from public interfaces and the `EventBus`
/ `ReactiveProperty` classes:

- `IReadOnlyReactiveProperty<T>.Unsubscribe(Action<T>)`
- `IEventPublisher.Unsubscribe<TEvent>(Action<TEvent>)`
- `ISignalBus.UnregisterSignalHandler<TSignal>()`
- `IQueryBus.UnregisterQueryHandler<TQuery, TResult>()`

Interface signatures changed (binary break for external implementers):

- `IReadOnlyReactiveProperty<T>.Subscribe`, `IEventPublisher.Subscribe`,
  `ISignalBus.RegisterSignalHandler` (×2 overloads), and
  `IQueryBus.RegisterQueryHandler` (×2 overloads) now return
  `Strada.Core.SubscriptionToken` instead of `void`.

Migration: replace `bus.Unsubscribe(handler)` / `property.Unsubscribe(h)`
/ `UnregisterSignalHandler<T>()` etc. with `token.Dispose()` where
`token` is the value returned by the matching `Subscribe` /
`RegisterSignalHandler` / `RegisterQueryHandler` call. See
`Documentation~/Messaging.md` and `Documentation~/Sync.md` for the
before/after table.

Internal helpers removed: `ReactivePropertySubscriptionExtensions.SubscribeToken<T>`
extension and all explicit interface implementations in `EventBus` and
`ReactiveProperty<T>` are gone (no longer needed once the interface
returns the token directly).

Package version bumped from `1.0.0-alpha.1` to `2.0.0-alpha.1`.

### Security

#### Phase 2A — test suppression + doc migration tables

- Test/benchmark files that deliberately exercise the legacy
  `Unsubscribe` / `Unregister*` APIs (verifying they still behave
  correctly during the deprecation period) now carry a file-level
  `#pragma warning disable CS0618` with a comment explaining why. The
  build is back to zero CS0618 warnings without losing test coverage
  of the deprecated path. Files: `Tests/Runtime/Communication/MessageBusTests.cs`,
  `BusPropertyTests.cs`, `EventBusThreadSafetyTests.cs`,
  `Tests/Runtime/Sync/ReactivePropertyTests.cs`,
  `Tests/Runtime/Performance/MessageBusPerformanceTests.cs`.
- `Documentation~/Messaging.md` and `Documentation~/Sync.md` gained
  "Migration: legacy Unsubscribe → SubscriptionToken" sections with
  before/after tables and `BindingScope` aggregation examples.

#### Signal/Query token API

Extends the token foundation to the signal and query buses. The
signal/query semantic remains single-slot (1:1, by design — `Send` and
`Query` dispatch to exactly one handler); the token only adds
race-safe per-handler removal, it does not turn signals into events.

- **`EventBus.RegisterSignalHandler<TSignal>`** (both `Action` and
  `ISignalHandler` overloads) now returns a `SubscriptionToken` whose
  disposal removes the registered handler from the slot **only if it
  is still there** (`ReferenceEquals` check). A later
  `RegisterSignalHandler` call that replaced the slot survives a stale
  token disposal.
- **`EventBus.RegisterQueryHandler<TQuery, TResult>`** (both overloads)
  gets the same treatment.
- Both interfaces (`ISignalBus`, `IQueryBus`) keep their `void`
  signatures via explicit interface implementations, so external
  implementers are unaffected.
- **`Patterns/Base`** and **`ECS/SystemBase`** wrappers
  (`RegisterSignalHandler`, `RegisterQueryHandler`) now capture the
  returned tokens into a per-instance `_disposables` list — subclasses
  that register signals or queries get automatic teardown when the
  pattern or system is disposed.
- New `[Obsolete]` markers on `EventBus.UnregisterSignalHandler<T>` and
  `EventBus.UnregisterQueryHandler<TQuery, TResult>` pointing at the
  token-based replacement.

### Roadmap (next major version)

The following items are tracked for the next major release to close out
the F8/F9 deprecation cycle. Items below are NOT in this release — they
describe what the next major version will do once the obsolete-warning
period has elapsed.

- **Remove `[Obsolete]` shims:**
  `IReadOnlyReactiveProperty<T>.Unsubscribe`, `EventBus.Unsubscribe<TEvent>`,
  `EventBus.UnregisterSignalHandler<T>`, `EventBus.UnregisterQueryHandler<TQuery, TResult>`.
- **Tighten interface signatures:** change
  `IReadOnlyReactiveProperty<T>.Subscribe` return type from `void` to
  `SubscriptionToken` (binary break — external implementers of the
  interface will need to update). Same for the equivalents on
  `ISignalBus`, `IQueryBus`, `IEventPublisher` where applicable.
- **Test/benchmark migration:** approximately 10 call sites across
  `Tests/Runtime/Communication/*.cs` and
  `Tests/Runtime/Performance/EventBusSubscribeBenchmarks.cs` still use
  the legacy `Unsubscribe` / `Unregister*` APIs. They must be migrated
  to token disposal before the obsolete methods are removed. Migration
  is mechanical: `Register(...)`/`Subscribe(...)` calls now return a
  token; capture it locally, dispose at end-of-test.
- **Documentation refresh:** `Documentation~/Messaging.md` and
  `Documentation~/Sync.md` need a "Migration from void Subscribe/Unsubscribe"
  section showing the before/after for each affected API.
- **Version bump:** `package.json` from `1.0.0-alpha.1` to the next
  appropriate major (the framework is internally referenced as "v3";
  the public semver should follow when the deprecation cycle closes).

#### F8 + F9 Phase 1 (full caller migration) + Phase 2 prep

Completes the internal caller migration started in the previous Phase 1
PR and adds the first `[Obsolete]` markers as preparation for the next
major version.

- **Sync/ReactiveExtensions:** all eight derived-property types
  (`MappedProperty`, `FilteredProperty`, `CombinedProperty<T1,T2>`,
  `CombinedProperty<T1,T2,T3>`, `ThrottledProperty`, `DistinctProperty`,
  `PropertyBinding`, `ConvertedBinding`) now store the
  `SubscriptionToken` returned by their source(s) and dispose those
  tokens on `Dispose` instead of calling `_source.Unsubscribe(...)`.
- **Sync/ComputedProperty.WatchDependency:** uses the new
  `SubscribeToken` helper, removing the per-dependency
  `DependencySubscription` wrapper class allocation on the fast path
  (the wrapper still backs the reflection-based untyped path).
- **Sync/EntityMediator:** removed the `_unsubscribeActions` Action
  list; the two `Subscribe` wrappers now store the bus's
  `SubscriptionToken` directly in `_disposables`.
- **New extension:**
  `IReadOnlyReactiveProperty<T>.SubscribeToken(handler)` — returns a
  `SubscriptionToken` regardless of whether the static type is the
  interface (whose explicit `Subscribe` returns `void`) or the
  concrete `ReactiveProperty<T>`. Internal helper bridging the gap
  during the deprecation cycle.

Phase 2 prep (`[Obsolete]` markers, warning-level only):
- `IReadOnlyReactiveProperty<T>.Unsubscribe(Action<T>)` — dispose the
  token returned by `Subscribe` instead.
- `EventBus.Unsubscribe<TEvent>(Action<TEvent>)` — same.

These deprecate the legacy reference-based removal API. The methods
remain functional this release; the next major release will remove
them. External callers that rely on `Unsubscribe(handler)` directly
will see a compile-time warning pointing to the token API.

#### F8 + F9 caller migration (Phase 1, partial) + F10 generator hardening

- **Patterns/Base** migrated to the token API: removed the
  `_unsubscribes` Action list, `Subscribe<T>(handler)` now stores the
  returned `SubscriptionToken` in `_disposables`, and `Dispose()` walks
  the disposable list in LIFO order. Behavioural parity is preserved
  for subclasses; this is a code-clarity refactor that exercises the
  Phase 0 API end-to-end.
- **EntityQueryGenerator (F10)** now emits an editor / debug-build
  upper-bound check (`d{i} >= set{i}.Count` → `IndexOutOfRangeException`)
  immediately before the unsafe pointer dereference in generated
  `ForEach`. The check is compiled out under release builds, so the hot
  iteration path is unchanged for shipping code. Define
  `STRADA_ECS_BOUNDS_CHECK` to keep the check on in release.

#### FRAMEWORK DESIGN markers (additional OPEN-BY-DESIGN annotations)

Four more `// FRAMEWORK DESIGN:` comments added to document
already-accepted design trade-offs surfaced by the audit:

- `GameBootstrapper` static globals — single-World deliberate choice.
- `ArchetypeManager.DestroyEntity` — `List<Entity>.Remove` without
  compaction is intentional (dense, append-mostly archetype access
  pattern).
- Module-generator `AssemblyDefStep.WriteAsmdef` — generated `.asmdef`
  emits `allowUnsafeCode: true` because Strada's ECS subsystem requires
  unsafe pointer access.
- `StradaEntityInspectorWindow` — editor-only reflection over runtime
  internals is the canonical debug path.

#### F8 + F9 token foundation (Phase 0)

First step of the deferred subscription-token refactor (see
[`SecurityReports/2026-05-22-major-api-plan-f8-f9.md`](SecurityReports/2026-05-22-major-api-plan-f8-f9.md)).
This release lands the foundation only; internal callers will migrate in
a follow-up sprint and the legacy void overloads stay available for one
more minor version.

- **New type:** `Strada.Core.SubscriptionToken` — disposable handle with
  idempotent, thread-safe `Dispose` (uses `Interlocked.Exchange` on the
  underlying delegate).
- **`EventBus.Subscribe<TEvent>(Action<TEvent>)`** now returns a
  `SubscriptionToken`. Calling code that ignored the previous `void`
  return value continues to compile and behave identically. Callers
  routed through the `IEventPublisher` interface still see the original
  `void` contract via an explicit interface implementation, so external
  implementers of `IEventPublisher` are not broken.
- **`ReactiveProperty<T>.Subscribe(Action<T>)`** and
  **`SubscribeAndInvoke(Action<T>)`** return a `SubscriptionToken` with
  the same source-compatible semantics. The `IReadOnlyReactiveProperty<T>`
  interface keeps its `void Subscribe` shape via an explicit interface
  implementation.
- **`BindingScope.Add(IDisposable)`** is a new public method that
  appends a disposable (typically a `SubscriptionToken`) to the scope's
  disposal list. If the scope is already disposed, the incoming token is
  disposed immediately.

#### Editor tooling & source-generator hardening (Sprint 4)

LOW severity follow-ups for editor and codegen attack surface (see
[`SecurityReports/2026-05-22-low-status-review.md`](SecurityReports/2026-05-22-low-status-review.md)).

- **Editor:** `BusDebuggerWindow.MatchesTypePattern` and
  `BusDataProvider` wildcard filter regex now run with a 100 ms
  `TimeSpan` matchTimeout — closes a ReDoS surface where a malicious
  filter pattern could hang the editor's UI thread.
- **Source generator (DI):** `StradaDISourceGenerator.GetSafeName` now
  maps any non-identifier character to `_` (previously only `.`, `<`,
  `>` were escaped). Prevents invalid C# identifiers from leaking into
  generated method names for nested or generic types.
- **Source generator (ECS):** Factory class names now incorporate the
  service's full namespace (`Game_Player_Foo__Factory` instead of
  `Foo__Factory`) — prevents collisions between same-named services in
  different namespaces from generating duplicate class declarations.

#### LOW severity quick-wins

Sprint 3 — small-effort hardening for LOW findings identified in
[`SecurityReports/2026-05-22-low-status-review.md`](SecurityReports/2026-05-22-low-status-review.md).

- **Bootstrap:** `GameBootstrapperConfig._verboseLogging` now defaults to `false`
  (was `true`). Reduces information disclosure in production builds.
- **DI / Communication / Sync:** integer-overflow guards added to identifier
  allocators that previously wrapped silently on `int.MaxValue`:
  - `TimerService.Schedule` (`Runtime/Services/TimerService.cs`)
  - `EntityHandleRegistry.Register` (`Runtime/Sync/EntityHandleRegistry.cs`)
  - `EventBus` signal / query / event / async-signal / async-query type-id
    counters (`Runtime/Communication/EventBus.cs`) via a shared
    `AllocateAndCheck` helper.
- **Patterns:** `View.UpdateView` rejects `null` model with
  `ArgumentNullException`. `PatternManager.RegisterController` and
  `RegisterService` now reject `null` and throw on duplicate registration.
- **Sync:** `TwoWayBinding<T>` and `TwoWayBinding<TSource, TTarget>` now use
  `try / finally` around the reentrancy guard so a thrown handler does not
  leave `_updating = true`. `MediatorPool` caps the available stack at 256
  to prevent unbounded growth during scene teardown.
- **ECS:** `ECSBuilder.WithSystem` throws when the same system type is
  registered twice, avoiding silently-duplicated update calls.
- **Data:** `ConfigData<T>.Data` setter rejects `null` instead of allowing
  callers to clear the underlying instance.

#### MEDIUM severity (Sprint 1 + 2 — earlier in this release)

- **DI:** `DirectFactory<T>.Delegate` public static field replaced with private
  field plus `Register(factory)` / `Clear()` / `internal Get()` API. External
  code can no longer overwrite the registered factory via direct field
  assignment.
- **DI:** Transient services marked with the new
  `[TrackTransientDisposal]` attribute now have their `IDisposable` instances
  pushed onto the container disposal stack and disposed in LIFO order during
  `Container.Dispose()`. Default behavior unchanged for unmarked transients
  (caller still owns disposal).
- **DI AutoBinding:** New assembly-level attribute
  `[assembly: AutoBindingScope]` opts an assembly into auto-binding
  scanning. Assemblies that match an include pattern but lack the attribute
  now log a one-time-per-session deprecation warning; will become a hard
  error in a future major release. `Strada.*` assemblies are implicitly
  trusted.
- **Modules:** `SerializableType` exposes a new
  `Type AsType<TBase>() where TBase : class` method that resolves the
  serialized type only if it is assignable to `TBase`, rejecting (with an
  error log) tampered or mismatched asset-bundle data.
  `SystemEntry.GetSystemType()` now uses `AsType<ISystem>()` for
  defense-in-depth.
- **ECS:** `EntityCommandBuffer` struct gained explicit XML documentation
  describing its thread-safety, playback, and disposal contract — prevents
  silent misuse in parallel job contexts.
- **ECS:** `SparseSet.EnsureSparseCapacity` growth calculation switched to
  `long` arithmetic to prevent `int` overflow when `_sparse.Length` is near
  `int.MaxValue / 3`; result clamped to `MaxSparseCapacity` (1 048 576).
- **Editor — Module Generator:** `StradaModuleGenerator.SetTargetPath`
  now invokes `ValidateTargetPath()` by default; programmatic callers can
  opt out with `SetTargetPath(path, validate: false)`. Closes a path
  validation bypass available to non-UI code paths.

### Changed

- `DirectFactory<T>.Delegate` field is removed. Use
  `DirectFactory<T>.Register(factory)` / `DirectFactory<T>.Clear()` instead.
  The source-generated `StradaGeneratedInitializer` emits the new API
  automatically; user code that wrote `DirectFactory<T>.Delegate = factory`
  directly must be updated.

### Migration

If your code referenced `DirectFactory<T>.Delegate` directly (uncommon —
this is normally an implementation detail of the source-generated registry):

```csharp
// Before
DirectFactory<MyService>.Delegate = factory;
DirectFactory<MyService>.Delegate = null;

// After
DirectFactory<MyService>.Register(factory);
DirectFactory<MyService>.Clear();
```

To silence the new auto-binding deprecation warning in your assembly:

```csharp
[assembly: Strada.Core.DI.AutoBinding.AutoBindingScope]
```

Place this once anywhere in your assembly (commonly `AssemblyInfo.cs`).

### Documentation

- New `SecurityReports/2026-05-22-status-review.md` — HIGH severity audit
  status (13/15 fixed, 1 partial, 1 open-by-design).
- New `SecurityReports/2026-05-22-medium-status-review.md` — MEDIUM
  severity audit status across 64 unique findings.
- New `SecurityReports/2026-05-22-medium-fix-plans.md` — concrete fix
  plans with code snippets, breaking-change analysis, and sprint ordering.
- New `SecurityReports/2026-05-22-low-status-review.md` — LOW severity
  audit status across 81 unique findings (44% already FIXED, 41 OPEN of
  which 10 are quick-win candidates).
- New `SecurityReports/2026-05-22-major-api-plan-f8-f9.md` — coordinated
  implementation plan for the deferred `EventBus` subscription-token and
  `ReactiveProperty` `BindingScope` API refactors (target: next major
  version). Documents migration phases, affected callers, test strategy,
  and risk assessment.

## Earlier history

Prior security fixes were applied directly to the codebase between
2026-02-21 (`cf55a20`, `ee6ef8f`) and 2026-03-07 (`f586942`,
`164bcb3`, `8db91b4`) — see git log for details. The
2026-03-07 `SecurityReports/unit-*.md` files document the audit that
informed the current sprint.
