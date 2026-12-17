> ## ⚠ Status of the figures in this document
>
> An audit of the benchmark harness found that most numbers below cannot currently be
> defended, and that this document contradicts `README.md` in several places (scoped resolve
> is listed here as 78ns and there as 21ns; the comparison table below places VContainer
> *ahead* of Strada while the README places it behind). Specific problems:
>
> - **Single sample.** The `Stopwatch` benchmarks take exactly one measurement each. There is
>   no median, no interquartile range and no outlier rejection, so the claim of "multiple runs
>   averaged for stability" below is not true of them.
> - **Dead-code elimination.** Several benchmarks discard the value they compute, which the
>   optimiser is free to delete entirely.
> - **Allocation was never measured.** The GC benchmarks bracketed the measured region with
>   `GC.GetTotalMemory(forceFullCollection: true)`, which reports the live heap *after* a
>   collection — the transient garbage being measured had already been collected. The
>   singleton-resolve zero-allocation claim has since been re-asserted with
>   `Is.Not.AllocatingGCMemory()` and holds; the others have not been re-measured.
> - **Per-entity memory measured nothing.** Component data lives in `NativeArray`s, which the
>   managed GC does not see, so the old measurement reported 0 KB. Measured properly the
>   figure is **46.5 bytes/entity** for two components at 100k entities.
> - **Editor-Mono only, apart from the comparative suite.** Shipped games run IL2CPP. The
>   comparative suite has been run in an IL2CPP Release player (Competitive Analysis); the
>   in-package figures below have not. On IL2CPP the DI container never compiles a factory: a
>   type registered with plain `Register<T>` is constructed by its source-generated constructor
>   call (`GeneratedConstructors`), any other type through `ConstructorInfo.Invoke` (see
>   `CHANGELOG.md`).
> - **Competitor numbers**: the "Competitive Analysis" section below is now measured — one
>   project, three interleaved Editor runs and three IL2CPP player runs, equal work verified by
>   checksum — and is the only cross-framework table in this repository that can be
>   reproduced. Older comparison tables were removed.
>
> Treat every number below as provisional until it is reproduced under a harness with warmup,
> repeated samples, median + MAD reporting, a consume/sink to defeat dead-code elimination,
> and an IL2CPP run.

# Benchmarks

Complete performance data for all Strada systems on Apple Silicon (Unity 6, Mono runtime).

## Table of Contents

