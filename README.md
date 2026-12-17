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

Measured against the frameworks Strada competes with, on one machine: three interleaved runs of the comparative suite on commit `d03d448` (2026-12-16 18:33; busy machine: 1-minute load average 22.2 at the start, 39.9–44.3 at the end of each run). Unity 6000.3.22f1, Apple M1 Pro (8 cores), Mac OS X 27.0.1, Editor/Mono, batchmode. Median of interleaved samples (7 after 2 warm-ups per candidate; the heavy build and ECS structural rows use 5 after 1–2); ns per operation. The absolute numbers are run 1; the last column is the range of Strada's ratio over the three runs. Every row has a work-specific checksum, checked after every warm-up and every sample of every candidate. Manual `new()`, a C# event and plain arrays are the floor, not competitors. In the Editor, Strada is ahead of the best other framework on every row in all three runs; the IL2CPP player results follow the Editor tables, with the three rows where Strada is not ahead in every player run. Reproduce with `Tools/comparative-bench~/` (see its README); the full per-claim status is in `Documentation~/Benchmarks.md`.

Read the tables with these limits:

- **One machine.** These are medians from one Apple M1 Pro under a 1-minute load average of 22–44; other hardware, and the same machine under other load, will give other numbers.
- **Some floor cells are above Strada.** In the Editor these are load spikes in single runs: the C# event on ten subscribers measured 49.9 ns in run 1 (25.4 and 25.0 ns in runs 2 and 3), plain arrays on the fastest-path create 32.9 and 26.7 ns in runs 1 and 3 (7.9 ns in run 2), and Manual `new()` on the validated build 100.0 ns in runs 1 and 3 (0.0 ns in run 2). In the IL2CPP player the plain-array fastest-path create measures 13.7–15.0 ns against Strada's 3.6 ns in every run.
- **"Fastest path per ECS" rows compare each library's own batch API** (Unity Entities: query batch, or batch create with bulk component copy; Strada: the by-component batch calls, or `CreateEntities` with component value arrays). The "per-entity on every ECS" rows drive both one entity at a time.
- **The by-component tag rows measure Strada's trusted path**, including the "after the source's membership changed" row, whose replacements go through `EntityManager`. After raw storage access (`GetSparseSet()`, a writable pointer or slice, an add by bare index, a generated 9–16 component query) the next by-component call first reads every member of the storage once. No row measures that case; a scratch measurement described in `Tools/comparative-bench~/README.md` puts that add behind Unity Entities' query batch.
- **Allocation is an Editor measurement.** "(alloc)" comes from Unity's allocation callback: one operation in steady state allocates managed memory; no marker means it measured zero; " ·" means not measured. In a player the GC allocation recorder reports nothing, so the player numbers below carry no allocation information.

### Messaging

| Scenario | C# event | Strada EventBus | MessagePipe | Zenject SignalBus | Strada vs best other (run 1) | Range over 3 runs |
|---|---:|---:|---:|---:|---:|---:|
| Publish struct event, 1 subscriber | 3.9 ns | 8.8 ns | 14.2 ns | 1.06 µs (alloc) | 1.61x faster | 1.61–1.65x |
| Publish struct event, 10 subscribers | 49.9 ns | 43.1 ns | 47.2 ns | 1.88 µs (alloc) | 1.09x faster | 1.09–1.11x |
| Subscribe + unsubscribe churn (one subscribe and one unsubscribe per op) | 518.5 ns (alloc) | 428.8 ns (alloc) | 579.8 ns (alloc) | 1.69 µs (alloc) | 1.35x faster | 1.35–1.50x |

### Dependency injection

