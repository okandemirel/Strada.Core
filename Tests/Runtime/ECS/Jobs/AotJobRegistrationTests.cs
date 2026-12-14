using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Jobs;
using Unity.Burst;

[assembly: Unity.Jobs.RegisterGenericJobType(typeof(ComponentJobParallel<Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.AddOne, Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Counter>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(ComponentJobParallel<Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.AddBoth, Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Counter, Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Other>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(ComponentJobParallelAligned<Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.AddBoth, Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Counter, Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Other>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(ComponentJobParallel<Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.AddThree, Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Counter, Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Other, Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Third>))]
[assembly: Unity.Jobs.RegisterGenericJobType(typeof(ComponentJobParallel<Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.AddFour, Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Counter, Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Other, Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Third, Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Fourth>))]

namespace Strada.Core.Tests.Tests.Runtime.ECS.Jobs
{
    /// <summary>
    /// QA-02: the closed generic job instantiations EntityJobs documents. In the Editor this
    /// only proves the API shape; in an IL2CPP player (the `il2cpp-player` CI job runs this
    /// category there) an instantiation missing its RegisterGenericJobType is the difference
    /// between a Burst job and an interpreted one — or an ExecutionEngineException.
    /// </summary>
    [TestFixture]
    [Category("AOT")]
    public class AotJobRegistrationTests
    {
        public struct Counter : IComponent { public int Value; }
        public struct Other : IComponent { public int Value; }

        [BurstCompile]
        public struct AddOne : IJobComponent<Counter>
        {
            public void Execute(int entity, ref Counter c) => c.Value += 1;
        }

        [BurstCompile]
        public struct AddBoth : IJobComponent<Counter, Other>
        {
            public void Execute(int entity, ref Counter c, ref Other o) { c.Value += 1; o.Value += 2; }
        }

        [Test]
        public void RegisteredOneComponentJob_RunsThroughTheGenericApi()
        {
            using var em = new EntityManager();
            var e = em.CreateEntity();
            em.AddComponent(e, new Counter());

            em.ScheduleParallel<AddOne, Counter>(new AddOne()).Complete();
            em.RunParallel<AddOne, Counter>(new AddOne());

            Assert.That(em.GetComponent<Counter>(e).Value, Is.EqualTo(2));
        }

        public struct Third : IComponent { public int Value; }
        public struct Fourth : IComponent { public int Value; }

        [BurstCompile]
        public struct AddThree : IJobComponent<Counter, Other, Third>
        {
            public void Execute(int entity, ref Counter c, ref Other o, ref Third t) { c.Value += 1; o.Value += 1; t.Value += 1; }
        }

        [BurstCompile]
        public struct AddFour : IJobComponent<Counter, Other, Third, Fourth>
        {
            public void Execute(int entity, ref Counter c, ref Other o, ref Third t, ref Fourth f) { c.Value += 1; o.Value += 1; t.Value += 1; f.Value += 1; }
        }

        [Test]
        public void RegisteredThreeAndFourComponentJobs_RunThroughTheGenericApi()
        {
            using var em = new EntityManager();
            var e = em.CreateEntity();
            em.AddComponent(e, new Counter()); em.AddComponent(e, new Other()); em.AddComponent(e, new Third()); em.AddComponent(e, new Fourth());

            em.ScheduleParallel<AddThree, Counter, Other, Third>(new AddThree()).Complete();
            em.ScheduleParallel<AddFour, Counter, Other, Third, Fourth>(new AddFour()).Complete();

            Assert.That(em.GetComponent<Counter>(e).Value, Is.EqualTo(2));
            Assert.That(em.GetComponent<Third>(e).Value, Is.EqualTo(2));
            Assert.That(em.GetComponent<Fourth>(e).Value, Is.EqualTo(1));
        }

        // Registered by no one in this file: Strada's source generator must do it (M02-07).
        [BurstCompile]
        public struct GeneratedOnly : IJobComponent<Counter, Other>
        {
            public void Execute(int entity, ref Counter c, ref Other o) => c.Value += o.Value;
        }

        // No [BurstCompile]: the generator leaves it alone, so it can never fail a player build.
        public struct NotForBurst : IJobComponent<Counter>
        {
            public void Execute(int entity, ref Counter c) => c.Value++;
        }

        [Test]
        public void AJobWithoutHandWrittenAttributes_HasItsWrappersRegisteredByTheGenerator()
        {
            // Counted, not collected into a set: a registration emitted twice must show as 2.
            var registered = new System.Collections.Generic.Dictionary<System.Type, int>();
            foreach (var data in typeof(AotJobRegistrationTests).Assembly.GetCustomAttributesData())
                if (data.AttributeType == typeof(Unity.Jobs.RegisterGenericJobTypeAttribute) && data.ConstructorArguments.Count == 1)
                {
                    var type = (System.Type)data.ConstructorArguments[0].Value;
                    registered.TryGetValue(type, out int count);
                    registered[type] = count + 1;
                }
            int Count(System.Type type) => registered.TryGetValue(type, out int c) ? c : 0;

            Assert.AreEqual(1, Count(typeof(ComponentJobParallel<GeneratedOnly, Counter, Other>)));
            Assert.AreEqual(1, Count(typeof(ComponentJobParallelAligned<GeneratedOnly, Counter, Other>)));
            Assert.AreEqual(1, Count(typeof(ComponentJobParallel<AddOne, Counter>)), "a hand-written registration is kept, not doubled");
            Assert.AreEqual(0, Count(typeof(ComponentJobParallel<NotForBurst, Counter>)), "a job without [BurstCompile] is not registered");
        }

        [Test]
        public void RegisteredTwoComponentJob_RunsThroughTheGenericApi()
        {
            using var em = new EntityManager();
            var e = em.CreateEntity();
            em.AddComponent(e, new Counter());
            em.AddComponent(e, new Other());

            em.ScheduleParallel<AddBoth, Counter, Other>(new AddBoth()).Complete();

            Assert.That(em.GetComponent<Counter>(e).Value, Is.EqualTo(1));
            Assert.That(em.GetComponent<Other>(e).Value, Is.EqualTo(2));
        }
    }
}
