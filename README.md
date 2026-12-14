# Strada Framework

**A high-performance Unity framework unifying Patterns architecture with ECS simulation**

> **Language**: [English](README.md) | [日本語](README.ja.md) | [简体中文](README.zh-CN.md) | [繁體中文](README.zh-TW.md) | [한국어](README.ko.md)

[![Tests](https://img.shields.io/badge/tests-814%20passing-brightgreen)]()
[![Unity](https://img.shields.io/badge/Unity-6000.3%2B-blue)]()
[![.NET](https://img.shields.io/badge/.NET-Standard%202.1-purple)]()

Strada combines enterprise-grade dependency injection with performance-critical ECS, wrapped in a clean modular architecture. Build UI with familiar patterns while using ECS for high-performance simulation—without choosing between paradigms.

---

## Table of Contents

- [Features](#features)
- [Installation](#installation)
- [Quick Start](#quick-start)
- [Performance](#performance)
- [Documentation](#documentation)
- [Architecture](#architecture)
- [API Reference](#api-reference)
- [Testing](#testing)
- [License](#license)

---

## Features

### Dependency Injection ([docs](Documentation~/DI.md))
- **Container**: Expression tree compiled factories (1.56x manual `new()` overhead)
- **Lifetimes**: Singleton, Transient, Scoped with thread-safe initialization
- **Disposal**: LIFO disposal order (dependents disposed before dependencies)
- **Auto-Binding**: Attribute-based service registration with `[AutoRegister]`, `[AutoRegisterSingleton]`, etc.
- **Circular Detection**: Build-time cycle detection prevents runtime errors
- **Zero-alloc Resolution**: No GC allocation for singleton/scoped paths
- **Thread-Safe**: Volatile reads, ConcurrentDictionary, and lock-based disposal safety

### Entity Component System ([docs](Documentation~/ECS.md))
- **SparseSet Storage**: Cache-friendly component iteration (6-28ns per entity)
- **Query System**: `ForEach<T1...T16>()` - up to 8 hand-written, 9-16 source-generated
- **Safety**: `EntityCommandBuffer` for safe structural changes during iteration
- **Parallel Jobs**: Burst-compiled parallel jobs (the earlier "17x" figure compared a managed loop with a Burst job and is withdrawn; being re-measured)
- **Entity Recycling**: Automatic index reuse with version tracking
- **Source Generation**: Compile-time query generation for 9-16 components

### Messaging ([docs](Documentation~/Messaging.md))
- **EventBus**: One bus for events (publish/subscribe), signals (one handler, fire-and-forget) and queries (one handler, returns a value), with array-indexed dispatch and async variants
- **Zero-alloc Publish**: Struct-based messages, no boxing
- **Exception Isolation**: Handler failures don't interrupt other subscribers

### Patterns-ECS Sync ([docs](Documentation~/Sync.md))
- **Event-Driven Integration**: ECS systems publish ComponentChanged events, Patterns controllers subscribe
- **EntityMediator**: Binds ECS entities to UI views with auto-sync and EventBus integration
- **Bidirectional Flow**: Controllers send signals to ECS via the EventBus, receive events back

### Reactive Bindings ([docs](Documentation~/Sync.md))
- **ReactiveProperty**: Observable values with change notification
- **ReactiveCollection**: Observable lists with add/remove/clear events
- **ComputedProperty**: Derived values with automatic dependency tracking

### Modular Architecture ([docs](Documentation~/Modules.md))
- **ModuleConfig**: ScriptableObject-based module configuration
- **Inspector Systems**: Configure ECS systems via drag-and-drop
- **IModuleBuilder**: VContainer-like fluent API for DI registration
- **System Discovery**: Auto-find systems with `[StradaSystem]` attribute
- **Priority Ordering**: Control module initialization order

### Utilities
- **ObjectPool**: Generic pooling with lifecycle hooks (Spawn/Despawn)
- **StateMachine**: Type-safe FSM with conditional transitions
- **TimerService**: Managed timers with pause/resume support

---

## Installation

Add to your Unity project's `Packages/manifest.json`:

```json
{
  "dependencies": {
    "com.strada.core": "file:../Packages/com.strada.core"
  }
}
```

Or copy the `Packages/com.strada.core` folder directly into your project.

**Requirements:**
- Unity 6000.3.22f1 or newer (Unity 6)
- .NET Standard 2.1

**Verified environments.** `package.json` states the minimum; every combination the
package is actually compiled and tested in is listed here. Older package versions are not
tested and are not claimed to work.

| Role | Unity | com.unity.burst | com.unity.collections | Where |
|------|-------|-----------------|-----------------------|-------|
| Minimum (package.json) | 6000.3.22f1 | 1.8.24 | 2.5.1 | Developer machine, full test suite |
| CI host | 6000.5.7f1 | 1.8.24 | 2.5.1 | `Tools/ci/assemble-bench-project.sh`, GitHub Actions (dispatch) |

Unity Entities and Unity Mathematics are not dependencies (Strada's ECS is its own); only the
comparative benchmark project (`Tools/comparative-bench~`) installs Entities, to measure against it.

---

## Quick Start

### Dependency Injection

```csharp
using Strada.Core.DI;
using Strada.Core.DI.Attributes;

// Option 1: Manual registration
var builder = new ContainerBuilder();
builder.Register<IPlayerService, PlayerService>(Lifetime.Singleton);
builder.Register<IInputService, InputService>(Lifetime.Singleton);
using var container = builder.Build();

// Option 2: Auto-binding with attributes
[AutoRegisterSingleton(As = typeof(IPlayerService))]
public class PlayerService : IPlayerService { }

[AutoRegisterTransient]
public class EnemyController { }

// Auto-register all attributed types
var builder = new ContainerBuilder();
builder.RegisterAutoBindings();  // Scans for [AutoRegister*] attributes
using var container = builder.Build();
```

### ECS System

```csharp
using Strada.Core.ECS;
using Strada.Core.ECS.Query;

// Define components (must be unmanaged structs)
public struct Position : IComponent { public float X, Y, Z; }
public struct Velocity : IComponent { public float X, Y, Z; }
public struct Health : IComponent { public int Current, Max; }
public struct Damage : IComponent { public int Value; }

// Query up to 8 components (hand-written, optimal performance)
entityManager.ForEach<Position, Velocity, Health, Damage>(
    (int entity, ref Position pos, ref Velocity vel, ref Health hp, ref Damage dmg) =>
    {
        pos.X += vel.X * deltaTime;
    });

// Query 9-16 components (source-generated)
entityManager.ForEach<T1, T2, T3, T4, T5, T6, T7, T8, T9>(...);

// Or use SystemBase for cleaner code
public class MovementSystem : SystemBase<Position, Velocity>
{
    protected override void OnUpdateEntity(int entity, ref Position pos, ref Velocity vel, float dt)
    {
        pos.X += vel.X * dt;
        pos.Y += vel.Y * dt;
        pos.Z += vel.Z * dt;
    }
}
```

### Messaging

```csharp
// doc-sample: compiles
using Strada.Core.Communication;

// Define messages as structs
public struct PlayerDamaged { public int EntityId; public int Damage; }
public struct SpawnEnemy { public float X, Y; }
public struct EnemyCount : IQuery<int> { }

// One bus for events, signals and queries
var bus = new EventBus();

// Events: any number of subscribers; the token removes this subscription
var token = bus.Subscribe<PlayerDamaged>(e => Debug.Log($"Player took {e.Damage} damage"));
bus.Publish(new PlayerDamaged { EntityId = 1, Damage = 10 });   // zero allocation
token.Dispose();

// Signals: exactly one handler, fire-and-forget
bus.RegisterSignalHandler<SpawnEnemy>(s => SpawnEnemyAt(s.X, s.Y));
bus.Send(new SpawnEnemy { X = 10, Y = 20 });

// Queries: exactly one handler, returns a value
bus.RegisterQueryHandler<EnemyCount, int>(q => 3);
int enemies = bus.Query<EnemyCount, int>(new EnemyCount());
```

### Reactive Properties

```csharp
using Strada.Core.Sync;

// Create reactive property
var health = new ReactiveProperty<int>(100);

// Subscribe to changes
health.Subscribe(value => healthBar.SetValue(value));

// Changes automatically notify subscribers
health.Value = 75; // healthBar updates automatically
```

---

## Performance

Measured against the frameworks Strada competes with, on one machine, in one interleaved run (2026-09-17 20:30). Unity 6000.3.22f1, Apple M1 Pro (8 cores), Mac OS X 26.6.2, Editor/Mono, batchmode. Median of 7 interleaved samples after 2 warm-ups per candidate; ns per operation; "alloc" = one operation allocates managed memory in steady state. Where a row has a checksum, it must agree across candidates after every sample (rows without one: see ¹). Manual `new()`, a C# event and plain arrays are the floor, not competitors. The suite was run three times; the direction of every row held in all three. Reproduce with `Tools/comparative-bench~/` (see its README); the full per-claim status is in `Documentation~/Benchmarks.md`.

> **¹ Withdrawn pending re-measurement (December 2026 audit).** Three rows measured unequal work in Strada's favour: in *child scope* the competitors registered a type and built a child container inside the timed body while Strada did not; in *tag add/remove* Unity Entities was driven one entity at a time although the suite uses its batch API elsewhere; in *create 100k* the timed body also destroyed every entity. The build, scope and churn rows have no checksum yet. The corrected suite will replace these rows.

### Messaging

| Scenario | C# event | Strada EventBus | MessagePipe | Zenject SignalBus | Strada vs best other |
|---|---:|---:|---:|---:|---:|
| Publish struct event, 1 subscriber | 3.7 ns | 10.1 ns | 14.0 ns | 1.02 µs (alloc) | 1.39x faster |
| Publish struct event, 10 subscribers | 45.6 ns | 40.3 ns | 42.9 ns | 1.83 µs (alloc) | 1.07x faster |
| Subscribe + unsubscribe churn | 183.6 ns | 477.6 ns | 489.4 ns | 1.46 µs | 1.02x faster |

### Dependency injection

| Scenario | Manual new() | Strada | VContainer | Reflex | Zenject (Extenject) | Strada vs best other |
|---|---:|---:|---:|---:|---:|---:|
| Container build, 100 transient registrations (+ first resolve not included) | 100.0 ns | 124.40 µs | 206.50 µs | 79.20 µs | 220.30 µs | 0.64x SLOWER |
| Container build, 100 types + cold resolve of each | 2.87 µs | 2.74 µs | 3.61 µs | 1.78 µs | 8.00 µs | 0.65x SLOWER |
| Child scope: create + scoped resolve + dispose | 31.2 ns | 1.06 µs | 5.77 µs | 5.30 µs | 17.02 µs | withdrawn, re-measuring ¹ |
| Singleton resolve (cached instance) | 6.8 ns | 84.5 ns | 118.9 ns | 233.2 ns | 1.76 µs | 1.41x faster |
| Transient resolve, 4-level chain (4 objects) | 183.8 ns (alloc) | 340.9 ns (alloc) | 2.51 µs (alloc) | 1.68 µs (alloc) | 11.62 µs (alloc) | 4.92x faster |

### ECS

| Scenario | Plain arrays | Strada ECS | Unity Entities 1.3 | Strada vs best other |
|---|---:|---:|---:|---:|
| Add + remove a tag component on 100k entities | 0.6 ns | 33.3 ns | 403.0 ns | withdrawn, re-measuring ¹ |
| Create 100k entities with 2 components | 11.3 ns | 255.3 ns | 495.3 ns | withdrawn, re-measuring ¹ |
| Create + destroy 100k entities one by one | 12.0 ns | 245.8 ns | 481.8 ns | 1.96x faster |
| Iterate 2 components, main thread, 100k × 10 frames | 4.2 ns | 7.4 ns | 20.7 ns | 2.79x faster |
| Iterate 2 components, Burst parallel job, 100k × 50 frames (plain arrays: main thread) | 4.4 ns | 0.3 ns | 0.5 ns | 1.46x faster |

Editor/Mono numbers. The in-package suites (`Tests/Runtime/Performance`, `Tests/Benchmarks`) measure through one harness (`Bench.Measure`: warm-up, several samples, the median) and have fixed per-test bounds, which catch only large regressions. There is no regression gate in CI: wall-clock numbers on shared runners vary too much. For a local check, record a baseline per machine with `Tools/ci/bench-compare.sh --record <unity-log> <baseline.tsv>`, then compare later runs on the same machine with `Tools/ci/bench-compare.sh <unity-log> <baseline.tsv>` (25 % tolerance by default). No baseline ships with the package; without one the script exits 2 and says it cannot read the baseline. The functional run asserts zero steady-state allocation for the paths `Tests/Runtime/Allocation` covers (entity create/destroy, publish/send/query, reactive propagation, scoped resolve, storage access); `ForEach`, pools, timers, command buffers and bindings are not covered yet.

---

## Documentation

| Document | Description |
|----------|-------------|
| [Modules](Documentation~/Modules.md) | Modular architecture, ModuleConfig, Inspector-configurable systems |
| [DI Container](Documentation~/DI.md) | Dependency injection, lifetimes, scopes |
| [ECS System](Documentation~/ECS.md) | Entities, components, queries, systems |
| [Messaging](Documentation~/Messaging.md) | EventBus: events, signals, queries |
| [Sync](Documentation~/Sync.md) | Reactive properties, bindings, EntityMediator |
| [Pooling](Documentation~/Pooling.md) | Object pools, lifecycle hooks |
| [StateMachine](Documentation~/StateMachine.md) | FSM with transitions |
| [TimerService](Documentation~/TimerService.md) | Managed timers with pause/resume |
| [Debugging](Documentation~/Debugging.md) | Troubleshooting, common issues, debugging tools |
| [Benchmarks](Documentation~/Benchmarks.md) | Full performance data |

---

## Architecture

### System Overview

```
┌─────────────────────────────────────────────────────────────────────────┐
│                          STRADA FRAMEWORK                                │
├─────────────────────────────────────────────────────────────────────────┤
│                                                                         │
│   ┌─────────────────────────┐     ┌─────────────────────────┐          │
│   │    PATTERNS LAYER       │     │      ECS LAYER          │          │
│   │                         │     │                         │          │
│   │  ┌─────────────────┐    │     │  ┌─────────────────┐    │          │
│   │  │     Views       │    │     │  │    Systems      │    │          │
│   │  │ (MonoBehaviour) │    │     │  │  (SystemBase)   │    │          │
│   │  └────────┬────────┘    │     │  └────────┬────────┘    │          │
│   │           │             │     │           │             │          │
│   │  ┌────────▼────────┐    │     │  ┌────────▼────────┐    │          │
│   │  │   Controllers   │    │     │  │    Entities     │    │          │
│   │  │  (Controller)   │    │     │  │  (EntityManager)│    │          │
│   │  └────────┬────────┘    │     │  └────────┬────────┘    │          │
│   │           │             │     │           │             │          │
│   │  ┌────────▼────────┐    │     │  ┌────────▼────────┐    │          │
│   │  │    Services     │    │     │  │   Components    │    │          │
│   │  │    (Service)    │    │     │  │  (IComponent)   │    │          │
│   │  └────────┬────────┘    │     │  └─────────────────┘    │          │
│   │           │             │     │                         │          │
│   │  ┌────────▼────────┐    │     │                         │          │
│   │  │     Models      │    │     │                         │          │
│   │  │    (Model)      │    │     │                         │          │
│   │  └─────────────────┘    │     │                         │          │
│   └────────────┬────────────┘     └────────────┬────────────┘          │
│                │                               │                        │
│                └───────────┬───────────────────┘                        │
│                            │                                            │
│                ┌───────────▼───────────┐                                │
│                │       EventBus        │                                │
│                │  (Events/Signals/     │                                │
│                │       Queries)        │                                │
│                └───────────┬───────────┘                                │
│                            │                                            │
│    ┌───────────────────────┼───────────────────────┐                    │
│    │                       │                       │                    │
│    ▼                       ▼                       ▼                    │
│ ┌──────────────┐   ┌──────────────┐   ┌──────────────────────┐         │
│ │     DI       │   │   Reactive   │   │   Sync/Mediator      │         │
│ │  Container   │   │  Properties  │   │      Registry        │         │
│ │ (Container)  │   │(ReactiveProperty) │  (EntityMediator)    │         │
│ └──────────────┘   └──────────────┘   └──────────────────────┘         │
│                                                                         │
└─────────────────────────────────────────────────────────────────────────┘
```

### Data Flow

```
┌──────────────┐   Signals     ┌──────────────┐   Component     ┌──────────┐
│  Controller  │──────────────▶│   EventBus   │───Updates──────▶│   ECS    │
│              │               │              │                 │  System  │
└──────────────┘               └──────────────┘                 └──────────┘
       ▲                              │                               │
       │                              │                               │
       │         ComponentChanged     │      Publish Events           │
       └──────────────────────────────┴───────────────────────────────┘
```

### Folder Structure

```
Packages/com.strada.core/
├── Runtime/
│   ├── DI/                    # Dependency Injection
│   │   ├── ContainerBuilder.cs
│   │   ├── Container.cs
│   │   ├── ContainerScope.cs
│   │   ├── Lifetime.cs
│   │   ├── Attributes/        # Auto-binding attributes
│   │   │   └── AutoRegisterAttribute.cs
│   │   └── AutoBinding/       # Runtime scanner
│   │       └── RuntimeAutoBindingScanner.cs
│   ├── ECS/                   # Entity Component System
│   │   ├── Core/EntityManager.cs
│   │   ├── Storage/SparseSet.cs
│   │   ├── Query/QueryBuilder.cs
│   │   ├── Systems/SystemBase.cs
│   │   └── Jobs/ParallelComponentJob.cs
│   ├── Communication/         # Unified Messaging
│   │   └── EventBus.cs
│   ├── Commands/              # Signal handler contracts
│   │   └── ICommand.cs        # ISignalHandler<T>, IAsyncSignalHandler<T>
│   ├── Sync/                  # Patterns-ECS Integration
│   │   ├── ReactiveProperty.cs
│   │   ├── ComputedProperty.cs
│   │   ├── EntityMediator.cs
│   │   └── SyncEvents.cs
│   ├── Modules/               # Modular Architecture
│   │   ├── ModuleConfig.cs        # Base module ScriptableObject
│   │   ├── IModuleBuilder.cs      # Fluent registration API
│   │   ├── ModuleBuilder.cs       # Builder implementation
│   │   ├── SystemRunner.cs        # Config-driven system execution
│   │   ├── SystemEntry.cs         # System configuration
│   │   ├── ServiceEntry.cs        # Service configuration
│   │   └── SystemAttributes.cs    # [StradaSystem] attribute
│   ├── Bootstrap/             # Application Bootstrap
│   │   ├── GameBootstrapper.cs    # Main entry point
│   │   └── GameBootstrapperConfig.cs  # Central orchestrator
│   ├── Pooling/               # Object Pooling
│   │   └── ObjectPool.cs
│   └── StateMachine/          # FSM
│       └── StateMachine.cs
├── Documentation~/            # Detailed Documentation
│   ├── Modules.md             # Modular architecture guide
│   ├── DI.md                  # Dependency injection guide
│   ├── ECS.md                 # Entity Component System guide
│   ├── Messaging.md           # EventBus messaging guide
│   ├── Sync.md                # Reactive bindings guide
│   ├── Pooling.md             # Object pooling guide
│   ├── StateMachine.md        # FSM guide
│   └── Benchmarks.md          # Performance benchmarks
├── SourceGenerationDI~/       # DI Roslyn Source Generators
│   └── StradaDISourceGenerator.cs  # DI auto-binding generation
├── SourceGenerationECS~/      # ECS Roslyn Source Generators
│   ├── StradaFactoryGenerator.cs   # Factory generation
│   └── EntityQueryGenerator.cs     # Query T9-T16 generation
├── Editor/                    # Editor Tools
└── Tests/                     # Test Suite (564 tests)
    ├── Runtime/               # Functional tests (457)
    │   └── Performance/       # Unity PerformanceTesting benchmarks (85)
    ├── Benchmarks/            # Scaling benchmarks (18)
    └── Stress/                # Stress tests (4)
```

---

## API Reference

### ContainerBuilder

```csharp
// Register interface → implementation
builder.Register<IService, ServiceImpl>(Lifetime.Singleton);

// Register concrete type
builder.Register<MyService>(Lifetime.Transient);

// Register factory
builder.RegisterFactory<IService>(c => new ServiceImpl(c.Resolve<IDep>()));

// Register instance
builder.RegisterInstance<IConfig>(configInstance);

// Build container
IContainer container = builder.Build();
```

### IContainer

```csharp
T Resolve<T>() where T : class;
object Resolve(Type type);
bool TryResolve<T>(out T instance) where T : class;
bool IsRegistered<T>() where T : class;
IContainerScope CreateScope();
```

### EntityManager

```csharp
Entity CreateEntity();
void DestroyEntity(Entity entity);
bool Exists(Entity entity);

void AddComponent<T>(Entity entity, T component) where T : unmanaged, IComponent;
void RemoveComponent<T>(Entity entity) where T : unmanaged, IComponent;
bool HasComponent<T>(Entity entity) where T : unmanaged, IComponent;
T GetComponent<T>(Entity entity) where T : unmanaged, IComponent;
void SetComponent<T>(Entity entity, T component) where T : unmanaged, IComponent;
```

### EventBus

```csharp
// Events (publish/subscribe)
SubscriptionToken Subscribe<TEvent>(Action<TEvent> handler) where TEvent : struct;
void Publish<TEvent>(TEvent evt) where TEvent : struct;
void Publish<TEvent>(ref TEvent evt) where TEvent : struct;
int GetSubscriberCount<TEvent>() where TEvent : struct;

// Signals (one handler, fire-and-forget; Send throws when no handler is registered)
SubscriptionToken RegisterSignalHandler<TSignal>(Action<TSignal> handler) where TSignal : struct;
SubscriptionToken RegisterSignalHandler<TSignal>(ISignalHandler<TSignal> handler) where TSignal : struct;
void Send<TSignal>(TSignal signal) where TSignal : struct;
bool HasSignalHandler<TSignal>() where TSignal : struct;

// Queries (one handler, returns a value; Query throws when no handler is registered)
SubscriptionToken RegisterQueryHandler<TQuery, TResult>(Func<TQuery, TResult> handler) where TQuery : struct, IQuery<TResult>;
TResult Query<TQuery, TResult>(TQuery query) where TQuery : struct, IQuery<TResult>;

// Async
ValueTask SendAsync<TSignal>(TSignal signal, CancellationToken ct = default) where TSignal : struct;
ValueTask<TResult> QueryAsync<TQuery, TResult>(TQuery query, CancellationToken ct = default) where TQuery : struct, IAsyncQuery<TResult>;
SubscriptionToken RegisterAsyncSignalHandler<TSignal>(Func<TSignal, CancellationToken, ValueTask> handler) where TSignal : struct;
SubscriptionToken RegisterAsyncQueryHandler<TQuery, TResult>(Func<TQuery, CancellationToken, ValueTask<TResult>> handler) where TQuery : struct, IAsyncQuery<TResult>;

// Editor tooling hook (null when nothing is watching)
IMessageObserver Observer { get; set; }
```

### ReactiveProperty

```csharp
var prop = new ReactiveProperty<int>(initialValue);

prop.Value;                          // Get current value
prop.Value = newValue;               // Set and notify
prop.SetWithoutNotify(value);        // Set without notification
prop.Subscribe(handler);             // Subscribe to changes
prop.SubscribeAndInvoke(handler);    // Subscribe and call immediately
prop.Unsubscribe(handler);           // Remove subscription
```

### ObjectPool

```csharp
var pool = new ObjectPool<Enemy>(
    factory: () => new Enemy(),
    onSpawn: e => e.Reset(),
    onDespawn: e => e.Cleanup(),
    initialSize: 10,
    maxSize: 100
);

Enemy enemy = pool.Spawn();
pool.Despawn(enemy);
pool.Prewarm(20);
pool.Clear();
```

### StateMachine

```csharp
var fsm = new StateMachine<IState>();

fsm.AddState(new IdleState());
fsm.AddState(new WalkState());
fsm.AddState(new AttackState());

fsm.AddTransition<IdleState, WalkState>(() => input.IsMoving);
fsm.AddTransition<WalkState, IdleState>(() => !input.IsMoving);
fsm.AddAnyTransition<AttackState>(() => input.IsAttacking);

fsm.Start<IdleState>();
fsm.Update(deltaTime);
```

---

## Testing

This repository is a Unity *package*: it has no `Assets/` or `ProjectSettings/`, so no Unity
binary can open it directly. The scripts below synthesise the host project the Test Runner
needs (including the mandatory `testables` entry, without which zero tests are discovered).

Check what your machine can do first:

```bash
./Tools/ci/doctor.sh
```

The toolchain is resolved by `Tools/ci/unity-env.sh`. It uses Unity's own CLI (`unity`,
shipped July 2026) when it is installed — for locating the editor and, in CI, for
provisioning it with `unity install` — and otherwise falls back to a Hub installation or an
explicit `UNITY` path. Nothing here *requires* the CLI.

```bash
brew install --cask unity-cli     # optional; see docs.unity.com/en-us/unity-cli
unity install 6000.5.7f1          # the version this package targets
```

`run-tests.sh` uses `unity test` when the CLI is present and drives the editor in batchmode
when it is not. Both write the same NUnit XML, so the output is identical either way; both
paths are exercised. The CLI path additionally passes `--allow-install`, which provisions the
editor named in the project's `ProjectVersion.txt` — that is what lets a clean CI runner work
with no separate install step. Extra arguments are forwarded to the editor:

```bash
./Tools/ci/run-tests.sh /tmp/StradaBench playmode -testCategory "Performance"
```

Note that Unity marks the CLI experimental; the batchmode fallback is kept for that reason.

```bash
# Build the host project once, then compile and run the suite
./Tools/ci/assemble-bench-project.sh "$PWD" /tmp/StradaBench
./Tools/ci/compile.sh   /tmp/StradaBench            # exit 1 on any compiler error
./Tools/ci/run-tests.sh /tmp/StradaBench editmode   # Tests/Editor
./Tools/ci/run-tests.sh /tmp/StradaBench playmode   # Tests/Runtime; prints total/passed/failed

# Functional tests only
./Tools/ci/run-tests.sh /tmp/StradaBench playmode -testCategory "!Performance;!Benchmark"
```

The exit code of `run-tests.sh` is the verdict, in this order: Unity's own exit code when it
is non-zero; `2` when the results file is missing or unparsable; `3` when zero tests ran (a
host project without `testables`); `1` when any test failed or was inconclusive; `0`
otherwise. `Tools/ci/tests/run-tests-gate.sh` proves every row of that table with stand-in
Unity executables and needs no Unity at all.

`Tests/Runtime` targets all platforms, so those tests run under `playmode`; `Tests/Editor`
holds the `editmode` tests.

Set `UNITY` to pin an exact editor executable, or `STRADA_UNITY_VERSION` to pick a different
installed version. Both are read by every script, and the version also steers the host
project's `ProjectVersion.txt`, so export them once:

```bash
export STRADA_UNITY_VERSION=6000.3.22f1
export UNITY=/Applications/Unity/Hub/Editor/6000.3.22f1/Unity.app/Contents/MacOS/Unity
```

### Without Unity

Two checks need only the .NET SDK pinned in `global.json`:

```bash
./Tools/ci/build-generators.sh verify   # the shipped analyzer DLL matches a fresh build
./Tools/ci/build-generators.sh install  # rebuild it after changing a generator, then commit
dotnet test Tools/dotnet-tests~         # unit tests for engine-free logic (e.g. PlaythroughVerdict)
```

The generator build is deterministic and path-mapped, so `verify` gives the same answer on
every machine; CI runs it, the gate tests and the dotnet tests on every push.

---

## License

Proprietary - All rights reserved

---

## Contributing

This is a private framework. For bug reports or feature requests, contact the maintainer.

---

*Built for Unity 6 with performance and clean architecture in mind.*
