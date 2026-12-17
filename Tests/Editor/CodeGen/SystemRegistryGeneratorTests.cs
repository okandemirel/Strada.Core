using NUnit.Framework;
using Strada.Core.ECS.Systems;
using Strada.Core.Editor.CodeGen;
using Strada.Core.Modules;

namespace Strada.Core.Editor.Tests.CodeGen
{
    /// <summary>
    /// M06-54: the registry ordered systems by [SystemOrder] only, while the runtime reads
    /// [StradaSystem(Order)] and [ExecutionOrder]. M06-55: a type in a namespace such as
    /// Game.@event was emitted as Game.event and the generated file did not compile.
    /// </summary>
    [TestFixture]
    public class SystemRegistryGeneratorTests
    {
        [StradaSystem(Order = 30)]
        public class StradaOrdered { }

        [ExecutionOrder(20)]
        public class ExecutionOrdered { }

        [SystemOrder(10)]
        public class SystemOrdered { }

        public class Unordered { }

        [Test]
        public void TheOrder_IsReadTheWayTheRuntimeReadsIt()
        {
            Assert.That(SystemRegistryGenerator.ResolveOrder(typeof(StradaOrdered)), Is.EqualTo(30));
            Assert.That(SystemRegistryGenerator.ResolveOrder(typeof(ExecutionOrdered)), Is.EqualTo(20));
            Assert.That(SystemRegistryGenerator.ResolveOrder(typeof(SystemOrdered)), Is.EqualTo(10));
            Assert.That(SystemRegistryGenerator.ResolveOrder(typeof(Unordered)), Is.EqualTo(0));
        }

        [Test]
        public void AKeywordNamespaceSegment_IsEscaped()
        {
            Assert.That(SystemRegistryGenerator.EmittableTypeName(typeof(@event.KeywordNamespaceSystem)),
                Is.EqualTo("Strada.Core.Editor.Tests.CodeGen.@event.KeywordNamespaceSystem"));
        }
    }
}

namespace Strada.Core.Editor.Tests.CodeGen.@event
{
    public class KeywordNamespaceSystem { }
}
