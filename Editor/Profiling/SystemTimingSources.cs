using System;
using System.Collections.Generic;
using Strada.Core.Bootstrap;
using Strada.Core.ECS.World;

namespace Strada.Core.Editor.Profiling
{
    /// <summary>
    /// Every runner of systems the editor can see right now: the ambient World's scheduler
    /// and the bootstrapper's SystemRunner. The profiler and the dashboard read all of them
    /// instead of only the World's scheduler, which showed nothing for a bootstrapped game
    /// (EDX-03).
    /// </summary>
    public static class SystemTimingSources
    {
        public static List<ISystemTimingSource> All()
        {
            var sources = new List<ISystemTimingSource>(2);
            var scheduler = World.Current?.SystemScheduler;
            if (scheduler != null) sources.Add(scheduler);
            var runner = GameBootstrapper.Systems;
            if (runner != null && !sources.Contains(runner)) sources.Add(runner);
            return sources;
        }
    }

    /// <summary>
    /// Feeds a <see cref="SystemProfiler"/> from timing sources: registers their systems
    /// and records one sample per execution. The System Profiler window and the Dashboard's
    /// Performance tab both sample through this; the Dashboard used to own a profiler that
    /// nothing fed, so its tab waited for data forever.
    /// </summary>
    public sealed class SystemTimingCollector
    {
        private readonly SystemProfiler _profiler;
        private readonly List<(Type type, UpdatePhase phase)> _systemScratch = new List<(Type, UpdatePhase)>();
        // The frame each system was last sampled at, so a source that has not run since is
        // not recorded again as if it had.
        private readonly Dictionary<(ISystemTimingSource source, Type system), int> _sampledFrames =
            new Dictionary<(ISystemTimingSource, Type), int>();

        public SystemTimingCollector(SystemProfiler profiler)
        {
            _profiler = profiler ?? throw new ArgumentNullException(nameof(profiler));
        }

        /// <summary>Registers every system the sources run, under its editor phase.</summary>
        public void RegisterSystems(IEnumerable<ISystemTimingSource> sources)
        {
            foreach (var source in sources)
            {
                _systemScratch.Clear();
                source.CollectSystems(_systemScratch);
                foreach (var (type, phase) in _systemScratch)
                    _profiler.RegisterSystem(type, ToEditorPhase(phase));
            }
        }

        /// <summary>Records each execution the sources made since the last call; returns how many.</summary>
        public int Collect(IEnumerable<ISystemTimingSource> sources)
        {
            int recorded = 0;
            foreach (var source in sources)
            {
                // One sample per execution: the editor loop polls faster than the game
                // may run, and re-recording the same frame's numbers inflated the stats.
                // Per system, not per source: a FixedUpdate system that did not run this
                // frame must not be re-recorded because an Update system did.
                var frames = source.LastExecutionFrames;
                foreach (var kvp in source.LastExecutionTimes)
                {
                    if (!frames.TryGetValue(kvp.Key, out var frame)) continue;
                    var key = (source, kvp.Key);
                    if (_sampledFrames.TryGetValue(key, out var seen) && seen == frame) continue;
                    _sampledFrames[key] = frame;
                    _profiler.RecordSample(kvp.Key, kvp.Value);
                    recorded++;
                }
            }
            return recorded;
        }

        /// <summary>Forgets which frames were sampled, e.g. when a new play session starts.</summary>
        public void Reset() => _sampledFrames.Clear();

        internal static DataProviders.Models.UpdatePhase ToEditorPhase(UpdatePhase runtimePhase)
        {
            return runtimePhase switch
            {
                UpdatePhase.Initialization => DataProviders.Models.UpdatePhase.PreUpdate,
                UpdatePhase.Update => DataProviders.Models.UpdatePhase.Update,
                UpdatePhase.LateUpdate => DataProviders.Models.UpdatePhase.LateUpdate,
                UpdatePhase.FixedUpdate => DataProviders.Models.UpdatePhase.FixedUpdate,
                _ => DataProviders.Models.UpdatePhase.Update
            };
        }
    }
}
