using System;
using Strada.Core.DI.Attributes;

[assembly: Strada.Core.DI.AutoBinding.AutoBindingScope]

// The test's own namespace, so the implementation type names alone decide the name order.
namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// A second assembly with a generated registry, for
    /// AutoBindingRegistryLookupTests.Priority_DecidesTheWinner_AcrossAssemblies. Its registration
    /// has the lower priority, and its name sorts after AHighPriorityPick's, so the name order
    /// alone would make it register last and win.
    /// </summary>
    [AutoRegisterSingleton(As = typeof(ICloneable), Priority = 0)]
    public sealed class ZLowPriorityPick : ICloneable
    {
        public object Clone() => this;
    }
}
