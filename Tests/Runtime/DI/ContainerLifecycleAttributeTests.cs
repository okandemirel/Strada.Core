using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.DI.Attributes;
using Strada.Core.Modules;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// M01-06: [PostConstruct] and [DeConstruct] were declared, documented and never called.
    /// A container-built object now has its [PostConstruct] methods run once, after
    /// construction and member injection, and its [DeConstruct] methods run once, before
    /// Dispose, when the container that owns it disposes it. Base-class methods count.
    /// </summary>
    [TestFixture]
    public sealed class ContainerLifecycleAttributeTests
    {
        private static readonly List<string> Log = new List<string>();

        [SetUp]
        public void SetUp() => Log.Clear();

        [TearDown]
        public void TearDown() => DirectFactory<Opened>.Clear();

        public sealed class Dependency { }

        public sealed class Opened
        {
            public readonly Dependency Dependency;
            public int Opens;
            public Opened(Dependency dependency) => Dependency = dependency;

            [PostConstruct]
            private void Open()
            {
                Opens++;
                Log.Add("open:" + (Dependency != null));
            }
        }

        public class BaseWithHooks
        {
            [PostConstruct] private void BaseOpen() => Log.Add("base-open");
            [DeConstruct] private void BaseClose() => Log.Add("base-close");
        }

        public sealed class DerivedWithHooks : BaseWithHooks
        {
            [PostConstruct] private void Open() => Log.Add("derived-open");
        }

        public sealed class ClosesWithoutIDisposable
        {
            [DeConstruct] private void Close() => Log.Add("close");
        }

        public sealed class ClosesThenDisposes : IDisposable
        {
            [DeConstruct] private void Close() => Log.Add("close");
            public void Dispose() => Log.Add("dispose");
        }

        public sealed class InjectedThenOpened
        {
            [Inject] public Dependency Injected;
            [PostConstruct] private void Open() => Log.Add("open:" + (Injected != null));
        }

        [Test]
        public void PostConstruct_RunsOnce_AfterConstruction_ForASingleton()
        {
            var builder = new ContainerBuilder();
            builder.Register<Dependency>();
            builder.Register<Opened>();
            using var container = builder.Build();

            var first = container.Resolve<Opened>();
            var second = container.Resolve<Opened>();

            Assert.That(second, Is.SameAs(first));
            Assert.That(first.Opens, Is.EqualTo(1));
            Assert.That(Log, Is.EqualTo(new[] { "open:True" }));
        }

        [Test]
        public void PostConstruct_RunsForEveryTransient()
        {
            var builder = new ContainerBuilder();
            builder.Register<Dependency>();
            builder.Register<Opened>(Lifetime.Transient);
            using var container = builder.Build();

            container.Resolve<Opened>();
            container.Resolve<Opened>();

            Assert.That(Log, Is.EqualTo(new[] { "open:True", "open:True" }));
        }

        [Test]
        public void PostConstruct_RunsForATypeBuiltByItsGeneratedFactory()
        {
            int calls = 0;
            DirectFactory<Opened>.Register(c => { calls++; return new Opened(c.Resolve<Dependency>()); });
            var builder = new ContainerBuilder();
            builder.Register<Dependency>();
            builder.Register<Opened>();
            using var container = builder.Build();

            Assert.That(container.Resolve<Opened>().Opens, Is.EqualTo(1));
            Assert.That(calls, Is.EqualTo(1), "the generated factory must be the one that built it");
        }

        [Test]
        public void PostConstruct_RunsAfterMemberInjection()
        {
            var builder = new ContainerBuilder();
            builder.Register<Dependency>();
            new ModuleBuilder(builder).RegisterService<InjectedThenOpened>();
            using var container = builder.Build();

            container.Resolve<InjectedThenOpened>();

            Assert.That(Log, Is.EqualTo(new[] { "open:True" }));
        }

        [Test]
        public void BaseClassHooks_Run_BaseFirst()
        {
            var builder = new ContainerBuilder();
            builder.Register<DerivedWithHooks>();
            var container = builder.Build();

            container.Resolve<DerivedWithHooks>();
            container.Dispose();

            Assert.That(Log, Is.EqualTo(new[] { "base-open", "derived-open", "base-close" }));
        }

        [Test]
        public void DeConstruct_RunsOnContainerDispose_ForANonDisposableSingleton()
        {
            var builder = new ContainerBuilder();
            builder.Register<ClosesWithoutIDisposable>();
            var container = builder.Build();
            container.Resolve<ClosesWithoutIDisposable>();

            container.Dispose();
            container.Dispose();

            Assert.That(Log, Is.EqualTo(new[] { "close" }));
        }

        [Test]
        public void DeConstruct_RunsOnce_BeforeDispose()
        {
            var builder = new ContainerBuilder();
            builder.Register<ClosesThenDisposes>();
            var container = builder.Build();
            container.Resolve<ClosesThenDisposes>();

            container.Dispose();

            Assert.That(Log, Is.EqualTo(new[] { "close", "dispose" }));
        }

        [Test]
        public void DeConstruct_DoesNotRun_ForAnInstanceNeverResolved()
        {
            var builder = new ContainerBuilder();
            builder.Register<ClosesWithoutIDisposable>();
            builder.Build().Dispose();

            Assert.That(Log, Is.Empty);
        }

        // --- Review round 1, item 2: a candidate the container throws away is still closed ---

        public sealed class Counted
        {
            public static int Opens, Closes;
            public static Barrier Rendezvous;
            public static ManualResetEventSlim Gate;
            public static ManualResetEventSlim Entered;

            public Counted()
            {
                Entered?.Set();
                Rendezvous?.SignalAndWait(TimeSpan.FromSeconds(5));
                Gate?.Wait(TimeSpan.FromSeconds(5));
            }

            [PostConstruct] private void Open() => Interlocked.Increment(ref Opens);
            [DeConstruct] private void Close() => Interlocked.Increment(ref Closes);
        }

        private static void ResetCounted()
        {
            Counted.Opens = Counted.Closes = 0;
            Counted.Rendezvous = null;
            Counted.Gate = null;
            Counted.Entered = null;
        }

        [Test]
        public void TwoThreadsRacingForASingleton_TheLosersCandidate_HasItsDeConstructRun()
        {
            ResetCounted();
            var builder = new ContainerBuilder();
            builder.Register<Counted>();
            var container = builder.Build();
            try
            {
                // Both constructors run before either publishes, so one candidate is discarded.
                Counted.Rendezvous = new Barrier(2);
                var first = Task.Run(() => container.Resolve<Counted>());
                var second = Task.Run(() => container.Resolve<Counted>());
                Assert.That(Task.WaitAll(new Task[] { first, second }, TimeSpan.FromSeconds(10)), Is.True);

                Assert.That(first.Result, Is.SameAs(second.Result));
                Assert.That(Counted.Opens, Is.EqualTo(2), "both candidates were built");
                Assert.That(Counted.Closes, Is.EqualTo(1), "the discarded one is closed at once");
            }
            finally
            {
                Counted.Rendezvous = null;
                container.Dispose();
            }
            Assert.That(Counted.Closes, Is.EqualTo(2), "and the published one when the container goes");
        }

        [Test]
        public void ASingletonFinishedAfterTheContainerWasDisposed_HasItsDeConstructRun()
        {
            ResetCounted();
            var builder = new ContainerBuilder();
            builder.Register<Counted>();
            var container = builder.Build();
            Counted.Gate = new ManualResetEventSlim(false);
            Counted.Entered = new ManualResetEventSlim(false);

            var late = Task.Run(() => container.Resolve<Counted>());
            Assert.That(Counted.Entered.Wait(TimeSpan.FromSeconds(5)), Is.True);
            container.Dispose();
            Counted.Gate.Set();

            var ex = Assert.Throws<AggregateException>(() => late.Wait(TimeSpan.FromSeconds(10)));
            Assert.That(ex.InnerException, Is.InstanceOf<ObjectDisposedException>());
            Assert.That(Counted.Opens, Is.EqualTo(1));
            Assert.That(Counted.Closes, Is.EqualTo(1), "the container is gone, so the late object is closed at once");
            ResetCounted();
        }

        // --- Review round 1, item 3: one object the container owns twice is closed once -------

        public interface IClosable { }

        public sealed class ClosesOnce : IClosable, IDisposable
        {
            public int Closes, Disposals;
            [DeConstruct] private void Close() => Closes++;
            public void Dispose() => Disposals++;
        }

        [Test]
        public void AnInstanceRegisteredUnderTwoKeys_IsClosedAndDisposedOnce()
        {
            var shared = new ClosesOnce();
            var builder = new ContainerBuilder();
            builder.RegisterInstance(shared);
            builder.RegisterInstance<IClosable>(shared);
            builder.Build().Dispose();

            Assert.That(shared.Closes, Is.EqualTo(1));
            Assert.That(shared.Disposals, Is.EqualTo(1));
        }

        [Test]
        public void ASingletonFactoryForwardingToAnotherSingleton_IsClosedAndDisposedOnce()
        {
            var builder = new ContainerBuilder();
            builder.Register<ClosesOnce>();
            builder.RegisterFactory<IClosable>(c => c.Resolve<ClosesOnce>(), Lifetime.Singleton);
            var container = builder.Build();
            var byFactory = container.Resolve<IClosable>();
            var byType = container.Resolve<ClosesOnce>();
            container.Dispose();

            Assert.That(byFactory, Is.SameAs(byType));
            Assert.That(byType.Closes, Is.EqualTo(1));
            Assert.That(byType.Disposals, Is.EqualTo(1));
        }

        public sealed class DependsOnClosesOnce : IDisposable
        {
            private readonly ClosesOnce _dependency;
            public bool DependencyWasAlive;
            public DependsOnClosesOnce(ClosesOnce dependency) => _dependency = dependency;
            public void Dispose() => DependencyWasAlive = _dependency.Closes == 0 && _dependency.Disposals == 0;
        }

        [Test]
        public void AnObjectOwnedTwice_IsReleasedAfterEverythingBuiltOnIt()
        {
            // The forwarding key is resolved after a dependent: the object is on the stack
            // below and above it. It is released at its first ownership, after the dependent.
            var builder = new ContainerBuilder();
            builder.Register<ClosesOnce>();
            builder.Register<DependsOnClosesOnce>();
            builder.RegisterFactory<IClosable>(c => c.Resolve<ClosesOnce>(), Lifetime.Singleton);
            var container = builder.Build();
            var dependent = container.Resolve<DependsOnClosesOnce>();
            container.Resolve<IClosable>();
            container.Dispose();

            Assert.That(dependent.DependencyWasAlive, Is.True);
        }

        // --- Review round 2, #2: a [PostConstruct] that fails part-way is unwound ------------

        public class OpensInBase
        {
            public static int Opens, Closes;
            [PostConstruct] private void Open() => Opens++;
            [DeConstruct] private void Close() => Closes++;
        }

        public sealed class FailsAfterTheBaseOpened : OpensInBase
        {
            [PostConstruct] private void Fail() => throw new InvalidOperationException("derived [PostConstruct] failed");
        }

        [Test]
        public void APostConstructThatFails_AfterABaseOneOpened_IsClosed_AndTheOriginalErrorReported()
        {
            OpensInBase.Opens = OpensInBase.Closes = 0;
            var builder = new ContainerBuilder();
            builder.Register<FailsAfterTheBaseOpened>();
            var container = builder.Build();

            var ex = Assert.Catch<Exception>(() => container.Resolve<FailsAfterTheBaseOpened>());
            var root = ex;
            while (root.InnerException != null) root = root.InnerException;
            Assert.That(root.Message, Is.EqualTo("derived [PostConstruct] failed"));
            container.Dispose();

            Assert.That(OpensInBase.Opens, Is.EqualTo(1));
            Assert.That(OpensInBase.Closes, Is.EqualTo(1));
        }
    }
}
