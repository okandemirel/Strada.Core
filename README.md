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

Measured against the frameworks Strada competes with, on one machine: three interleaved runs of the comparative suite on commit `ff2c629` (2026-12-15 14:05, load average 5.6–7.9). Unity 6000.3.22f1, Apple M1 Pro (8 cores), Mac OS X 27.0.1, Editor/Mono, batchmode. Median of interleaved samples (7 after 2 warm-ups per candidate; the heavy build and ECS structural rows use 5 after 1–2); ns per operation. The absolute numbers are run 1; the last column is the range of Strada's ratio over the three runs. Every row has a work-specific checksum, checked after every warm-up and every sample of every candidate. Manual `new()`, a C# event and plain arrays are the floor, not competitors. In the Editor, Strada is ahead of the best other framework on every row in all three runs; the IL2CPP player results follow the Editor tables. Reproduce with `Tools/comparative-bench~/` (see its README); the full per-claim status is in `Documentation~/Benchmarks.md`.

Read the tables with these limits:

- **One machine.** These are medians from one Apple M1 Pro; other hardware, and the same machine under other load, will give other numbers.
- **"Fastest path per ECS" rows compare each library's own batch API** (Unity Entities: query batch, or batch create with bulk component copy; Strada: the by-component batch calls, or `CreateEntities` with component value arrays). The "per-entity on every ECS" rows drive both one entity at a time.
- **The by-component tag rows measure Strada's trusted path**, including the "after the source's membership changed" row, whose replacements go through `EntityManager`. After raw storage access (`GetSparseSet()`, a writable pointer or slice, an add by bare index, a generated 9–16 component query) the next by-component call first reads every member of the storage once. No row measures that case; a scratch measurement described in `Tools/comparative-bench~/README.md` puts that add behind Unity Entities' query batch.
- **Allocation is an Editor measurement.** "(alloc)" comes from Unity's allocation callback: one operation in steady state allocates managed memory; no marker means it measured zero; " ·" means not measured. In a player the GC allocation recorder reports nothing, so the player numbers below carry no allocation information.

### Messaging

| Scenario | C# event | Strada EventBus | MessagePipe | Zenject SignalBus | Strada vs best other (run 1) | Range over 3 runs |
|---|---:|---:|---:|---:|---:|---:|
| Publish struct event, 1 subscriber | 3.8 ns | 8.5 ns | 13.9 ns | 668.2 ns (alloc) | 1.63x faster | 1.61–1.63x |
| Publish struct event, 10 subscribers | 24.4 ns | 41.7 ns | 46.6 ns | 1.20 µs (alloc) | 1.12x faster | 1.07–1.12x |
| Subscribe + unsubscribe churn (one subscribe and one unsubscribe per op) | 411.7 ns (alloc) | 295.6 ns (alloc) | 407.5 ns (alloc) | 1.21 µs (alloc) | 1.38x faster | 1.37–1.40x |

### Dependency injection

| Scenario | Manual new() | Strada | VContainer | Reflex | Zenject (Extenject) | Strada vs best other (run 1) | Range over 3 runs |
|---|---:|---:|---:|---:|---:|---:|---:|
| Container build, 100 transient registrations (+ first resolve not included); Strada validated (ValidateOnBuild on: Editor/Development default) | 0.0 ns | 49.60 µs (alloc) | 182.20 µs (alloc) | 69.20 µs (alloc) | 78.40 µs (alloc) | 1.40x faster | 1.20–1.40x |
| Container build, release (no validation): 100 transient registrations (+ first resolve not included); Strada ValidateOnBuild off (release-player default) | 0.0 ns | 38.70 µs (alloc) | 177.60 µs (alloc) | 69.00 µs (alloc) | 78.30 µs (alloc) | 1.78x faster | 1.38–1.78x |
| Container build, 100 types + cold resolve of each | 2.33 µs (alloc) | 671.0 ns (alloc) | 3.23 µs (alloc) | 1.56 µs (alloc) | 4.68 µs (alloc) | 2.33x faster | 1.87–2.33x |
| Child scope, type registered inside the scope: create + register + resolve + dispose | 54.2 ns (alloc) | 1.17 µs (alloc) | 5.28 µs (alloc) | 5.09 µs (alloc) | 12.18 µs (alloc) | 4.34x faster | 4.34–5.11x |
| Child scope, scoped type registered on the parent: create + resolve + dispose | 59.5 ns (alloc) | 788.6 ns (alloc) | 4.34 µs (alloc) | 4.38 µs (alloc) | — | 5.50x faster | 5.50–6.19x |
| Child scope, scoped type registered on a parent that also holds 100 transients: create + resolve + dispose | 61.4 ns (alloc) | 779.3 ns (alloc) | 4.21 µs (alloc) | 70.20 µs (alloc) | — | 5.40x faster | 5.40–6.05x |
| Singleton resolve (cached instance) | 2.4 ns | 72.3 ns | 110.3 ns | 185.5 ns | 1.05 µs | 1.53x faster | 1.53–2.36x |
| Transient resolve, 4-level chain (4 objects) | 163.4 ns (alloc) | 228.8 ns (alloc) | 2.28 µs (alloc) | 1.51 µs (alloc) | 7.57 µs (alloc) | 6.62x faster | 5.00–6.62x |

