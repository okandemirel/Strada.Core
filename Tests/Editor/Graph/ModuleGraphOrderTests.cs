using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.Editor.DataProviders.Models;
using Strada.Core.Editor.Graph;

namespace Strada.Core.Editor.Tests.Graph
{
    /// <summary>
    /// M10-34: the module graph numbered modules in Kahn waves sorted by priority, while the
    /// bootstrapper sorts by priority and then runs a depth-first topological sort, so the
    /// "#n" badges could disagree with the order modules actually initialise in.
    /// </summary>
    [TestFixture]
    public class ModuleGraphOrderTests
    {
        static ModuleInfoData Module(Type type, int priority, params Type[] deps) =>
            new ModuleInfoData { ModuleType = type, Name = type.Name, Priority = priority, Dependencies = new List<Type>(deps) };

        [Test]
        public void TheOrder_IsTheBootstrappersPriorityThenDepthFirstOrder()
        {
            var a = Module(typeof(int), 0, typeof(string));
            var b = Module(typeof(string), 10);
            var c = Module(typeof(float), 5);

            var order = ModuleGraphView.ComputeInitializationOrder(new List<ModuleInfoData> { c, b, a });

            Assert.That(order, Is.EqualTo(new[] { typeof(string), typeof(int), typeof(float) }));
        }

        [Test]
        public void ACycle_StillListsEveryModule()
        {
            var a = Module(typeof(int), 0, typeof(string));
            var b = Module(typeof(string), 1, typeof(int));

            var order = ModuleGraphView.ComputeInitializationOrder(new List<ModuleInfoData> { a, b });

            Assert.That(order, Is.EquivalentTo(new[] { typeof(int), typeof(string) }));
        }
    }
}
