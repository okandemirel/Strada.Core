using System;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Jobs;
using Strada.Core.ECS.Query;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;

[assembly: Unity.Jobs.RegisterGenericJobType(typeof(ComponentJobParallel<Strada.ComparativeBench.Ecs.StradaMoveJob, Strada.ComparativeBench.Ecs.SPos, Strada.ComparativeBench.Ecs.SVel>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(ComponentJobParallelAligned<Strada.ComparativeBench.Ecs.StradaMoveJob, Strada.ComparativeBench.Ecs.SPos, Strada.ComparativeBench.Ecs.SVel>))]

namespace Strada.ComparativeBench.Ecs
{
    // Strada components
    public struct SPos : IComponent { public float X, Y, Z; }
    public struct SVel : IComponent { public float X, Y, Z; }
    public struct STag : IComponent { }   // zero-size tag

    // CompileSynchronously: the Editor otherwise compiles Burst in the background and runs
    // managed code until it is done, so early samples would not be Burst at all.
    [BurstCompile(CompileSynchronously = true)]
    public struct StradaMoveJob : IJobComponent<SPos, SVel>
    {
        public float Dt;
        public void Execute(int entity, ref SPos p, ref SVel v) { p.X += v.X * Dt; p.Y += v.Y * Dt; p.Z += v.Z * Dt; }
    }

    // Unity Entities components and systems
    public struct EPos : IComponentData { public float X, Y, Z; }
    public struct EVel : IComponentData { public float X, Y, Z; }
    public struct ETag : IComponentData { }   // zero-size tag

    public partial class EntitiesMainThreadMoveSystem : SystemBase
    {
        public float Dt = EcsConstants.Dt;
        protected override void OnUpdate()
        {
            float dt = Dt;
            foreach (var (p, v) in SystemAPI.Query<RefRW<EPos>, RefRO<EVel>>())
            {
                p.ValueRW.X += v.ValueRO.X * dt; p.ValueRW.Y += v.ValueRO.Y * dt; p.ValueRW.Z += v.ValueRO.Z * dt;
            }
        }
    }

    [BurstCompile(CompileSynchronously = true)]
    public partial struct EntitiesMoveJob : IJobEntity
    {
        public float Dt;
        void Execute(ref EPos p, in EVel v) { p.X += v.X * Dt; p.Y += v.Y * Dt; p.Z += v.Z * Dt; }
    }

    public partial class EntitiesParallelMoveSystem : SystemBase
    {
        public float Dt = EcsConstants.Dt;
        protected override void OnUpdate()
        {
            // Complete this job's own handle, as Strada completes its own; no world-wide barrier.
            Dependency = new EntitiesMoveJob { Dt = Dt }.ScheduleParallel(Dependency);
            Dependency.Complete();
        }
    }

    /// <summary>dt = 1 with integer velocities keeps every position exactly representable in float, so
    /// managed, Burst and Entities arithmetic all land on the same checksum.</summary>
    public static class EcsConstants { public const float Dt = 1f; }

    /// <summary>
    /// The full observable state of the move scenario: live entities, entities that hold BOTH
    /// components, and the sums of all three position axes and all three velocity axes. Every
    /// value is an integer held exactly in float, so the double sums are exact.
    /// </summary>
    public static class EcsState
    {
        public static long Of(long count, long both, double px, double py, double pz, double vx, double vy, double vz) =>
            CompBench.Mix(count, both, (long)px, (long)py, (long)pz, (long)vx, (long)vy, (long)vz);

        /// <summary>Expected state for <paramref name="n"/> entities created at (i, i, i) / (1, 2, 3) after <paramref name="frames"/> moves with dt = 1.</summary>
        public static long Expected(long n, long frames)
        {
            long baseSum = n * (n - 1) / 2;
            return Of(n, n, baseSum + n * frames * 1, baseSum + n * frames * 2, baseSum + n * frames * 3, n * 1, n * 2, n * 3);
        }
    }

    /// <summary>
    /// How a structural operation is driven. PerEntity: one entity per call on every ECS.
    /// Fastest: each ECS's fastest path (Unity Entities: its batch/query APIs; Strada: its batch
    /// APIs, by handle array or by component). The scenario label says which.
    /// </summary>
    public enum EcsPath { PerEntity, Fastest }

    public interface IEcsAdapter : IDisposable
    {
        string Name { get; }
        /// <summary>Creates <paramref name="count"/> entities with position (i, i, i) and velocity (1, 2, 3).</summary>
        void Create(int count, EcsPath path);
        void IterateMainThread(int frames);
        void IterateParallel(int frames);
        void AddTagAll(EcsPath path);
        void RemoveTagAll(EcsPath path);
        void DestroyAll(EcsPath path);
        /// <summary>Live entities that hold the tag, read from the ECS's own state.</summary>
        int TaggedCount();
        /// <summary>Every holder of the tag the ECS stores, live or not (Strada: the tag storage's member count; Unity: the tag query).</summary>
        int TagHolders();
        /// <summary>
        /// Destroys the entity in <paramref name="slot"/> (one of the per-entity setup's handles) and
        /// creates a replacement holding the same position and velocity, one entity at a time: the
        /// state the checksums read is unchanged, the position holders' membership is not.
        /// </summary>
        void ReplaceOne(int slot);
        /// <summary>Live entities that hold a position, read from the ECS's own state (Unity: the EPos query).</summary>
        int PositionCount();
        /// <summary>See <see cref="EcsState"/>; read from the ECS's own state.</summary>
        long State();
        /// <summary>Puts every position back to (i, i, i), so a run from here ends at a known checksum.</summary>
        void ResetPositions();
        /// <summary>Live entity count, world-wide, read from the ECS's own state (Unity: UniversalQuery minus the world's own baseline).</summary>
        int Count { get; }
    }

    public sealed class PlainArraysAdapter : IEcsAdapter
    {
        public string Name => "Plain arrays";
        private SPos[] _pos = Array.Empty<SPos>(); private SVel[] _vel = Array.Empty<SVel>(); private int[] _tag = Array.Empty<int>();
        public int Count => _pos.Length;
        public void Create(int count, EcsPath path)
        {
            _pos = new SPos[count]; _vel = new SVel[count]; _tag = new int[count];
            for (int i = 0; i < count; i++) { _pos[i] = new SPos { X = i, Y = i, Z = i }; _vel[i] = new SVel { X = 1, Y = 2, Z = 3 }; }
        }
        public void IterateMainThread(int frames)
        {
            for (int f = 0; f < frames; f++)
                for (int i = 0; i < _pos.Length; i++) { _pos[i].X += _vel[i].X * EcsConstants.Dt; _pos[i].Y += _vel[i].Y * EcsConstants.Dt; _pos[i].Z += _vel[i].Z * EcsConstants.Dt; }
        }
        public void IterateParallel(int frames) => IterateMainThread(frames);
        public void ResetPositions() { for (int i = 0; i < _pos.Length; i++) _pos[i] = new SPos { X = i, Y = i, Z = i }; }
        public void AddTagAll(EcsPath path) { for (int i = 0; i < _tag.Length; i++) _tag[i] = 1; }
        public void RemoveTagAll(EcsPath path) { for (int i = 0; i < _tag.Length; i++) _tag[i] = 0; }
        public int TaggedCount() { int n = 0; for (int i = 0; i < _tag.Length; i++) n += _tag[i]; return n; }
        public int TagHolders() => TaggedCount();
        public void ReplaceOne(int slot) { _pos[slot] = new SPos { X = slot, Y = slot, Z = slot }; _vel[slot] = new SVel { X = 1, Y = 2, Z = 3 }; _tag[slot] = 0; }
        public int PositionCount() => _pos.Length;
        public void DestroyAll(EcsPath path) { _pos = Array.Empty<SPos>(); _vel = Array.Empty<SVel>(); _tag = Array.Empty<int>(); }
        public long State()
        {
            double px = 0, py = 0, pz = 0, vx = 0, vy = 0, vz = 0;
            int both = Math.Min(_pos.Length, _vel.Length);
            for (int i = 0; i < both; i++) { px += _pos[i].X; py += _pos[i].Y; pz += _pos[i].Z; vx += _vel[i].X; vy += _vel[i].Y; vz += _vel[i].Z; }
            return EcsState.Of(_pos.Length, both, px, py, pz, vx, vy, vz);
        }
        public void Dispose() { }
    }

    public sealed class StradaEcsAdapter : IEcsAdapter
    {
        public string Name => "Strada ECS";
        private Strada.Core.ECS.Core.EntityManager _em = new Strada.Core.ECS.Core.EntityManager();
        // Handles live in a native array in both paths, so the fastest path hands it straight to
        // CreateEntities with no copy into a managed array.
        private NativeArray<Strada.Core.ECS.Entity> _entities;
        private int N => _entities.IsCreated ? _entities.Length : 0;
        public int Count => _em.EntityCount;
        // Fastest is Strada's batch API throughout, shaped like Unity's fastest path: create is
        // CreateEntities with one value array per component, generated inside the timed body
        // (Unity bulk-copies through its query); tag add/remove and destroy go by
        // component, as Unity's go by query (AddComponentToAllWith<SPos, STag> for Unity's
        // AddComponent<ETag>(posQuery), RemoveComponentFromAll<STag> for RemoveComponent<ETag>(tagQuery),
        // DestroyAllWith<SPos> for DestroyEntity(posQuery)). PerEntity stays one call per entity.
        public void Create(int count, EcsPath path)
        {
            _entities = new NativeArray<Strada.Core.ECS.Entity>(count, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            if (path == EcsPath.Fastest)
            {
                var pos = new NativeArray<SPos>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                var vel = new NativeArray<SVel>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                for (int i = 0; i < count; i++) { pos[i] = new SPos { X = i, Y = i, Z = i }; vel[i] = new SVel { X = 1, Y = 2, Z = 3 }; }
                _em.CreateEntities(_entities, pos, vel);
                pos.Dispose(); vel.Dispose();
                return;
            }
            for (int i = 0; i < count; i++)
            {
                var e = _em.CreateEntity();
                _em.AddComponent(e, new SPos { X = i, Y = i, Z = i });
                _em.AddComponent(e, new SVel { X = 1, Y = 2, Z = 3 });
                _entities[i] = e;
            }
        }
        public void IterateMainThread(int frames)
        {
            for (int f = 0; f < frames; f++)
                _em.ForEach<SPos, SVel>((int e, ref SPos p, ref SVel v) => { p.X += v.X * EcsConstants.Dt; p.Y += v.Y * EcsConstants.Dt; p.Z += v.Z * EcsConstants.Dt; });
        }
        public void IterateParallel(int frames)
        {
            var job = new StradaMoveJob { Dt = EcsConstants.Dt };
            for (int f = 0; f < frames; f++) _em.ScheduleParallel<StradaMoveJob, SPos, SVel>(job).Complete();
        }
        public void ResetPositions() { int n = N; for (int i = 0; i < n; i++) _em.SetComponent(_entities[i], new SPos { X = i, Y = i, Z = i }); }
        public void AddTagAll(EcsPath path)
        {
            if (path == EcsPath.Fastest) { _em.AddComponentToAllWith<SPos, STag>(); return; }
            int n = N; for (int i = 0; i < n; i++) _em.AddComponent<STag>(_entities[i]);
        }
        public void RemoveTagAll(EcsPath path)
        {
            if (path == EcsPath.Fastest) { _em.RemoveComponentFromAll<STag>(); return; }
            int n = N; for (int i = 0; i < n; i++) _em.RemoveComponent<STag>(_entities[i]);
        }
        public int TaggedCount() { int c = 0, n = N; for (int i = 0; i < n; i++) if (_em.HasComponent<STag>(_entities[i])) c++; return c; }
        public int TagHolders() => _em.Store.TryGetStorage<STag>()?.Count ?? 0;
        public void ReplaceOne(int slot)
        {
            _em.DestroyEntity(_entities[slot]);
            var e = _em.CreateEntity();
            _em.AddComponent(e, new SPos { X = slot, Y = slot, Z = slot });
            _em.AddComponent(e, new SVel { X = 1, Y = 2, Z = 3 });
            _entities[slot] = e;
        }
        public int PositionCount() { int c = 0, n = N; for (int i = 0; i < n; i++) if (_em.HasComponent<SPos>(_entities[i])) c++; return c; }
        public void DestroyAll(EcsPath path)
        {
            if (path == EcsPath.Fastest) _em.DestroyAllWith<SPos>();
            else { int n = N; for (int i = 0; i < n; i++) _em.DestroyEntity(_entities[i]); }
            if (_entities.IsCreated) _entities.Dispose();
        }
        public long State()
        {
            double px = 0, py = 0, pz = 0, vx = 0, vy = 0, vz = 0; long both = 0;
            _em.ForEach<SPos, SVel>((int e, ref SPos p, ref SVel v) => { both++; px += p.X; py += p.Y; pz += p.Z; vx += v.X; vy += v.Y; vz += v.Z; });
            return EcsState.Of(_em.EntityCount, both, px, py, pz, vx, vy, vz);
        }
        public void Dispose() { if (_entities.IsCreated) _entities.Dispose(); _em.Dispose(); }
    }

    public sealed class UnityEntitiesAdapter : IEcsAdapter
    {
        public string Name => "Unity Entities 1.3";
        private readonly World _world;
        private readonly Unity.Entities.EntityManager _em;
        private readonly EntitiesMainThreadMoveSystem _main;
        private readonly EntitiesParallelMoveSystem _parallel;
        private readonly EntityArchetype _archetype;
        private NativeArray<Unity.Entities.Entity> _entities;
        private EntityQuery _posQuery;
        private EntityQuery _tagQuery;
        private EntityQuery _bothQuery;
        private EntityQuery _universal;
        private int _baseline;
        // World-wide, so an entity left alive without EPos (e.g. a "destroy" that only removed
        // a component) still counts.
        public int Count => _universal.CalculateEntityCount() - _baseline;
        public UnityEntitiesAdapter()
        {
            _world = new World("Comparative");
            _em = _world.EntityManager;
            _main = _world.GetOrCreateSystemManaged<EntitiesMainThreadMoveSystem>();
            _parallel = _world.GetOrCreateSystemManaged<EntitiesParallelMoveSystem>();
            _archetype = _em.CreateArchetype(typeof(EPos), typeof(EVel));
            _posQuery = _em.CreateEntityQuery(typeof(EPos));
            _tagQuery = _em.CreateEntityQuery(typeof(ETag));
            _bothQuery = _em.CreateEntityQuery(typeof(EPos), typeof(EVel));
            _universal = _em.UniversalQuery;
            _baseline = _universal.CalculateEntityCount();   // whatever the world holds before the benchmark creates anything
        }
        public void Create(int count, EcsPath path)
        {
            if (path == EcsPath.Fastest)
            {
                // Count-only batch create (no entity-handle output), then bulk component
                // initialization through the query; generating the values is timed too. The row's
                // Reset destroyed every entity, so the query matches exactly these. Cleanup is
                // query-based too, so this path keeps no handles.
                _em.CreateEntity(_archetype, count);
                var pos = new NativeArray<EPos>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                var vel = new NativeArray<EVel>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                for (int i = 0; i < count; i++) { pos[i] = new EPos { X = i, Y = i, Z = i }; vel[i] = new EVel { X = 1, Y = 2, Z = 3 }; }
                _bothQuery.CopyFromComponentDataArray(pos);
                _bothQuery.CopyFromComponentDataArray(vel);
                pos.Dispose(); vel.Dispose();
                return;
            }
            _entities = new NativeArray<Unity.Entities.Entity>(count, Allocator.Persistent);
            for (int i = 0; i < count; i++) _entities[i] = _em.CreateEntity(_archetype);
            for (int i = 0; i < count; i++)
            {
                _em.SetComponentData(_entities[i], new EPos { X = i, Y = i, Z = i });
                _em.SetComponentData(_entities[i], new EVel { X = 1, Y = 2, Z = 3 });
            }
        }
        public void IterateMainThread(int frames) { for (int f = 0; f < frames; f++) _main.Update(); }
        public void IterateParallel(int frames)
        {
            for (int f = 0; f < frames; f++) _parallel.Update();   // the system completes its own job
        }
        public void ResetPositions() { if (!_entities.IsCreated) throw new InvalidOperationException("no handles: create with EcsPath.PerEntity in setup"); for (int i = 0; i < _entities.Length; i++) _em.SetComponentData(_entities[i], new EPos { X = i, Y = i, Z = i }); }
        public void AddTagAll(EcsPath path)
        {
            if (path == EcsPath.Fastest) _em.AddComponent<ETag>(_posQuery);
            else for (int i = 0; i < _entities.Length; i++) _em.AddComponent<ETag>(_entities[i]);
        }
        public void RemoveTagAll(EcsPath path)
        {
            if (path == EcsPath.Fastest) _em.RemoveComponent<ETag>(_tagQuery);
            else for (int i = 0; i < _entities.Length; i++) _em.RemoveComponent<ETag>(_entities[i]);
        }
        public int TaggedCount() => _tagQuery.CalculateEntityCount();
        public int TagHolders() => _tagQuery.CalculateEntityCount();
        public void ReplaceOne(int slot)
        {
            if (!_entities.IsCreated) throw new InvalidOperationException("no handles: create with EcsPath.PerEntity in setup");
            _em.DestroyEntity(_entities[slot]);
            var e = _em.CreateEntity(_archetype);
            _em.SetComponentData(e, new EPos { X = slot, Y = slot, Z = slot });
            _em.SetComponentData(e, new EVel { X = 1, Y = 2, Z = 3 });
            _entities[slot] = e;
        }
        public int PositionCount() => _posQuery.CalculateEntityCount();
        public void DestroyAll(EcsPath path)
        {
            if (path == EcsPath.Fastest) _em.DestroyEntity(_posQuery);
            else if (_entities.IsCreated) for (int i = 0; i < _entities.Length; i++) _em.DestroyEntity(_entities[i]);
            if (_entities.IsCreated) _entities.Dispose();
        }
        public long State()
        {
            var pos = _bothQuery.ToComponentDataArray<EPos>(Allocator.Temp);
            var vel = _bothQuery.ToComponentDataArray<EVel>(Allocator.Temp);
            double px = 0, py = 0, pz = 0, vx = 0, vy = 0, vz = 0;
            for (int i = 0; i < pos.Length; i++) { px += pos[i].X; py += pos[i].Y; pz += pos[i].Z; vx += vel[i].X; vy += vel[i].Y; vz += vel[i].Z; }
            long both = pos.Length;
            pos.Dispose(); vel.Dispose();
            return EcsState.Of(Count, both, px, py, pz, vx, vy, vz);
        }
        public void Dispose() { if (_entities.IsCreated) _entities.Dispose(); _world.Dispose(); }
    }
}
