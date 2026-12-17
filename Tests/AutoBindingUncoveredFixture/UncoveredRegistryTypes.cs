using Strada.Core.DI.Attributes;

[assembly: Strada.Core.DI.AutoBinding.AutoBindingScope]

namespace AutoBindingUncoveredFixture
{
    // For AutoBindingRegistryLookupTests.AnIncompleteRegistry_LeavesItsAssemblyToTheScan. This
    // assembly's name matches none of the scanner's default include patterns, and its generated
    // registry does not cover it: the generator cannot name the private nested type below (it
    // warns STRADA006 and emits no factory for it), so the registry says CoversAllAttributedTypes
    // false and the runtime must scan this assembly by reflection.

    [AutoRegisterSingleton]
    public sealed class UncoveredPublicService { }

    public sealed class UncoveredOuter
    {
        [AutoRegisterSingleton]
        private sealed class UncoveredHiddenService { }
    }
}
