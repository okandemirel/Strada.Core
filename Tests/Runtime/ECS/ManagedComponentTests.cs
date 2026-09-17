using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;

namespace Strada.Core.Tests.Tests.Runtime.ECS
{
    /// <summary>
    /// Components are unmanaged structs. The guarantee is the `unmanaged` constraint on
    /// EntityManager's generic API; this pins it through reflection, where a class argument
    /// is refused by the runtime. The previous version caught every exception — including
    /// the Assert.Fail it raised itself — and turned it into a pass (QA-01).
    /// </summary>
    [TestFixture]
    public class ManagedComponentTests
    {
        private class ManagedData : IComponent { public string Text; }
        private struct UnmanagedData : IComponent { public int Value; }

        static MethodInfo AddComponentWithValue() =>
            typeof(EntityManager).GetMethods()
                .Single(m => m.Name == "AddComponent" && m.IsGenericMethodDefinition && m.GetParameters().Length == 2);

        [Test]
        public void AddComponent_ConstrainsTheComponentToUnmanaged()
        {
            var parameter = AddComponentWithValue().GetGenericArguments()[0];

            // The C# compiler expresses `unmanaged` as the struct constraint plus [IsUnmanaged].
            Assert.That(parameter.GenericParameterAttributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint), Is.True);
            Assert.That(parameter.GetCustomAttributes().Any(a => a.GetType().Name == "IsUnmanagedAttribute"), Is.True,
                "the unmanaged constraint is what keeps class components out of the storages");
        }

        [Test]
        public void AddComponent_WithAClassArgument_IsRefusedByTheRuntime()
        {
            var method = AddComponentWithValue();

            Assert.Throws<ArgumentException>(() => method.MakeGenericMethod(typeof(ManagedData)),
                "MakeGenericMethod must reject a class where the constraint demands an unmanaged struct");
        }

        [Test]
        public void AddComponent_WithAnUnmanagedStruct_Works()
        {
            using var manager = new EntityManager();
            var entity = manager.CreateEntity();

            var generic = AddComponentWithValue().MakeGenericMethod(typeof(UnmanagedData));
            generic.Invoke(manager, new object[] { entity, new UnmanagedData { Value = 7 } });

            Assert.That(manager.GetComponent<UnmanagedData>(entity).Value, Is.EqualTo(7));
        }
    }
}