| Scenario | Manual new() | Strada | VContainer | Reflex | Zenject (Extenject) | Strada vs best other (run 1) | Range over 3 runs |
|---|---:|---:|---:|---:|---:|---:|---:|
| Container build, 100 transient registrations (+ first resolve not included); Strada validated (ValidateOnBuild on: Editor/Development default) | 100.0 ns | 68.70 µs (alloc) | 229.60 µs (alloc) | 88.40 µs (alloc) | 120.20 µs (alloc) | 1.29x faster | 1.22–1.42x |
| Container build, release (no validation): 100 transient registrations (+ first resolve not included); Strada ValidateOnBuild off (release-player default) | 0.0 ns | 52.60 µs (alloc) | 209.00 µs (alloc) | 89.20 µs (alloc) | 133.80 µs (alloc) | 1.70x faster | 1.59–1.70x |
| Container build, 100 types + cold resolve of each | 2.63 µs (alloc) | 779.0 ns (alloc) | 3.69 µs (alloc) | 1.74 µs (alloc) | 7.14 µs (alloc) | 2.23x faster | 2.17–2.23x |
| Child scope, type registered inside the scope: create + register + resolve + dispose | 61.0 ns (alloc) | 1.24 µs (alloc) | 5.87 µs (alloc) | 5.37 µs (alloc) | 17.91 µs (alloc) | 4.34x faster | 4.34–5.06x |
| Child scope, scoped type registered on the parent: create + resolve + dispose | 53.1 ns (alloc) | 738.3 ns (alloc) | 4.07 µs (alloc) | 4.26 µs (alloc) | — | 5.52x faster | 5.52–6.27x |
| Child scope, scoped type registered on a parent that also holds 100 transients: create + resolve + dispose | 57.6 ns (alloc) | 770.7 ns (alloc) | 4.35 µs (alloc) | 73.12 µs (alloc) | — | 5.64x faster | 5.64–6.08x |
| Singleton resolve (cached instance) | 2.6 ns | 72.4 ns | 113.4 ns | 202.3 ns | 1.73 µs | 1.57x faster | 1.57–2.34x |
| Transient resolve, 4-level chain (4 objects) | 162.7 ns (alloc) | 314.1 ns (alloc) | 2.60 µs (alloc) | 1.65 µs (alloc) | 11.91 µs (alloc) | 5.27x faster | 5.27–6.31x |

### ECS

| Scenario | Plain arrays | Strada ECS | Unity Entities 1.3 | Strada vs best other (run 1) | Range over 3 runs |
|---|---:|---:|---:|---:|---:|
| Add a zero-size tag component on 100k entities, fastest path per ECS (Unity Entities: query batch; Strada: batch by component) | 0.7 ns · | 0.2 ns · | 0.7 ns · | 2.65x faster | 2.33–2.65x |
| Add a zero-size tag component on 100k entities, fastest path per ECS (Unity Entities: query batch; Strada: batch by component), after the source's membership changed (one holder destroyed and re-created per entity) | 0.7 ns · | 0.3 ns · | 0.6 ns · | 2.51x faster | 1.86–2.51x |
| Add a zero-size tag component on 100k entities, per-entity on every ECS | 0.7 ns · | 37.2 ns · | 383.1 ns · | 10.31x faster | 10.20–10.41x |
| Create 100k entities with 2 components, fastest path per ECS (Unity Entities: batch create + bulk component copy; Strada: batch create with component value arrays) | 32.9 ns · | 15.0 ns · | 19.3 ns · | 1.29x faster | 1.29–1.40x |
| Create 100k entities with 2 components, per-entity on every ECS | 6.7 ns · | 131.4 ns · | 497.6 ns · | 3.79x faster | 3.49–3.79x |
| Create + destroy 100k entities, per-entity on every ECS | 8.5 ns · | 289.2 ns · | 717.8 ns · | 2.48x faster | 2.38–2.48x |
| Iterate 2 components, main thread, managed (no Burst either side), 100k × 10 frames | 4.8 ns · | 7.6 ns · | 21.5 ns · | 2.82x faster | 2.78–2.83x |
| Iterate 2 components, Burst parallel job, 100k × 50 frames (plain arrays: main thread) | 4.6 ns · | 0.4 ns · | 0.6 ns · | 1.48x faster | 1.46–1.49x |
| Remove a zero-size tag component on 100k entities, fastest path per ECS (Unity Entities: query batch; Strada: batch by component) | 0.6 ns · | 0.1 ns · | 0.6 ns · | 6.82x faster | 6.61–7.59x |
| Remove a zero-size tag component on 100k entities, per-entity on every ECS | 0.6 ns · | 42.2 ns · | 285.2 ns · | 6.75x faster | 5.98–6.75x |

### IL2CPP player

