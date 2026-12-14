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
> - **Editor-Mono only.** Shipped games run IL2CPP. No IL2CPP measurement exists yet, and the
>   DI container's `Expression.Compile()` path in particular behaves differently there.
> - **Competitor numbers**: the "Competitive Analysis" section below is now measured — one
>   project, one editor, one interleaved run, equal work verified by checksum — and is the
>   only cross-framework table in this repository that can be reproduced. Older comparison
>   tables were removed.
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
Unity project, one editor, one interleaved run (2026-09-17 20:30).

Unity 6000.3.22f1, Apple M1 Pro (8 cores), Mac OS X 26.6.2, Editor/Mono, batchmode. Median of 7 interleaved samples after 2 warm-ups per candidate; ns per operation; "alloc" = one operation allocates managed memory in steady state.

Every candidate performs the same operation count from the same start state. Where a row has a
checksum, it must agree across candidates after every sample; the build, scope and churn rows have
none yet.

> **Three rows withdrawn pending re-measurement (December 2026 audit)**, marked ¹ below. In
> *child scope* the competitors registered a type and built a child container inside the timed
> body while Strada did not. In *tag add/remove* Unity Entities was driven one entity at a time
> although the suite uses its batch API to create. In *create 100k* the timed body also destroyed
> every entity. The corrected suite will publish each of these in two forms: per-entity and
> each framework's fastest path.
"alloc" marks a candidate whose single operation allocates managed memory in steady state
(Unity's allocation callback, after priming). Manual `new()`, a C# event and plain arrays
are the floor, not competitors; "Strada vs best other" compares against the best framework in
the row. Competitor sources are fetched at their default branches by `assemble.sh`; the
commit of each is written to `<competitors>/versions.txt`.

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

### Reading the table

The suite was run three times back to back. Absolute numbers move with machine load, so one
run is published — the one that was the median on the most rows. The direction of every row
below held in all three.

- **Where Strada leads on rows measured fairly (8 of 13)**: publishing a struct event to one
  subscriber (1.39x MessagePipe) and to ten (1.07x, and faster there than a bare C# multicast
  event), subscribe/unsubscribe churn (parity, below), singleton resolve (1.4x), the transient
  4-level chain (4.9x), create + destroy one by one (2.0x), main-thread iteration (2.8x; neither
  side uses Burst there) and the Burst parallel job (1.5x, Editor only). The three rows marked ¹
  are withdrawn until re-measured.
- **Level on subscribe/unsubscribe churn.** The three runs put it at 0.83x, 1.02x and 1.18x,
  so treat it as parity. Strada replaces the handler array on every subscription change
  rather than writing into the live one, which costs an allocation on a wiring path and buys
  the snapshot a publish walks (Messaging.md): a handler may subscribe or unsubscribe
  anything, its own token included, without changing what the running publish delivers.
  MessagePipe does not make that promise.
- **Behind on two rows, both at build time.** Building a 100-registration container costs
  124 µs against Reflex's 79 µs, and building plus resolving each type once costs 2.7 µs
  per type against 1.8 µs. Strada validates the whole graph at build — cycles, captive
  dependencies, and an unregistered constructor parameter — in the Editor and in Development
  builds; a release build skips it unless `STRADA_VALIDATE` is defined
  (`ContainerBuilder.ValidateOnBuild`, [Decisions](Decisions.md)). It prepares a factory per
  registration; Reflex defers more of that to the first resolve. The difference is about
  45 µs, once, per container. The in-package build benchmark fell from 6.40 ms to 0.22 ms over this work
  (tiered factory compilation, one constructor plan shared by all three build passes,
  parameters resolved through the integer type-id map, reflection-free type ids); what
  remains is the validation Strada chooses to keep.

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