### ECS

| Scenario | Plain arrays | Strada ECS | Unity Entities 1.3 | Strada vs best other (run 1) | Range over 3 runs |
|---|---:|---:|---:|---:|---:|
| Add a zero-size tag component on 100k entities, fastest path per ECS (Unity Entities: query batch; Strada: batch by component) | 0.6 ns · | 0.3 ns · | 0.6 ns · | 2.19x faster | 2.01–2.78x |
| Add a zero-size tag component on 100k entities, fastest path per ECS (Unity Entities: query batch; Strada: batch by component), after the source's membership changed (one holder destroyed and re-created per entity) | 0.6 ns · | 0.2 ns · | 0.5 ns · | 2.62x faster | 2.25–2.62x |
| Add a zero-size tag component on 100k entities, per-entity on every ECS | 0.6 ns · | 36.0 ns · | 369.9 ns · | 10.28x faster | 10.25–10.40x |
| Create 100k entities with 2 components, fastest path per ECS (Unity Entities: batch create + bulk component copy; Strada: batch create with component value arrays) | 7.9 ns · | 14.0 ns · | 15.6 ns · | 1.12x faster | 1.12–1.23x |
| Create 100k entities with 2 components, per-entity on every ECS | 8.6 ns · | 125.2 ns · | 482.0 ns · | 3.85x faster | 3.68–3.85x |
| Create + destroy 100k entities, per-entity on every ECS | 8.4 ns · | 269.6 ns · | 690.7 ns · | 2.56x faster | 2.51–2.58x |
| Iterate 2 components, main thread, managed (no Burst either side), 100k × 10 frames | 4.4 ns · | 7.4 ns · | 20.6 ns · | 2.80x faster | 2.77–2.80x |
| Iterate 2 components, Burst parallel job, 100k × 50 frames (plain arrays: main thread) | 4.5 ns · | 0.4 ns · | 0.5 ns · | 1.35x faster | 1.27–1.43x |
| Remove a zero-size tag component on 100k entities, fastest path per ECS (Unity Entities: query batch; Strada: batch by component) | 0.6 ns · | 0.1 ns · | 0.6 ns · | 8.52x faster | 7.42–8.54x |
| Remove a zero-size tag component on 100k entities, per-entity on every ECS | 0.6 ns · | 40.8 ns · | 275.0 ns · | 6.75x faster | 6.00–6.75x |

### IL2CPP player

The same suite on the same commit in a macOS IL2CPP Release player (arm64; IL2CPP compiler configuration Release, code generation OptimizeSpeed, managed stripping Minimal; not a development build), three runs back to back on 2026-12-16 07:40. The machine was busy: the 1-minute load average was 40.6–41.8 at the start of the runs and 40.8–44.0 at their end, against 5.6–7.9 for the Editor runs, so read small margins as noise. Each row gives Strada and the best other framework from run 1, then Strada's ratio in each run (above 1: Strada faster); the best other framework is the same in all three runs. There is no allocation column: the GC allocation recorder reports nothing in a player. In this player the container constructs through `ConstructorInfo.Invoke`: a probe that resolves a transient 20 times finds no compiled activator (`path=reflection (no compiled activator)`).

Strada is ahead on 19 of the 21 rows in all three runs. The other two:

- **Publish struct event, 10 subscribers:** 1.19x in run 1, level with MessagePipe in runs 2 and 3 (38.0 against 37.5 ns, and 36.6 against 36.5 ns).
- **Container build with Strada's validation on:** 0.89x, 1.05x and 0.84x against Reflex. A release player skips that validation by default; with it off (the next row) Strada leads in all three runs.

#### Messaging

| Scenario | Strada (run 1) | Best other (run 1) | Run 1 | Run 2 | Run 3 |
|---|---:|---:|---:|---:|---:|
| Publish struct event, 1 subscriber | 8.7 ns | 9.3 ns (MessagePipe) | 1.06x | 1.03x | 1.04x |
| Publish struct event, 10 subscribers | 38.9 ns | 46.3 ns (MessagePipe) | 1.19x | 0.99x SLOWER | 0.997x SLOWER |
| Subscribe + unsubscribe churn (one subscribe and one unsubscribe per op) | 213.6 ns | 313.4 ns (MessagePipe) | 1.47x | 1.46x | 1.42x |

#### Dependency injection