The same suite on the same commit in a macOS IL2CPP Release player (arm64; IL2CPP compiler configuration Release, code generation OptimizeSpeed, managed stripping Minimal; not a development build), three runs back to back on 2026-12-16 18:36–18:37, right after the Editor runs. The 1-minute load average was 34.3, 39.5 and 42.7 at the start of the three runs and 39.5, 42.7 and 41.3 at their end, so read small margins as noise. The tables have the Editor tables' form: run 1's numbers, Strada's ratio in run 1 and its range over the three runs. There is no allocation marker: the GC allocation recorder reports nothing in a player (a probe body that allocates `object[16]` reports no allocation). Nothing is compiled at run time in this player (`dynamicCodeSupported=False`; a probe that resolves a transient 20 times finds no compiled activator), so a type registered with plain `Register<T>` is constructed by its generated constructor call (`GeneratedConstructors`) and any other type through `ConstructorInfo.Invoke`. On `ff2c629`, before the generated calls, the 4-level transient chain took 828.6 ns here; on `d03d448` it takes 197.1 ns.

Strada is ahead on 18 of the 21 rows in all three runs. The other three:

- **Publish struct event, 10 subscribers: a shared floor, not a win.** The C# event, Strada and MessagePipe all sit at the cost of ten handler bodies, about 36–37 ns: 36.45, 36.94 and 36.63 ns in run 1, 37.22, 36.46 and 36.82 in run 2, 36.71, 36.33 and 36.86 in run 3 (C# event, Strada, MessagePipe). Strada's ratio is 0.99x, 1.01x and 1.01x; the differences are noise, and this row is not won. Twenty alternating player runs made for the IL2CPP build-path change gave the same picture (medians: C# event 36.60 ns, Strada 36.61, MessagePipe 36.89).
- **Container build with Strada's validation on:** 0.92x against Reflex in run 1 (30.60 against 28.10 µs), then 1.21x and 1.14x. A release player skips that validation by default.
- **Container build with validation off (the release-player default):** 0.98x against Reflex in run 1 (34.80 against 34.10 µs), then 1.18x and 1.30x. In run 1 Strada's unvalidated build measured slower than its validated one, which points at noise in that run, but Strada is not ahead in every run.

#### Messaging

| Scenario | C# event | Strada EventBus | MessagePipe | Zenject SignalBus | Strada vs best other (run 1) | Range over 3 runs |
|---|---:|---:|---:|---:|---:|---:|
| Publish struct event, 1 subscriber | 3.6 ns | 8.8 ns | 9.4 ns | 337.0 ns | 1.06x faster | 1.05–1.06x |
| Publish struct event, 10 subscribers | 36.4 ns | 36.9 ns | 36.6 ns | 475.4 ns | 0.99x SLOWER | 0.99–1.01x |
| Subscribe + unsubscribe churn (one subscribe and one unsubscribe per op) | 346.0 ns | 211.4 ns | 308.6 ns | 749.6 ns | 1.46x faster | 1.43–1.50x |

#### Dependency injection

| Scenario | Manual new() | Strada | VContainer | Reflex | Zenject (Extenject) | Strada vs best other (run 1) | Range over 3 runs |
|---|---:|---:|---:|---:|---:|---:|---:|
| Container build, 100 transient registrations (+ first resolve not included); Strada validated (ValidateOnBuild on: Editor/Development default) | 0.0 ns | 30.60 µs | 50.60 µs | 28.10 µs | 53.00 µs | 0.92x SLOWER | 0.92–1.21x |
| Container build, release (no validation): 100 transient registrations (+ first resolve not included); Strada ValidateOnBuild off (release-player default) | 0.0 ns | 34.80 µs | 52.00 µs | 34.10 µs | 53.50 µs | 0.98x SLOWER | 0.98–1.30x |
| Container build, 100 types + cold resolve of each | 1.09 µs | 678.0 ns | 1.32 µs | 1.07 µs | 2.63 µs | 1.58x faster | 1.33–1.58x |
| Child scope, type registered inside the scope: create + register + resolve + dispose | 20.1 ns | 870.0 ns | 2.96 µs | 3.34 µs | 9.55 µs | 3.40x faster | 3.40–6.31x |
| Child scope, scoped type registered on the parent: create + resolve + dispose | 22.0 ns | 300.8 ns | 2.27 µs | 2.58 µs | — | 7.55x faster | 7.55–8.61x |
| Child scope, scoped type registered on a parent that also holds 100 transients: create + resolve + dispose | 23.4 ns | 308.0 ns | 2.15 µs | 33.78 µs | — | 6.98x faster | 6.98–8.05x |
| Singleton resolve (cached instance) | 3.5 ns | 26.0 ns | 47.2 ns | 58.9 ns | 315.0 ns | 1.81x faster | 1.81–2.01x |
| Transient resolve, 4-level chain (4 objects) | 74.6 ns | 197.1 ns | 967.6 ns | 1.21 µs | 3.72 µs | 4.91x faster | 4.91–5.07x |

