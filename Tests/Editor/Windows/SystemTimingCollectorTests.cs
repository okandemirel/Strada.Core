using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.ECS.World;
using Strada.Core.Editor.Profiling;
using EditorPhase = Strada.Core.Editor.DataProviders.Models.UpdatePhase;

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

        // M07-45: a system first seen by Collect was auto-registered as Update, and the
        // profiler ignored every later registration of it.
        [Test]
        public void Collect_RegistersALateSystemUnderItsOwnPhase()
        {
            _source.Systems.Add((typeof(PhysicsSystem), UpdatePhase.FixedUpdate));
            _source.Ran(typeof(PhysicsSystem), frame: 1, ms: 1.0);

            _collector.Collect(_sources);

            Assert.That(_profiler.GetSystemPhase(typeof(PhysicsSystem)), Is.EqualTo(EditorPhase.FixedUpdate));
        }

        [Test]
        public void RegisterSystem_CorrectsAnAutoRegisteredPhase()
        {
            _profiler.RecordSample(typeof(PhysicsSystem), 1.0);
            _profiler.RegisterSystem(typeof(PhysicsSystem), EditorPhase.FixedUpdate);

            Assert.That(_profiler.GetSystemPhase(typeof(PhysicsSystem)), Is.EqualTo(EditorPhase.FixedUpdate));
        }

        // M10-104: the collector kept a frame entry, and so a reference, for every source it
        // had ever seen.
        [Test]
        public void Collect_ForgetsSourcesThatAreGone()
        {
            _source.Ran(typeof(MoveSystem), frame: 1, ms: 1.0);
            _collector.Collect(_sources);
            Assert.That(_collector.TrackedFrameCount, Is.EqualTo(1));

            var next = new FakeSource();
            next.Ran(typeof(PhysicsSystem), frame: 1, ms: 1.0);
            _collector.Collect(new ISystemTimingSource[] { next });

            Assert.That(_collector.TrackedFrameCount, Is.EqualTo(1), "only the live source is remembered");
        }

        // M10-79: the World's scheduler and the bootstrapper's runner were both sampled even
        // when the runner belonged to another World.
        [Test]
        public void Sources_SkipARunnerOfAnotherWorld()
        {
            var current = new ECSBuilder().Build();
            var other = new ECSBuilder().Build();
            try
            {
                var sources = new List<ISystemTimingSource>();
                SystemTimingSources.Select(sources, current, other, _source);
                Assert.That(sources, Is.EqualTo(new ISystemTimingSource[] { current.SystemScheduler }));

                sources.Clear();
                SystemTimingSources.Select(sources, current, current, _source);
                Assert.That(sources, Is.EqualTo(new ISystemTimingSource[] { current.SystemScheduler, _source }));

                sources.Clear();
                SystemTimingSources.Select(sources, null, other, _source);
                Assert.That(sources, Is.EqualTo(new ISystemTimingSource[] { _source }), "with no ambient World the runner is all there is");
            }
            finally
            {
                current.Dispose();
                other.Dispose();
            }
        }

        // M07-71: a zero-sized buffer divided by zero on its first Add.
        [Test]
        public void ZeroSizedBuffer_StillRecords()
        {
            var buffer = new CircularBuffer<int>(0);
            Assert.DoesNotThrow(() => buffer.Add(1));
            Assert.That(buffer.Count, Is.EqualTo(1));

            var profiler = new SystemProfiler(0);
            profiler.StartRecording();
            Assert.DoesNotThrow(() => profiler.RecordSample(typeof(MoveSystem), 1.0));
            profiler.Dispose();
        }

        [Test]
        public void ADisposedProfiler_DoesNotStartRecordingAgain()
        {
            var profiler = new SystemProfiler();
            profiler.Dispose();
            profiler.StartRecording();
            Assert.That(profiler.IsRecording, Is.False);
        }
    }
}