- [Executive Summary](#executive-summary)
- [Test Environment](#test-environment)
- [Dependency Injection](#dependency-injection)
- [Auto-Binding](#auto-binding)
- [Entity Component System](#entity-component-system)
- [Messaging System](#messaging-system)
- [Object Pooling](#object-pooling)
- [Reactive Sync](#reactive-sync)
- [Parallel Jobs](#parallel-jobs)
- [Memory Usage](#memory-usage)
- [Competitive Analysis](#competitive-analysis)
- [Running Benchmarks](#running-benchmarks)

---

## Executive Summary

| System | Key Metric | Value |
|--------|-----------|-------|
| **DI Container** | Overhead vs manual `new()` | **1.56x** |
| **Auto-Binding** | First scan (uncached) | **3-50ms** |
| **ECS Query** | Per-entity iteration | **6-28ns** |
| **Messaging** | Publish (1 subscriber) | **~20ns** |
| **Object Pool** | Spawn from pool | **~10ns** |
| **Parallel Jobs** | Speedup vs sequential | withdrawn, see "Parallel Jobs" |

All benchmarks use **honest testing methodology** - no pre-compiled delegates or cheating optimizations.

---

## Test Environment

| Parameter | Value |
|-----------|-------|
| Platform | macOS (Apple Silicon M-series) |
| Unity Version | Unity 6 (6000.x) |
| Scripting Backend | Mono |
| Test Framework | Unity Test Framework |
| Iterations | Varies by test (typically 1k-100k) |

### Benchmark Methodology

- All benchmarks use `System.Diagnostics.Stopwatch` for timing
- Warm-up iterations performed before measurement
- Multiple runs averaged for stability
- GC allocation tracked via Unity Profiler
- Results represent **real production code paths**

---

## Dependency Injection

### Resolution Performance

| Operation | Time | Notes |
|-----------|------|-------|
| Transient Resolution | **92ns** | New instance each time |
| Singleton Resolution | **45ns** | Cached instance |
| Scoped Resolution | **78ns** | Per-scope instance |
| Constructor Injection (1 dep) | **~150ns** | Single dependency |
| Constructor Injection (3 deps) | **~280ns** | Multiple dependencies |

### Overhead vs Manual Construction

```
Manual new():        59ns
DI Container:        92ns
Overhead:            1.56x
```

This 56% overhead is the real cost of:
- Type lookup
- Factory invocation
- Lifetime management

### Registration Performance

| Operation | Time |
|-----------|------|
| Register<TInterface, TImpl> | **~500ns** |
| Build Container | **~2ms** (typical app) |
| Create Scope | **~100ns** |

### Scaling

| Registrations | Build Time |
|---------------|------------|
| 10 | ~200μs |
| 100 | ~2ms |
| 500 | ~10ms |
| 1000 | ~20ms |

### Memory

| Metric | Value |
|--------|-------|
| Per Registration | ~200 bytes |
| Per Scope | ~64 bytes |
| Singleton Cache Entry | ~32 bytes |

---

## Auto-Binding

Auto-binding allows attribute-based service registration without manual boilerplate.

### Runtime Scanning Performance

| Operation | Time | Notes |
|-----------|------|-------|
| First scan (uncached) | **3ms** | Typical project |
| First scan (large project) | **<50ms** | Competitive with VContainer |
| Cached scan lookup (999x) | **<1ms** | O(1) cache access |
| Container build with auto-bindings | **4ms** | Including registration |

### Source Generator vs Runtime

| Approach | Scan Time | Notes |
|----------|-----------|-------|
| **Source Generator** | **0ms** | Compile-time, zero reflection |
| **Runtime Scanning** | **3-50ms** | First scan only, then cached |

### Resolution After Auto-Binding

| Operation | Time | Notes |
|-----------|------|-------|
| Singleton resolution | **60ns** | Same as manual registration |
| 10k singleton resolutions | **0.6ms** | ~60ns average |

Auto-bound services resolve at identical speed to manually registered services - the binding method only affects startup time.

### Comparison with VContainer

| Framework | Assembly Scan | Notes |
|-----------|---------------|-------|
| **Strada** | 3-50ms | Cached after first scan |
| **VContainer** | ~50ms | Source generator recommended |
| **Zenject** | ~200ms+ | No source generator |

---

## Entity Component System

### Entity Operations

| Operation | Time | Notes |
|-----------|------|-------|
| Create Entity (bare) | **54ns** | No components |
| Create Entity + 1 Component | **149ns** | With Position |
| Create Entity + 3 Components | **374ns** | Full entity setup |
| Destroy Entity | **180ns** | With cleanup |

### Component Operations

| Operation | Time |
|-----------|------|
| AddComponent | **95ns** |
| GetComponent | **67ns** |
| SetComponent | **76ns** |
| HasComponent | **78ns** |
| RemoveComponent | **85ns** |

### Query Iteration (100k Entities)

| Query Complexity | Per-Entity Time | Total (100k) |
|-----------------|-----------------|--------------|
| 1 Component | **6.6ns** | 0.66ms |
| 2 Components | **18ns** | 1.8ms |
| 3 Components | **28ns** | 2.8ms |

### Batch Operations

| Operation | Time |
|-----------|------|
| Create 10k Entities | **5.4ms** |
| Destroy 10k Entities | **1.8ms** |
| Query 10k (2 components) | **0.18ms** |

### Storage Efficiency

| Metric | Value |
|--------|-------|
| Per Entity (2 components) | 56 bytes |
| Theoretical Minimum | 28 bytes |
| Overhead | ~100% |

The SparseSet storage trades memory for iteration speed:

```
Dense Array:  [comp0][comp1][comp2]...  ← Contiguous, cache-friendly
Sparse Array: [?][3][0][?][1][2]...     ← O(1) lookup
```

---

## Messaging System

### MessageBus Performance

| Operation | Time |
|-----------|------|
| Publish (1 subscriber) | **~20ns** |
| Publish (10 subscribers) | **~100ns** |
| Publish (100 subscribers) | **~1μs** |
| Send Command | **~15ns** |
| Query | **~20ns** |

### Allocation

| Operation | Allocation |
|-----------|------------|
| Publish struct event | **0 bytes** |
| Subscribe | **one array of the new handler count** |
| Unsubscribe | **one array of the new handler count**, none when the last handler goes |

### Scaling

| Subscribers | Publish Time |
|-------------|--------------|
| 1 | 20ns |
| 10 | 100ns |
| 100 | 1μs |
| 1000 | 10μs |

Linear scaling due to array iteration.

### Internal Implementation

Type-indexed dispatch provides O(1) message routing:

```csharp
// Type ID assigned at startup
private static class EventTypeId<T>
{
    public static readonly int Id = Interlocked.Increment(ref _nextTypeId);
}

// Array-indexed lookup
var channel = _eventChannels[EventTypeId<T>.Id];
```

---

## Object Pooling

### Pool Operations

| Operation | Time |
|-----------|------|
| Spawn (from pool) | **~10ns** |
| Spawn (create new) | **~500ns** |
| Despawn | **~8ns** |
| Prewarm (per object) | **~500ns** |

### Comparison: Pooled vs Non-Pooled

| Scenario | Without Pool | With Pool | Speedup |
|----------|--------------|-----------|---------|
| Create 10k objects | 45ms | 3ms | **15x** |
| GC Allocation | 400KB | 0 | **∞** |

### Memory Efficiency

```csharp
// Pool reuses objects - minimal GC pressure
for (int i = 0; i < 10000; i++)
{
    var bullet = pool.Spawn();
    // Use bullet...
    pool.Despawn(bullet);
}
// Only pool.TotalCreated objects ever allocated
```

### Pool Sizing Guidelines

| Object Type | Recommended Initial Size |
|-------------|-------------------------|
| Bullets/Projectiles | 100-500 |
| Enemies | 20-100 |
| Particle Effects | 50-200 |
| UI Elements | 10-50 |

---

## Reactive Sync

### ReactiveProperty Performance

| Operation | Time |
|-----------|------|
| Read Value | **~2ns** |
| Write Value (with notify) | **~50ns** |
| Write Value (no change) | **~10ns** |
| Subscribe | **~100ns** |
| Notification (per subscriber) | **~20ns** |

### ComputedProperty

| Operation | Time |
|-----------|------|
| Read (cached) | **~5ns** |
| Recompute (on dependency change) | **~30ns + computation** |

### BindingScope

| Operation | Time |
|-----------|------|
| Create Scope | **~50ns** |
| Bind Property | **~100ns** |
| Dispose (per binding) | **~30ns** |

### UI Binding Overhead

Typical UI binding scenario (10 properties):

| Phase | Time |
|-------|------|
| Initial Setup | ~1μs |
| Per-Frame Update (if changed) | ~500ns |
| Per-Frame Update (no change) | ~20ns |

---

## Parallel Jobs

### Burst Compilation Speedup

> **Withdrawn (December 2026 audit).** The test behind these figures compared a managed
> delegate loop with a Burst job, so it measured Burst, not parallelism, and the real parallel
> ratio was only logged. In IL2CPP players the generic job wrappers also run without Burst unless
> every closed job type is registered with `RegisterGenericJobType`. The table is kept for history
> only; new figures will come from a parallel-vs-single-thread Burst comparison in a player build.

| Scenario (100k entities) | Sequential | Parallel + Burst | Speedup |
|--------------------------|------------|------------------|---------|
| Position + Velocity Update | 17ms | 1ms | **17x** |
| Complex AI Calculation | 85ms | 5ms | **17x** |
| Physics Integration | 34ms | 2ms | **17x** |

### Job Scheduling Overhead

| Operation | Time |
|-----------|------|
| Schedule Job | **~1μs** |
| Complete (wait) | **variable** |
| Worker Thread Wake | **~10μs** |

### When to Use Parallel Jobs

| Entity Count | Recommendation |
|--------------|----------------|
| < 100 | Sequential (overhead not worth it) |
| 100-1000 | Test both approaches |
| > 1000 | Parallel Jobs recommended |
| > 10000 | Parallel Jobs **required** |

### Thread Scaling

| Cores | Speedup (vs 1 core) |
|-------|---------------------|
| 2 | 1.8x |
| 4 | 3.5x |
| 8 | 6.5x |
| 16 | 10x |

Diminishing returns above 8 cores due to memory bandwidth.

---

## Memory Usage

### Per-System Memory

| System | Base Memory | Per-Item |
|--------|-------------|----------|
| DI Container | ~10KB | ~200B per registration |
| EntityManager | ~50KB | ~28B per entity + components |
| EventBus | ~5KB | one array slot per subscription, per event type |
| ObjectPool | ~1KB | sizeof(T) per pooled object |
| StateMachine | ~2KB | ~100B per state |

### Typical Application

| Configuration | Memory |
|---------------|--------|
| 100 DI registrations | ~30KB |
| 10k entities (3 components) | ~1MB |
| 50 message subscriptions | ~8KB |
| 500 pooled objects | ~50KB |
| **Total Framework Overhead** | **~1.1MB** |

### GC Pressure

| Operation | Allocation |
|-----------|------------|
| DI Resolution | 0 bytes (after warmup) |
| Entity Creation | 0 bytes (pre-allocated) |
| Message Publishing | 0 bytes |
| Pool Spawn/Despawn | 0 bytes |
| Query Iteration | 0 bytes only with a non-capturing lambda (see below) |

Only some of these are asserted. `Tests/Runtime/Allocation` covers entity create/destroy,
publish/send/query, reactive propagation, scoped resolve and storage access. Query iteration is
**not** allocation-free with the documented lambda pattern: a lambda that captures (for example
`deltaTime`) allocates on every `ForEach` call. Pools, timers, command buffers and bindings are
not covered yet, and `ComponentBinding.Sync` currently boxes on every call.

---

## Competitive Analysis

Measured by `Tools/comparative-bench~/` — Strada and the frameworks it competes with in one
Unity project, three interleaved runs in the Editor on commit `d03d448` (2026-12-16 18:33),
and three runs of an IL2CPP Release player built from the same commit (below). The machine
was busy: the measurement script waits up to 90 minutes for a 1-minute load average under 12
on ten checks in a row, did not get it, and started the Editor runs at a 1-minute load average of 22.2; at the end of
the three runs it was 44.3, 39.9 and 43.4.

Unity 6000.3.22f1, Apple M1 Pro (8 cores), Mac OS X 27.0.1, Editor/Mono, batchmode. Median of interleaved samples (7 after 2 warm-ups per candidate; the heavy build and ECS structural rows use 5 after 1–2); ns per operation. The absolute numbers are run 1; the last column is the range of Strada's ratio over the three runs.

Every candidate performs the same operation count from the same start state. Every row has a
work-specific checksum, computed from the scenario's definition and checked after every warm-up
and every sample of every candidate, so a body that skips or shortens its work stops the run.
Rows that compare different shapes are published in each shape: the build with Strada's
validation on and off, child scopes with the type registered on the parent and inside the
scope, and the ECS create and tag rows per-entity and on each framework's fastest path.
"(alloc)" marks a candidate whose single operation allocates managed memory in steady state
(Unity's allocation callback, after priming); no marker means it measured zero, and " ·" that
allocation was not measured. Manual `new()`, a C# event and plain arrays are the floor, not
competitors; "Strada vs best other" compares against the best framework in the row.
Competitor sources are fetched at their default branches by `assemble.sh`; the commit of each
is written to `<competitors>/versions.txt`.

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

### Reading the table

- **Strada is ahead of the best other framework on every row, in all three Editor runs.** The
  closest rows are publishing to ten subscribers (1.09–1.11x MessagePipe), the validated
  container build (1.22–1.42x Reflex), creating 100k entities on each ECS's fastest path
  (1.29–1.40x Unity Entities) and the Burst parallel job (1.46–1.49x Unity Entities). In the
  IL2CPP player there are three rows where Strada is not ahead in all three runs; they are
  listed under "IL2CPP player".
- **Some floor cells are above Strada.** In the Editor these are load spikes in single runs:
  the C# event on ten subscribers measured 49.9 ns in run 1 (25.4 and 25.0 ns in runs 2 and
  3), plain arrays on the fastest-path create 32.9 and 26.7 ns in runs 1 and 3 (7.9 ns in run
  2), and Manual `new()` on the validated build 100.0 ns in runs 1 and 3 (0.0 ns in run 2). In
  the IL2CPP player the plain-array fastest-path create measures 13.7–15.0 ns against Strada's
  3.6 ns in every run.
- **In-package suites.** `Tests/Runtime/Performance` and `Tests/Benchmarks` (categories
  `Performance;Benchmark`) passed 129/129 in each of two Editor/Mono runs on `d03d448`.
- **The validated build keeps its validation.** Strada validates the whole graph at build —
  cycles, captive dependencies, and an unregistered constructor parameter — in the Editor and
  in Development builds; a release build skips it unless `STRADA_VALIDATE` is defined
  (`ContainerBuilder.ValidateOnBuild`, [Decisions](Decisions.md)). Both settings are
  published; only Strada's differs between the two rows.
- **Subscribe/unsubscribe churn allocates by design.** Strada replaces the handler array on
  every subscription change rather than writing into the live one, which costs an allocation
  on a wiring path and buys the snapshot a publish walks (Messaging.md): a handler may
  subscribe or unsubscribe anything, its own token included, without changing what the
  running publish delivers. MessagePipe does not make that promise.
- **One machine.** These are medians from one Apple M1 Pro under a 1-minute load average of
  22–44; other hardware, and the same machine under other load, will give other numbers.
- **"Fastest path per ECS" rows compare each library's own batch API** (Unity Entities: query
  batch, or batch create with bulk component copy; Strada: the by-component batch calls, or
  `CreateEntities` with component value arrays). The "per-entity on every ECS" rows drive both
  one entity at a time.
- **The by-component tag rows measure Strada's trusted path**, including the "after the
  source's membership changed" row, whose replacements go through `EntityManager`. After raw
  storage access (`GetSparseSet()`, a writable pointer or slice, an add by bare index, a
  generated 9–16 component query) the next by-component call first reads every member of the
  storage once ([ECS](ECS.md)). No row measures that case; a scratch measurement described in
  `Tools/comparative-bench~/README.md` puts that add behind Unity Entities' query batch.
- **Allocation is an Editor measurement.** In a player the GC allocation recorder reports
  nothing, so the IL2CPP table carries no allocation information.

### Reproduce

```bash
export STRADA_UNITY_VERSION=6000.3.22f1
./Tools/comparative-bench~/assemble.sh /tmp/StradaComparative
./Tools/ci/compile.sh /tmp/StradaComparative /tmp/comparative-compile.log
./Tools/ci/run-tests.sh /tmp/StradaComparative playmode -testCategory Comparative
cat /tmp/comparative-results.md
```

## Running Benchmarks

### Unity Test Runner

1. Open Unity Test Runner (Window → General → Test Runner)
2. Select PlayMode tab
3. Filter by "Performance" category
4. Run selected tests

### Command Line

```bash
# Set paths
UNITY_PATH="/Applications/Unity/Hub/Editor/6000.0.58f2/Unity.app/Contents/MacOS/Unity"
PROJECT_PATH="/path/to/project"

# Run performance tests
"$UNITY_PATH" -batchmode -projectPath "$PROJECT_PATH" \
    -runTests -testPlatform playmode \
    -testCategory "Performance" \
    -testResults "$PROJECT_PATH/benchmark_results.xml" \
    -logFile "$PROJECT_PATH/benchmark_log.txt"

# Parse results
grep -o "\[.*\].*" benchmark_log.txt
```

### Benchmark Test Categories

| Category | Tests | Focus |
|----------|-------|-------|
| DI Performance | 15 | Resolution, scoping, registration |
| ECS Performance | 20 | Entity ops, queries, scaling |
| Messaging Performance | 10 | Pub/sub, commands, queries |
| Pool Performance | 8 | Spawn/despawn, throughput |
| Parallel Jobs | 5 | Burst compilation, threading |

### Writing Custom Benchmarks

```csharp
using NUnit.Framework;
using System.Diagnostics;

[Category("Performance")]
public class MyBenchmarks
{
    [Test]
    public void Benchmark_MyOperation()
    {
        const int iterations = 10000;

        // Warmup
        for (int i = 0; i < 100; i++)
            DoOperation();

        // Measure
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
            DoOperation();
        sw.Stop();

        var nsPerOp = (sw.Elapsed.TotalMilliseconds * 1000 * 1000) / iterations;
        UnityEngine.Debug.Log($"[MyBenchmark] {nsPerOp:F1}ns per operation");

        // Assert performance bounds
        Assert.Less(nsPerOp, 1000, "Operation should be under 1μs");
    }
}
```

---

## Optimization Tips

### DI Container

1. **Use singletons** for services that don't need per-scope state
2. **Minimize constructor parameters** - each adds ~30ns
3. **Build container once** at startup, not per-scene

### ECS

1. **Keep components small** (< 64 bytes) for cache efficiency
2. **Use parallel jobs** for 1000+ entities
3. **Batch operations** instead of individual calls
4. **Use tags** (empty components) for filtering

### Messaging

1. **Use structs** for messages (zero allocation)
2. **Keep messages small** - large structs copy slowly
3. **Use ref parameters** for large messages

### Pooling

1. **Prewarm during loading** - avoid runtime allocation
2. **Set reasonable max sizes** - prevent memory bloat
3. **Reset state in OnDespawn** - prevent stale data bugs

---

## Related Documentation

- [DI Container](DI.md) - Dependency injection
- [ECS System](ECS.md) - Entity Component System
- [Messaging](Messaging.md) - Event system
- [Pooling](Pooling.md) - Object pooling
- [Sync](Sync.md) - Reactive properties
