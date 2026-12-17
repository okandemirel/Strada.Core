# Entity Component System

Strada's ECS provides high-performance entity management with SparseSet storage and cache-friendly iteration.

## Table of Contents

- [Quick Start](#quick-start)
- [Components](#components)
- [Entities](#entities)
- [Queries](#queries)
- [Systems](#systems)
- [Parallel Jobs](#parallel-jobs)
- [Performance](#performance)
- [Best Practices](#best-practices)

---

## Quick Start

```csharp
// doc-sample: compiles
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Query;

// 1. Create EntityManager
var entityManager = new EntityManager();

// 2. Define components (must be unmanaged structs)
public struct Position : IComponent { public float X, Y, Z; }
public struct Velocity : IComponent { public float X, Y, Z; }
public struct Step { public float DeltaTime; }

// 3. Create entities with components
var entity = entityManager.CreateEntity();
entityManager.AddComponent(entity, new Position { X = 0, Y = 0, Z = 0 });
entityManager.AddComponent(entity, new Velocity { X = 1, Y = 0, Z = 0 });

// 4. Query and update. deltaTime travels in a state struct passed by ref, so the
//    lambda captures nothing and the call allocates nothing (see "Passing state").
var step = new Step { DeltaTime = 0.016f };
entityManager.ForEach(ref step, static (ref Step s, int idx, ref Position pos, ref Velocity vel) =>
{
    pos.X += vel.X * s.DeltaTime;
    pos.Y += vel.Y * s.DeltaTime;
    pos.Z += vel.Z * s.DeltaTime;
});
```

---

## Components

Components are data containers. They must be unmanaged structs implementing `IComponent`.

### Defining Components

```csharp
// Simple data component
public struct Position : IComponent
{
    public float X, Y, Z;
}

// Component with multiple fields
public struct Health : IComponent
{
    public int Current;
    public int Max;
    public float RegenRate;
}

// Tag component (no data, just marks entities)
public struct PlayerTag : IComponent { }

// Component with fixed arrays (must use unsafe)
public unsafe struct Inventory : IComponent
{
    public fixed int Items[10];
    public int Count;
}
```

### Component Constraints

- Must be `unmanaged` (no references, no managed types)
- Must implement `IComponent`
- Keep small for cache efficiency (< 64 bytes ideal)

```csharp
// INVALID - contains reference type
public struct Invalid : IComponent
{
    public string Name; // Error: string is managed
}

// VALID - use fixed char array instead
public unsafe struct Valid : IComponent
{
    public fixed char Name[32];
}
```

---

## Entities

Entities are lightweight identifiers with version tracking for safe references.

### Creating Entities

```csharp
// Create bare entity
Entity entity = entityManager.CreateEntity();

// Entity properties
int index = entity.Index;     // Unique index
int version = entity.Version; // Version for validity checking
```

### Entity Lifecycle

```csharp
// Create
var entity = entityManager.CreateEntity();

// Check existence
bool exists = entityManager.Exists(entity);

// Destroy
entityManager.DestroyEntity(entity);

// After destruction, Exists returns false
Assert.IsFalse(entityManager.Exists(entity));
```

### Entity Recycling

Destroyed entity indices are recycled with incremented versions:

```csharp
var entity1 = entityManager.CreateEntity(); // Index=1, Version=1
entityManager.DestroyEntity(entity1);

var entity2 = entityManager.CreateEntity(); // Index=1, Version=2

// Old reference is invalid
Assert.IsFalse(entityManager.Exists(entity1)); // Version mismatch
Assert.IsTrue(entityManager.Exists(entity2));
```

### Batch Changes

Adding, removing and destroying in bulk has batch forms: by an array of handles, or by
component (every entity that holds one). A batch leaves the world exactly as the
per-entity loop would: dead handles and repeats are skipped, the dense order is the same,
destroyed indices are recycled in the same order. Each storage waits for its jobs once (only
if the batch changes it), grows at most once and changes structurally once, and nothing is
allocated once the manager's batch buffer has reached the batch size. With a
`ReactiveEntityManager` attached, a batch destroy goes entity by entity so every `OnRemove`
callback still runs.

Creating entities together with their first components has its own form,
`CreateEntities(entities, components1[, components2])`: the same world as `CreateEntities`
followed by one `AddComponents` per value array, without the per-entity liveness checks the
general batch add makes, because the entities were just created.

The by-component forms rely on every member of a storage being a live entity, which holds by
construction while the members change only through `EntityManager` (its adds check or create
the entity; a destroy removes the entity from every storage; `Clear` and `RestoreState` empty
them). With that known, adding a component to an empty storage for every holder of another
copies the holder's membership in blocks, and removing a component from every holder resets
the storage without visiting each member, however much the membership changed in between.
Anything that can put a member in without that check marks the storage, and the next batch over
it reads the members once (then trusts them again): `ComponentStorage<T>.Add` by bare index
(which `ComponentStore.RestoreComponentBoxed`, the inspector and `ReactiveComponentStorage` go
through), and every writable route to the sparse set: `GetSparseSet()`, the set's own `Add` and
`AddRange`, `GetDenseEntityPtr`, `GetSparsePtr` and `GetEntitySlice`. Strada's own queries and jobs
read through internal accessors and the read-only pointers (`GetDenseEntityReadOnlyPtr`,
`GetSparseReadOnlyPtr`), so they mark nothing; code that only reads should use those too. The
generated 9–16 component queries go through `GetSparseSet()`, so a batch after one of them pays
the one read. Two things are not seen: a writable pointer or slice kept past a batch call and
written afterwards, and a copy of the `SparseSet` struct taken before a batch call and written
through afterwards (its pointers, or its own `Add`, which marks only the copy). Do not write
through a pointer, slice or set copy obtained before the last structural change or batch call.

The per-entity work of the batches runs in Burst-compiled kernels called on the main thread.
In the Editor they compile synchronously, so the first batch call of a session can pause while
Burst compiles them (seconds; longer on a busy machine), and later calls run at full speed.
Players are compiled ahead of time and do not pause.

```csharp
// doc-sample: compiles
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Unity.Collections;

public struct Position : IComponent { public float X, Y, Z; }
public struct Velocity : IComponent { public float X, Y, Z; }
public struct Frozen : IComponent { }

var entityManager = new EntityManager();
var entities = new NativeArray<Entity>(1000, Allocator.Temp);
var positions = new NativeArray<Position>(1000, Allocator.Temp);

entityManager.CreateEntities(entities);
entityManager.AddComponents(entities, positions);          // one value per entity
entityManager.AddComponents<Frozen>(entities);             // a zero-size tag: the same value for all
entityManager.RemoveComponents<Frozen>(entities);

entityManager.AddComponentToAllWith<Position, Frozen>();   // every entity holding Position
entityManager.RemoveComponentFromAll<Frozen>();
entityManager.DestroyAllWith<Position>();                  // or DestroyEntities(entities)

var velocities = new NativeArray<Velocity>(1000, Allocator.Temp);
entityManager.CreateEntities(entities, positions, velocities);   // create and add both, in one batch
velocities.Dispose();

entities.Dispose();
positions.Dispose();
entityManager.Dispose();
```

---

## Queries

Queries iterate over entities matching component requirements.

### ForEach (Extension Method)

```csharp
using Strada.Core.ECS.Query;

// Single component. deltaTime goes in as state, so the lambda captures nothing and the
// call allocates nothing (see "Passing state without allocating" below).
var step = new Step { DeltaTime = deltaTime };
entityManager.ForEach(ref step, static (ref Step s, int entity, ref Position pos) =>
{
    pos.Y -= 9.8f * s.DeltaTime; // Gravity
});

// Two components
entityManager.ForEach(ref step, static (ref Step s, int entity, ref Position pos, ref Velocity vel) =>
{
    pos.X += vel.X * s.DeltaTime;
    pos.Y += vel.Y * s.DeltaTime;
    pos.Z += vel.Z * s.DeltaTime;
});

// Three components
entityManager.ForEach<Position, Velocity, Health>((int e, ref Position p, ref Velocity v, ref Health h) =>
{
    // Only entities with ALL three components
    p.X += v.X;
    h.Current -= 1;
});
```

### Passing state without allocating

A lambda that uses a local, a parameter (such as `deltaTime`) or a member of `this` is a
closure: every call allocates a closure object and a delegate. Run each frame, by every
system, that is steady garbage. Every `ForEach` (1 to 8 components, on `EntityManager`,
`SystemBase` and `EntityQuery`) has a state-carrying overload instead: pass the data the
callback needs as `ref` state, and the lambda captures nothing. Mark it `static` and the
compiler rejects an accidental capture.

```csharp
// doc-sample: compiles
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Query;

public struct Position : IComponent { public float X, Y, Z; }
public struct Velocity : IComponent { public float X, Y, Z; }
public struct Gravity { public float DeltaTime; public float Strength; public int Moved; }

var entityManager = new EntityManager();

var gravity = new Gravity { DeltaTime = 0.016f, Strength = 9.8f };
entityManager.ForEach(ref gravity, static (ref Gravity g, int entity, ref Position pos, ref Velocity vel) =>
{
    vel.Y -= g.Strength * g.DeltaTime;
    pos.Y += vel.Y * g.DeltaTime;
    g.Moved++;                    // writes to the state are visible to the caller
});
UnityEngine.Debug.Log($"moved {gravity.Moved} entities");
```

The state is any type; a struct keeps it on the stack. The delegate-only overloads remain,
and a lambda that captures nothing costs nothing with them either.

### QueryBuilder

For advanced queries with filtering:

```csharp
// Build query
var query = entityManager.Query()
    .Select<Position, Velocity>();

// Execute
query.ForEach((int entity, ref Position pos, ref Velocity vel) =>
{
    pos.X += vel.X;
});
```

### Filtered Queries

`Query().Filter<...>()` (1 to 3 components) returns a builder that narrows the match with
`Also<T>()` (the entity must also have `T`) and `None<T>()` (it must not have `T`):

```csharp
// doc-sample: compiles
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Query;

public struct Position : IComponent { public float X, Y, Z; }
public struct Dead : IComponent { }

var entityManager = new EntityManager();

// Filter by component presence
var query = entityManager.Query()
    .Filter<Position>()
    .None<Dead>(); // Exclude entities with Dead component

query.ForEach((int e, ref Position p) =>
{
    // Only alive entities
});
```

---

## Systems

Systems encapsulate update logic with automatic query iteration.

### Basic System

```csharp
// doc-sample: compiles
using Strada.Core.ECS;
using Strada.Core.ECS.Systems;

public struct Position : IComponent { public float X, Y, Z; }
public struct Velocity : IComponent { public float X, Y, Z; }

public class MovementSystem : SystemBase
{
    private struct Step { public float Dt; }

    protected override void OnUpdate(float deltaTime)
    {
        // deltaTime goes in through the state: a lambda that captured it would allocate a
        // closure and a delegate on every update.
        var step = new Step { Dt = deltaTime };
        ForEach(ref step, static (ref Step s, int e, ref Position p, ref Velocity v) =>
        {
            p.X += v.X * s.Dt;
            p.Y += v.Y * s.Dt;
            p.Z += v.Z * s.Dt;
        });
    }
}
```

### System Safety

`SystemBase.OnUpdate` is wrapped in exception isolation — if an update throws, the error is logged but does not crash other systems. Entity validation (`Exists()` checks) and overflow guards are built into `EntityManager` operations.

### Generic System (Auto-Query)

```csharp
// Automatically iterates entities with Position and Velocity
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

### System Lifecycle

```csharp
public class GameSystem : SystemBase
{
    protected override void OnInitialize()
    {
        // Called once when system starts
        Debug.Log("System initialized");
    }

    protected override void OnUpdate(float deltaTime)
    {
        // Called every frame
    }

    protected override void OnDispose()
    {
        // Called when system is destroyed
        Debug.Log("System disposed");
    }
}
```

### System with Built-in Dependencies

SystemBase provides core dependencies automatically:

```csharp
public class DamageSystem : SystemBase
{
    protected override void OnUpdate(float deltaTime)
    {
        // EntityManager, EventBus, and HandleRegistry are available. Using them from the
        // lambda captures `this`, which allocates a delegate per call; pass `this` (or what
        // it needs) as the state of ForEach(ref state, ...) when that matters.
        ForEach<Health, Damage>((int e, ref Health h, ref Damage d) =>
        {
            h.Current -= d.Amount;
            if (h.Current <= 0)
            {
                var entity = EntityManager.GetEntity(e);
                var handle = HandleRegistry.Register(entity);
                Publish(new EntityDied { Handle = handle });
            }
        });
    }
}
```

### Accessing Additional Services

For additional dependencies, use `GameBootstrapper.Services`:

```csharp
public class SpawnSystem : SystemBase
{
    private GameConfigData _config;
    private float _cellSize;

    protected override void OnInitialize()
    {
        // Access services from the global service locator
        _config = GameBootstrapper.Services.Get<GameConfigData>();

        // Or query config from ECS component
        ForEach<BoardConfigComponent>((int idx, ref BoardConfigComponent config) =>
        {
            _cellSize = config.CellSize;
        });

        // Register signal handlers
        RegisterSignalHandler<SpawnEnemySignal>(OnSpawnEnemy);
    }

    protected override void OnUpdate(float deltaTime) { }

    private void OnSpawnEnemy(SpawnEnemySignal signal)
    {
        var entity = CreateEntity();
        // Use _config and _cellSize...
    }
}
```

### System Registration

**Recommended: Inspector Configuration with [StradaSystem]**

Mark systems for automatic discovery:

```csharp
using Strada.Core.ECS.Systems;
using Strada.Core.ECS.World; // UpdatePhase
using Strada.Core.Modules;

[StradaSystem(
    Module = "Combat",
    Category = "Damage",
    Description = "Applies damage to entities",
    Phase = UpdatePhase.Update,
    Order = 100
)]
public class DamageSystem : SystemBase
{
    protected override void OnUpdate(float deltaTime) { ... }
}
```

Then configure in `ModuleConfig` Inspector:
1. Open your ModuleConfig asset
2. Click **Discover** in the Systems section
3. Select systems to add
4. Adjust Phase and Order as needed

See [Modules documentation](Modules.md) for full details.

---

## Parallel Jobs

For maximum performance, use Burst-compiled parallel jobs.

### Defining a Job

```csharp
using Unity.Burst;
using Strada.Core.ECS.Jobs;

[BurstCompile]
public struct MoveJob : IJobComponent<Position, Velocity>
{
    public float DeltaTime;

    [BurstCompile]
    public void Execute(int entity, ref Position pos, ref Velocity vel)
    {
        pos.X += vel.X * DeltaTime;
        pos.Y += vel.Y * DeltaTime;
        pos.Z += vel.Z * DeltaTime;
    }
}
```

Burst compiles the job wrappers ahead of time in a player only when each closed wrapper
type is registered with `[assembly: RegisterGenericJobType(...)]`. Strada's source
generator emits those registrations for every non-generic `IJobComponent` struct that
carries its own `[BurstCompile]` and that assembly-level code can name (not a `private`
nested one); a wrapper you registered by hand is not registered twice. A job without
`[BurstCompile]` is left alone, so it cannot fail a player build. That the generated
attributes are present is tested; an IL2CPP player build with them has not yet been
verified, so keep hand-written registrations where a player build depends on them.

### Scheduling Jobs

```csharp
// Schedule parallel job
var job = new MoveJob { DeltaTime = Time.deltaTime };
var handle = entityManager.ScheduleParallel<MoveJob, Position, Velocity>(job);
handle.Complete();

// Or run immediately (blocking)
entityManager.RunParallel<MoveJob, Position, Velocity>(job);
```

### Performance Comparison

| Method | 100k Entities | Speedup |
|--------|--------------|---------|
| ForEach (sequential) | 17ms | 1x |
| Parallel Job (Burst) | 1ms | **17x** |

---

## Performance

### Benchmarks (Apple Silicon, Unity 6, Mono)

| Operation | Time | Notes |
|-----------|------|-------|
| Entity Creation | **54ns** | Bare entity |
| Entity + 1 Component | **149ns** | With Position |
| Entity + 3 Components | **374ns** | Full entity |
| Entity Destruction | **180ns** | With cleanup |
| Single Component Query | **6.6ns/entity** | 100k entities |
| Two Component Query | **18ns/entity** | 100k entities |
| Three Component Query | **28ns/entity** | 100k entities |
| GetComponent | **67ns** | Random access |
| SetComponent | **76ns** | Update value |
| HasComponent | **78ns** | Check existence |

### Memory Usage

| Metric | Value |
|--------|-------|
| Per Entity (2 components) | 56 bytes |
| Theoretical Minimum | 28 bytes |
| Overhead | ~100% |

### SparseSet Storage

Components are stored in SparseSet data structures for cache-friendly iteration:

```
Dense Array:  [comp0][comp1][comp2][comp3]...  <- Contiguous memory
Sparse Array: [?][3][0][?][1][2][?]...         <- Index mapping
```

Benefits:
- O(1) add/remove/has operations
- Cache-friendly iteration (dense array)
- No entity fragmentation
- Bounds checking enabled with `ENABLE_UNITY_COLLECTIONS_CHECKS`

---

## Best Practices

### 1. Keep Components Small

```csharp
// Good - minimal data
public struct Position : IComponent { public float X, Y, Z; } // 12 bytes

// Avoid - too much data
public struct BadComponent : IComponent
{
    public float X, Y, Z;
    public float VelX, VelY, VelZ;
    public int Health, MaxHealth;
    public int Damage;
    // Split into multiple components instead
}
```

### 2. Use Tags for Filtering

```csharp
// Tag component - zero size
public struct Enemy : IComponent { }
public struct Player : IComponent { }

// Query only enemies
entityManager.ForEach<Position, Enemy>((int e, ref Position p, ref Enemy _) =>
{
    // Only enemy positions
});
```

### 3. Prefer Queries Over Direct Access

```csharp
// Good - batch processing (deltaTime as state: no closure, no allocation)
var regen = new Step { DeltaTime = deltaTime };
entityManager.ForEach(ref regen, static (ref Step s, int e, ref Health h) =>
{
    h.Current += h.RegenRate * s.DeltaTime;
});

// Avoid - individual access in loops
foreach (var entity in entities)
{
    var health = entityManager.GetComponent<Health>(entity);
    // Less efficient
}
```

### 4. Use Parallel Jobs for Heavy Work

```csharp
// For 1000+ entities with compute-heavy work
[BurstCompile]
public struct AIJob : IJobComponent<AIState, Position>
{
    [BurstCompile]
    public void Execute(int e, ref AIState ai, ref Position pos)
    {
        // Complex pathfinding calculations
        // Burst-compiled for maximum speed
    }
}
```

### 5. Dispose EntityManager

```csharp
void OnDestroy()
{
    entityManager?.Dispose();
}
```

---

## API Reference

### EntityManager

```csharp
// Entity operations
Entity CreateEntity()
void CreateEntities(NativeArray<Entity> entities)
void CreateEntities<T1>(NativeArray<Entity> entities, NativeArray<T1> components1)
void CreateEntities<T1, T2>(NativeArray<Entity> entities, NativeArray<T1> components1, NativeArray<T2> components2)
void DestroyEntity(Entity entity)
void DestroyEntities(NativeArray<Entity> entities)
void DestroyAllWith<T>() where T : unmanaged, IComponent
bool Exists(Entity entity)
int EntityCount { get; }

// Batch component operations
void AddComponents<T>(NativeArray<Entity> entities)
void AddComponents<T>(NativeArray<Entity> entities, T component)
void AddComponents<T>(NativeArray<Entity> entities, NativeArray<T> components)
void RemoveComponents<T>(NativeArray<Entity> entities)
void AddComponentToAllWith<TWith, T>()
void AddComponentToAllWith<TWith, T>(T component)
void RemoveComponentFromAll<T>()

// Component operations
void AddComponent<T>(Entity entity, T component) where T : unmanaged, IComponent
void AddComponent<T>(Entity entity) where T : unmanaged, IComponent
void RemoveComponent<T>(Entity entity) where T : unmanaged, IComponent
bool HasComponent<T>(Entity entity) where T : unmanaged, IComponent
T GetComponent<T>(Entity entity) where T : unmanaged, IComponent
void SetComponent<T>(Entity entity, T component) where T : unmanaged, IComponent

void Clear()
void Dispose()

// Queries: extension methods in Strada.Core.ECS.Query (EntityManagerQueryExtensions)
QueryBuilder Query()
void ForEach<T1, ...>(QueryDelegate<T1, ...> action)                                // 1 to 8 components
void ForEach<TState, T1, ...>(ref TState state, QueryDelegateWithState<TState, T1, ...> action)
```

### Entity

```csharp
public readonly struct Entity : IEquatable<Entity>
{
    public readonly int Index;
    public readonly int Version;
    public static readonly Entity Null;
    public bool IsNull { get; }
}
```

### SystemBase

```csharp
// Core dependencies (automatically injected)
protected EntityManager EntityManager { get; }
protected EventBus EventBus { get; }
protected EntityHandleRegistry HandleRegistry { get; }

// Lifecycle
protected virtual void OnInitialize() { }
protected abstract void OnUpdate(float deltaTime);
protected virtual void OnDispose() { }

// Query helpers (1 to 8 components)
protected void ForEach<T1>(QueryDelegate<T1> action);
protected void ForEach<T1, T2>(QueryDelegate<T1, T2> action);
protected void ForEach<T1, T2, T3>(QueryDelegate<T1, T2, T3> action);
// State-carrying: no closure, no allocation
protected void ForEach<TState, T1>(ref TState state, QueryDelegateWithState<TState, T1> action);
protected void ForEach<TState, T1, T2>(ref TState state, QueryDelegateWithState<TState, T1, T2> action);
protected void ForEach<TState, T1, T2, T3>(ref TState state, QueryDelegateWithState<TState, T1, T2, T3> action);

// Entity operations
protected Entity CreateEntity();
protected void DestroyEntity(Entity entity);

// Messaging
protected void Publish<T>(T evt) where T : struct;
protected void Send<T>(T signal) where T : struct;
protected void RegisterSignalHandler<T>(Action<T> handler) where T : struct;
```

---

## Related Documentation

- [Modules](Modules.md) - ModuleConfig, system registration, Inspector configuration
- [Sync](Sync.md) - EntityHandleRegistry, entity-view synchronization
- [Messaging](Messaging.md) - EventBus communication
- [DI Container](DI.md) - Dependency injection for controllers and services
- [Benchmarks](Benchmarks.md) - Full performance data
