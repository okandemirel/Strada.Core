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
}
