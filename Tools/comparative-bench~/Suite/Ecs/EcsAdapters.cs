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
    public struct STag : IComponent { public int V; }

    [BurstCompile]
    public struct StradaMoveJob : IJobComponent<SPos, SVel>
    {
        public float Dt;
        public void Execute(int entity, ref SPos p, ref SVel v) { p.X += v.X * Dt; p.Y += v.Y * Dt; p.Z += v.Z * Dt; }
    }

    // Unity Entities components and systems
    public struct EPos : IComponentData { public float X, Y, Z; }
    public struct EVel : IComponentData { public float X, Y, Z; }
    public struct ETag : IComponentData { public int V; }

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

    [BurstCompile]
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
            Dependency = new EntitiesMoveJob { Dt = Dt }.ScheduleParallel(Dependency);
        }
    }

    /// <summary>The same five operations for every ECS, each done the idiomatic fast way for that ECS.</summary>
    /// <summary>dt = 1 with integer velocities keeps every position exactly representable in float, so
    /// managed, Burst and Entities arithmetic all land on the same checksum.</summary>
    public static class EcsConstants { public const float Dt = 1f; }

    public interface IEcsAdapter : IDisposable
    {
        string Name { get; }
        void Create(int count);
        void IterateMainThread(int frames);
        void IterateParallel(int frames);
        void AddRemoveTag();
        void DestroyAll();
        long Checksum();
        /// <summary>Puts every position back to (i, i, i), so a run from here ends at a known checksum.</summary>
        void ResetPositions();
        int Count { get; }
    }

    public sealed class PlainArraysAdapter : IEcsAdapter
    {
        public string Name => "Plain arrays";
        private SPos[] _pos = Array.Empty<SPos>(); private SVel[] _vel = Array.Empty<SVel>(); private int[] _tag;
        public int Count => _pos.Length;
        public void Create(int count)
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
        public void AddRemoveTag() { for (int i = 0; i < _tag.Length; i++) _tag[i] = 1; for (int i = 0; i < _tag.Length; i++) _tag[i] = 0; }
        public void DestroyAll() { _pos = Array.Empty<SPos>(); _vel = Array.Empty<SVel>(); _tag = Array.Empty<int>(); }
        public long Checksum() { double s = 0; for (int i = 0; i < _pos.Length; i++) s += _pos[i].X; return (long)s; }
        public void Dispose() { }
    }

    public sealed class StradaEcsAdapter : IEcsAdapter
    {
        public string Name => "Strada ECS";
        private Strada.Core.ECS.Core.EntityManager _em = new Strada.Core.ECS.Core.EntityManager();
        private Strada.Core.ECS.Entity[] _entities = Array.Empty<Strada.Core.ECS.Entity>();
        public int Count => _em.EntityCount;
        public void Create(int count)
        {
            _entities = new Strada.Core.ECS.Entity[count];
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
        public void ResetPositions() { for (int i = 0; i < _entities.Length; i++) _em.SetComponent(_entities[i], new SPos { X = i, Y = i, Z = i }); }
        public void AddRemoveTag()
        {
            for (int i = 0; i < _entities.Length; i++) _em.AddComponent(_entities[i], new STag { V = 1 });
            for (int i = 0; i < _entities.Length; i++) _em.RemoveComponent<STag>(_entities[i]);
        }
        public void DestroyAll() { for (int i = 0; i < _entities.Length; i++) _em.DestroyEntity(_entities[i]); _entities = Array.Empty<Strada.Core.ECS.Entity>(); }
        public long Checksum() { double s = 0; _em.ForEach<SPos>((int e, ref SPos p) => s += p.X); return (long)s; }
        public void Dispose() { _em.Dispose(); }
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
        public int Count => _entities.IsCreated ? _entities.Length : 0;
        public UnityEntitiesAdapter()
        {
            _world = new World("Comparative");
            _em = _world.EntityManager;
            _main = _world.GetOrCreateSystemManaged<EntitiesMainThreadMoveSystem>();
            _parallel = _world.GetOrCreateSystemManaged<EntitiesParallelMoveSystem>();
            _archetype = _em.CreateArchetype(typeof(EPos), typeof(EVel));
            _posQuery = _em.CreateEntityQuery(typeof(EPos));
        }
        public void Create(int count)
        {
            _entities = new NativeArray<Unity.Entities.Entity>(count, Allocator.Persistent);
            _em.CreateEntity(_archetype, _entities);
            for (int i = 0; i < count; i++)
            {
                _em.SetComponentData(_entities[i], new EPos { X = i, Y = i, Z = i });
                _em.SetComponentData(_entities[i], new EVel { X = 1, Y = 2, Z = 3 });
            }
        }
        public void IterateMainThread(int frames) { for (int f = 0; f < frames; f++) _main.Update(); }
        public void IterateParallel(int frames)
        {
            for (int f = 0; f < frames; f++) { _parallel.Update(); _em.CompleteAllTrackedJobs(); }
        }
        public void ResetPositions() { for (int i = 0; i < _entities.Length; i++) _em.SetComponentData(_entities[i], new EPos { X = i, Y = i, Z = i }); }
        public void AddRemoveTag()
        {
            for (int i = 0; i < _entities.Length; i++) _em.AddComponentData(_entities[i], new ETag { V = 1 });
            for (int i = 0; i < _entities.Length; i++) _em.RemoveComponent<ETag>(_entities[i]);
        }
        public void DestroyAll()
        {
            if (!_entities.IsCreated) return;
            for (int i = 0; i < _entities.Length; i++) _em.DestroyEntity(_entities[i]);
            _entities.Dispose();
        }
        public long Checksum()
        {
            var arr = _posQuery.ToComponentDataArray<EPos>(Allocator.Temp);
            double s = 0; for (int i = 0; i < arr.Length; i++) s += arr[i].X;
            arr.Dispose();
            return (long)s;
        }
        public void Dispose() { if (_entities.IsCreated) _entities.Dispose(); _world.Dispose(); }
    }
}
