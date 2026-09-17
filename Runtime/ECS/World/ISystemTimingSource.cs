using System;
using System.Collections.Generic;

namespace Strada.Core.ECS.World
{
    /// <summary>
    /// What an editor profiler needs from anything that runs systems: which systems it runs,
    /// in which phase, and how long each took on its last execution.
    ///
    /// There are two runners — the World's <see cref="SystemScheduler"/> (ECSBuilder path) and
    /// the bootstrapper's SystemRunner (module path) — and the profiler and dashboard read only
    /// the first, so a bootstrapped game's systems never appeared in either and Record collected
    /// nothing (EDX-03). Both implement this; the editor reads every source it can find.
    /// </summary>
    public interface ISystemTimingSource
    {
        /// <summary>Milliseconds each system type took on its most recent execution.</summary>
        IReadOnlyDictionary<Type, double> LastExecutionTimes { get; }

        /// <summary>
        /// The frame (Time.frameCount) in which <see cref="LastExecutionTimes"/> was last
        /// written, so a sampler polling from the editor loop can tell a new measurement from
        /// the one it already recorded. -1 when nothing has run.
        /// </summary>
        int LastExecutionFrame { get; }

        /// <summary>The frame each system last ran in. A FixedUpdate system that did not run this frame keeps its old stamp.</summary>
        IReadOnlyDictionary<Type, int> LastExecutionFrames { get; }

        /// <summary>Appends every system this source runs, with its phase.</summary>
        void CollectSystems(List<(Type type, UpdatePhase phase)> output);
    }
}
