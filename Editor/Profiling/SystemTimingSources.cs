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
            Select(sources, World.Current, GameBootstrapper.World, GameBootstrapper.Systems);
            return sources;
        }

        /// <summary>
        /// Adds <paramref name="current"/>'s scheduler and the bootstrapper's
        /// <paramref name="runner"/>, which runs systems on <paramref name="runnerWorld"/>.
        /// </summary>
        internal static void Select(List<ISystemTimingSource> into, World current, World runnerWorld, ISystemTimingSource runner)
        {
            var scheduler = current?.SystemScheduler;
            if (scheduler != null) into.Add(scheduler);
            // The runner ticks the bootstrapper's World. Read next to another World's scheduler,
            // two Worlds' systems of one type would be merged into one profiler row (M10-79).
            bool sameWorld = current == null || runnerWorld == null || ReferenceEquals(runnerWorld, current);
            if (runner != null && sameWorld && !into.Contains(runner)) into.Add(runner);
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
        // Scratch for pruning the entries of sources that are gone.
        private readonly HashSet<ISystemTimingSource> _liveSources = new HashSet<ISystemTimingSource>();
        private readonly List<(ISystemTimingSource, Type)> _staleKeys = new List<(ISystemTimingSource, Type)>();

        public SystemTimingCollector(SystemProfiler profiler)
        {
            _profiler = profiler ?? throw new ArgumentNullException(nameof(profiler));
        }

        /// <summary>Registers every system the sources run, under its editor phase.</summary>
        public void RegisterSystems(IEnumerable<ISystemTimingSource> sources)
        {
            foreach (var source in sources)
                RegisterSource(source);
        }

        private void RegisterSource(ISystemTimingSource source)
        {
            _systemScratch.Clear();
            source.CollectSystems(_systemScratch);
            foreach (var (type, phase) in _systemScratch)
                _profiler.RegisterSystem(type, ToEditorPhase(phase));
        }

        /// <summary>Records each execution the sources made since the last call; returns how many.</summary>
        public int Collect(IEnumerable<ISystemTimingSource> sources)
        {
            int recorded = 0;
            _liveSources.Clear();
            foreach (var source in sources)
            {
                _liveSources.Add(source);
                bool sourceRegistered = false;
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
                    // A system that appeared after RegisterSystems: RecordSample would file it
                    // under Update, so register the source's systems with their phases first (M07-45).
                    if (!sourceRegistered && !_profiler.IsRegistered(kvp.Key))
                    {
                        RegisterSource(source);
                        sourceRegistered = true;
                    }
                    _profiler.RecordSample(kvp.Key, kvp.Value);
                    recorded++;
                }
            }

            // A source no longer offered (a stopped scheduler, a replaced runner) is forgotten,
            // so the collector does not keep it alive for the rest of the editor session (M10-104).
            foreach (var key in _sampledFrames.Keys)
                if (!_liveSources.Contains(key.source)) _staleKeys.Add(key);
            foreach (var key in _staleKeys)
                _sampledFrames.Remove(key);
            _staleKeys.Clear();
            _liveSources.Clear();
            return recorded;
        }

        /// <summary>Forgets which frames were sampled, e.g. when a new play session starts.</summary>
        public void Reset() => _sampledFrames.Clear();

        /// <summary>How many (source, system) pairs the collector remembers a sampled frame for.</summary>
        internal int TrackedFrameCount => _sampledFrames.Count;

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