#### ECS

| Scenario | Plain arrays | Strada ECS | Unity Entities 1.3 | Strada vs best other (run 1) | Range over 3 runs |
|---|---:|---:|---:|---:|---:|
| Add a zero-size tag component on 100k entities, fastest path per ECS (Unity Entities: query batch; Strada: batch by component) | 0.0 ns | 0.3 ns | 0.5 ns | 1.66x faster | 1.66–2.10x |
| Add a zero-size tag component on 100k entities, fastest path per ECS (Unity Entities: query batch; Strada: batch by component), after the source's membership changed (one holder destroyed and re-created per entity) | 0.0 ns | 0.3 ns | 0.5 ns | 1.66x faster | 1.50–1.88x |
| Add a zero-size tag component on 100k entities, per-entity on every ECS | 0.1 ns | 14.7 ns | 180.6 ns | 12.25x faster | 11.98–12.34x |
| Create 100k entities with 2 components, fastest path per ECS (Unity Entities: batch create + bulk component copy; Strada: batch create with component value arrays) | 13.7 ns | 3.6 ns | 5.8 ns | 1.63x faster | 1.63–2.09x |
| Create 100k entities with 2 components, per-entity on every ECS | 14.6 ns | 44.6 ns | 188.5 ns | 4.22x faster | 4.22–4.28x |
| Create + destroy 100k entities, per-entity on every ECS | 14.3 ns | 74.4 ns | 297.0 ns | 3.99x faster | 3.99–4.11x |
| Iterate 2 components, main thread, managed (no Burst either side), 100k × 10 frames | 0.4 ns | 3.4 ns | 11.0 ns | 3.25x faster | 3.25–3.80x |
| Iterate 2 components, Burst parallel job, 100k × 50 frames (plain arrays: main thread) | 0.4 ns | 0.3 ns | 0.5 ns | 1.30x faster | 1.19–1.37x |
| Remove a zero-size tag component on 100k entities, fastest path per ECS (Unity Entities: query batch; Strada: batch by component) | 0.0 ns | 0.1 ns | 0.5 ns | 6.36x faster | 6.15–6.58x |
| Remove a zero-size tag component on 100k entities, per-entity on every ECS | 0.0 ns | 9.6 ns | 152.2 ns | 15.81x faster | 15.81–15.95x |

The in-package suites (`Tests/Runtime/Performance`, `Tests/Benchmarks`) measure through one harness (`Bench.Measure`: warm-up, several samples, the median) and have fixed per-test bounds, which catch only large regressions; on `d03d448` they passed 129/129 in each of two Editor/Mono runs. There is no regression gate in CI: wall-clock numbers on shared runners vary too much. For a local check, record a baseline per machine with `Tools/ci/bench-compare.sh --record <unity-log> <baseline.tsv>`, then compare later runs on the same machine with `Tools/ci/bench-compare.sh <unity-log> <baseline.tsv>` (25 % tolerance by default). No baseline ships with the package; without one the script exits 2 and says it cannot read the baseline. The functional run asserts zero steady-state allocation for the paths `Tests/Runtime/Allocation` covers (entity create/destroy, publish/send/query, reactive propagation, scoped resolve, storage access); `ForEach`, pools, timers, command buffers and bindings are not covered yet.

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
ValueTask SendAsync<TSignal>(TSignal signal, CancellationToken cancellationToken = default) where TSignal : struct;
ValueTask<TResult> QueryAsync<TQuery, TResult>(TQuery query, CancellationToken cancellationToken = default) where TQuery : struct, IAsyncQuery<TResult>;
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
installed version. `UNITY` pins the editor wherever a script drives it in batchmode:
`compile.sh` always, and `run-tests.sh` when the `unity` CLI is absent (or `STRADA_UNITY_CLI=`
is set, which forces that path). With the CLI installed, `run-tests.sh` runs `unity test`,
which picks the editor from the host project's `ProjectVersion.txt` and ignores `UNITY`.
`STRADA_UNITY_VERSION` steers that file, so it chooses the editor on both paths. Export them
once:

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
