using System;
using System.Reflection;

namespace Strada.Core.Tests.Tests.Runtime.Services
{
    /// <summary>
    /// Reads how many Update callbacks the Strada PlayerLoop holds. A disposed registrant can
    /// guard its own callback into a no-op, so watching its behaviour cannot show whether it
    /// actually unregistered; the count can.
    /// </summary>
    public static class PlayerLoopProbe
    {
        private static readonly FieldInfo UpdateCallbacks = typeof(Strada.Core.Core.PlayerLoop)
            .GetField("_updateCallbacks", BindingFlags.NonPublic | BindingFlags.Static);

        public static int UpdateCallbackCount() => ((Array)UpdateCallbacks.GetValue(null)).Length;
    }
}
