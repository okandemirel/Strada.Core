using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.ECS.World;
using Strada.Core.Editor.Profiling;

namespace Strada.Core.Editor.Tests.Windows
{
    /// <summary>
    /// B9 (M05-02): the Dashboard's Performance tab owned a SystemProfiler that nothing
    /// fed. Both it and the System Profiler window now sample through this collector. The
    /// Dashboard's call site runs only in Play Mode, so it is checked by reading; this pins
    /// what the collector records.
    /// </summary>
    [TestFixture]
    public class SystemTimingCollectorTests
    {
        private sealed class MoveSystem { }
        private sealed class PhysicsSystem { }

        private sealed class FakeSource : ISystemTimingSource
        {
            public readonly Dictionary<Type, double> Times = new Dictionary<Type, double>();
            public readonly Dictionary<Type, int> Frames = new Dictionary<Type, int>();
            public readonly List<(Type, UpdatePhase)> Systems = new List<(Type, UpdatePhase)>();
            public IReadOnlyDictionary<Type, double> LastExecutionTimes => Times;
            public int LastExecutionFrame { get; set; } = -1;
            public IReadOnlyDictionary<Type, int> LastExecutionFrames => Frames;
            public void CollectSystems(List<(Type type, UpdatePhase phase)> output) => output.AddRange(Systems);

            public void Ran(Type system, int frame, double ms)
            {
                Times[system] = ms;
                Frames[system] = frame;
                LastExecutionFrame = frame;
            }
        }

        private SystemProfiler _profiler;
        private SystemTimingCollector _collector;
        private FakeSource _source;
        private ISystemTimingSource[] _sources;

        [SetUp]
        public void SetUp()
        {
            _profiler = new SystemProfiler();
            _profiler.StartRecording();
            _collector = new SystemTimingCollector(_profiler);
            _source = new FakeSource();
            _sources = new ISystemTimingSource[] { _source };
        }

        [TearDown]
        public void TearDown() => _profiler.Dispose();

        [Test]
        public void RegisterSystems_UsesTheEditorPhase()
        {
            _source.Systems.Add((typeof(PhysicsSystem), UpdatePhase.FixedUpdate));
            _collector.RegisterSystems(_sources);
            Assert.That(_profiler.GetSystemPhase(typeof(PhysicsSystem)),
                Is.EqualTo(Strada.Core.Editor.DataProviders.Models.UpdatePhase.FixedUpdate));
        }

        [Test]
        public void Collect_RecordsEachExecutionOnce()
        {
            _source.Ran(typeof(MoveSystem), frame: 1, ms: 2.0);
            Assert.That(_collector.Collect(_sources), Is.EqualTo(1));
            Assert.That(_collector.Collect(_sources), Is.EqualTo(0), "the same frame polled again is not a new sample");

            _source.Ran(typeof(MoveSystem), frame: 2, ms: 3.0);
            Assert.That(_collector.Collect(_sources), Is.EqualTo(1));

            var samples = _profiler.GetSamples(typeof(MoveSystem));
            Assert.That(samples.Count, Is.EqualTo(2));
            Assert.That(samples[0].ExecutionTimeMs, Is.EqualTo(2.0));
            Assert.That(samples[1].ExecutionTimeMs, Is.EqualTo(3.0));
        }

        [Test]
        public void Collect_DoesNotReRecordASystemThatDidNotRun()
        {
            _source.Ran(typeof(MoveSystem), frame: 1, ms: 1.0);
            _source.Ran(typeof(PhysicsSystem), frame: 1, ms: 4.0);
            _collector.Collect(_sources);

            _source.Ran(typeof(MoveSystem), frame: 2, ms: 1.5);   // physics skipped this frame
            Assert.That(_collector.Collect(_sources), Is.EqualTo(1));
            Assert.That(_profiler.GetSamples(typeof(PhysicsSystem)).Count, Is.EqualTo(1));
        }
    }
}