| Scenario | Strada (run 1) | Best other (run 1) | Run 1 | Run 2 | Run 3 |
|---|---:|---:|---:|---:|---:|
| Container build, 100 transient registrations (+ first resolve not included); Strada validated (ValidateOnBuild on: Editor/Development default) | 34.50 µs | 30.80 µs (Reflex) | 0.89x SLOWER | 1.05x | 0.84x SLOWER |
| Container build, release (no validation): 100 transient registrations (+ first resolve not included); Strada ValidateOnBuild off (release-player default) | 26.70 µs | 30.90 µs (Reflex) | 1.16x | 1.03x | 1.08x |
| Container build, 100 types + cold resolve of each | 994.0 ns | 1.10 µs (Reflex) | 1.11x | 1.17x | 1.11x |
| Child scope, type registered inside the scope: create + register + resolve + dispose | 977.7 ns | 3.31 µs (VContainer) | 3.38x | 3.04x | 5.21x |
| Child scope, scoped type registered on the parent: create + resolve + dispose | 558.5 ns | 2.56 µs (Reflex) | 4.59x | 5.12x | 5.66x |
| Child scope, scoped type registered on a parent that also holds 100 transients: create + resolve + dispose | 481.6 ns | 2.43 µs (VContainer) | 5.05x | 5.00x | 6.58x |
| Singleton resolve (cached instance) | 24.7 ns | 49.9 ns (VContainer) | 2.02x | 2.02x | 2.05x |
| Transient resolve, 4-level chain (4 objects) | 828.6 ns | 1.02 µs (VContainer) | 1.23x | 1.15x | 1.13x |

#### ECS

| Scenario | Strada (run 1) | Best other (run 1) | Run 1 | Run 2 | Run 3 |
|---|---:|---:|---:|---:|---:|
| Add a zero-size tag component on 100k entities, fastest path per ECS (Unity Entities: query batch; Strada: batch by component) | 0.3 ns | 0.5 ns (Unity Entities 1.3) | 1.85x | 1.70x | 1.75x |
| Add a zero-size tag component on 100k entities, fastest path per ECS (Unity Entities: query batch; Strada: batch by component), after the source's membership changed (one holder destroyed and re-created per entity) | 0.3 ns | 0.6 ns (Unity Entities 1.3) | 1.60x | 1.79x | 1.44x |
| Add a zero-size tag component on 100k entities, per-entity on every ECS | 15.0 ns | 186.5 ns (Unity Entities 1.3) | 12.43x | 13.01x | 12.26x |
| Create 100k entities with 2 components, fastest path per ECS (Unity Entities: batch create + bulk component copy; Strada: batch create with component value arrays) | 4.0 ns | 7.1 ns (Unity Entities 1.3) | 1.77x | 1.99x | 1.86x |
| Create 100k entities with 2 components, per-entity on every ECS | 46.1 ns | 195.3 ns (Unity Entities 1.3) | 4.24x | 4.50x | 4.91x |
| Create + destroy 100k entities, per-entity on every ECS | 76.2 ns | 311.2 ns (Unity Entities 1.3) | 4.08x | 4.11x | 4.24x |
| Iterate 2 components, main thread, managed (no Burst either side), 100k × 10 frames | 3.6 ns | 11.2 ns (Unity Entities 1.3) | 3.13x | 3.44x | 3.63x |
| Iterate 2 components, Burst parallel job, 100k × 50 frames (plain arrays: main thread) | 0.3 ns | 0.5 ns (Unity Entities 1.3) | 1.55x | 1.25x | 1.16x |
| Remove a zero-size tag component on 100k entities, fastest path per ECS (Unity Entities: query batch; Strada: batch by component) | 0.1 ns | 0.5 ns (Unity Entities 1.3) | 6.71x | 6.12x | 6.86x |
| Remove a zero-size tag component on 100k entities, per-entity on every ECS | 9.6 ns | 173.2 ns (Unity Entities 1.3) | 17.96x | 15.48x | 16.05x |

The in-package suites (`Tests/Runtime/Performance`, `Tests/Benchmarks`) measure through one harness (`Bench.Measure`: warm-up, several samples, the median) and have fixed per-test bounds, which catch only large regressions; on `ff2c629` they passed 129/129 in each of two Editor/Mono runs. There is no regression gate in CI: wall-clock numbers on shared runners vary too much. For a local check, record a baseline per machine with `Tools/ci/bench-compare.sh --record <unity-log> <baseline.tsv>`, then compare later runs on the same machine with `Tools/ci/bench-compare.sh <unity-log> <baseline.tsv>` (25 % tolerance by default). No baseline ships with the package; without one the script exits 2 and says it cannot read the baseline. The functional run asserts zero steady-state allocation for the paths `Tests/Runtime/Allocation` covers (entity create/destroy, publish/send/query, reactive propagation, scoped resolve, storage access); `ForEach`, pools, timers, command buffers and bindings are not covered yet.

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
