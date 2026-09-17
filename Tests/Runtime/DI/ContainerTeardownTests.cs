using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Strada.Core.DI;
using UnityEngine;
using UnityEngine.TestTools;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// Ownership at teardown: who releases what, exactly once, whatever else is happening.
    ///   DI-03: a singleton factory still running when the root was disposed published its
    ///          result into the dead container and nothing ever disposed it.
    ///   DI-04: one scoped Dispose that threw aborted the scope's teardown; and scoped
    ///          instances were released by registration index, not by acquisition order.
    ///   DI-05: an async factory completing after DisposeAsync cached a live result; the
    ///          root's Dispose never reached the async wrapper's cache.
    /// </summary>
    [TestFixture]
    public class ContainerTeardownTests
    {
        public sealed class Tracked : IDisposable
        {
            public int Disposed;
            public void Dispose() => Disposed++;
        }

        public sealed class Throwing : IDisposable
        {
            public void Dispose() => throw new InvalidOperationException("dispose boom");
        }

        public sealed class Dependency : IDisposable
        {
            public static List<string> Order;
            public void Dispose() => Order?.Add("dependency");
        }

        public sealed class Consumer : IDisposable
        {
            public static List<string> Order;
            public Consumer(Dependency dependency) { }
            public void Dispose() => Order?.Add("consumer");
        }

        public sealed class AsyncOnly : IAsyncDisposable
        {
            public int Disposed;
            public ValueTask DisposeAsync() { Disposed++; return default; }
        }

        // --- DI-03 ------------------------------------------------------------------------------

        [Test]
        public void RootDisposedWhileSingletonFactoryRuns_LateResultIsDisposed_AndCallerSeesDisposed()
        {
            var started = new ManualResetEventSlim();
            var proceed = new ManualResetEventSlim();
            Tracked created = null;
            var builder = new ContainerBuilder();
            builder.RegisterFactory<Tracked>(_ =>
            {
                started.Set();
                proceed.Wait(5000);
                return created = new Tracked();
            }, Lifetime.Singleton);
            var container = builder.Build();

            Exception seen = null;
            object result = null;
            var worker = new Thread(() =>
            {
                try { result = container.Resolve<Tracked>(); }
                catch (Exception e) { seen = e; }
            });
            worker.Start();
            Assert.That(started.Wait(5000), Is.True);

            container.Dispose();
            proceed.Set();
            Assert.That(worker.Join(5000), Is.True);

            Assert.That(result, Is.Null, "a container that is gone must not hand out a live object");
            Assert.That(seen, Is.InstanceOf<ObjectDisposedException>());
            Assert.That(created, Is.Not.Null);
            Assert.That(created.Disposed, Is.EqualTo(1), "the late result must be released exactly once");
        }

        [Test]
        public void RootDisposedWhileSingletonFactoryRuns_ASecondResolverDoesNotReceiveTheLateResult()
        {
            // Resolvers A and B are BOTH inside the factory when the root is disposed, and
            // both then try to publish. Neither may receive an object: each result is
            // released, and neither may pick up the other's between publish and reclaim.
            var started = new CountdownEvent(2);
            var proceed = new ManualResetEventSlim();
            var builder = new ContainerBuilder();
            builder.RegisterFactory<Tracked>(_ =>
            {
                started.Signal();
                proceed.Wait(5000);
                return new Tracked();
            }, Lifetime.Singleton);
            var container = builder.Build();

            object a = null, b = null;
            Exception ea = null, eb = null;
            var ta = new Thread(() => { try { a = container.Resolve<Tracked>(); } catch (Exception e) { ea = e; } });
            var tb = new Thread(() => { try { b = container.Resolve<Tracked>(); } catch (Exception e) { eb = e; } });
            ta.Start();
            tb.Start();
            Assert.That(started.Wait(5000), Is.True, "both resolvers must be inside the factory");
            container.Dispose();
            proceed.Set();
            Assert.That(ta.Join(5000) && tb.Join(5000), Is.True);

            Assert.That(a, Is.Null);
            Assert.That(b, Is.Null, "a resolver racing the late publish must not receive the object either");
            Assert.That(ea, Is.InstanceOf<ObjectDisposedException>());
            Assert.That(eb, Is.InstanceOf<ObjectDisposedException>());
        }

        [Test]
        public void RegisterInstance_ConcurrentFirstResolves_DoNotDisposeThePublishedInstance()
        {
            // Every racer holds the SAME object for a RegisterInstance'd service; the loser
            // of the publish race used to dispose its "duplicate", which was the instance.
            var instance = new Tracked();
            var builder = new ContainerBuilder();
            builder.RegisterInstance<Tracked>(instance);
            var container = builder.Build();

            for (int round = 0; round < 20; round++)
            {
                var gate = new ManualResetEventSlim();
                var threads = new Thread[8];
                for (int i = 0; i < threads.Length; i++)
                {
                    threads[i] = new Thread(() => { gate.Wait(5000); container.Resolve<Tracked>(); });
                    threads[i].Start();
                }
                gate.Set();
                foreach (var t in threads) Assert.That(t.Join(5000), Is.True);
                Assert.That(instance.Disposed, Is.EqualTo(round), $"round {round}: a resolve must never dispose the registered instance (only the {round} earlier root disposals count)");
                // A fresh container each round so the first-resolve race happens again.
                container.Dispose();
                Assert.That(instance.Disposed, Is.EqualTo(round + 1), "the root releases it exactly once");
                builder = new ContainerBuilder();
                builder.RegisterInstance<Tracked>(instance);
                container = builder.Build();
            }
            container.Dispose();
        }

        [Test]
        public void ScopedFactoryReturningASharedObject_ConcurrentFirstResolves_DoNotDisposeIt()
        {
            // Every racer gets the SAME object from the factory; the loser of the publish
            // race used to dispose "its" instance, which was the winner's.
            var shared = new Tracked();
            var builder = new ContainerBuilder();
            builder.RegisterFactory<Tracked>(_ => shared, Lifetime.Scoped);
            using var container = builder.Build();

            for (int round = 0; round < 20; round++)
            {
                var scope = container.CreateScope();
                var gate = new ManualResetEventSlim();
                var threads = new Thread[8];
                for (int i = 0; i < threads.Length; i++)
                {
                    threads[i] = new Thread(() => { gate.Wait(5000); scope.Resolve<Tracked>(); });
                    threads[i].Start();
                }
                gate.Set();
                foreach (var t in threads) Assert.That(t.Join(5000), Is.True);
                Assert.That(shared.Disposed, Is.EqualTo(round), $"round {round}: a losing resolve must not dispose the published object");
                scope.Dispose();
                Assert.That(shared.Disposed, Is.EqualTo(round + 1), "the scope releases it exactly once");
            }
        }

        [Test]
        public void CreateScope_OnADisposedRoot_Throws_AndTheScopeIsNotLeftAlive()
        {
            var builder = new ContainerBuilder();
            builder.Register<Tracked>(Lifetime.Scoped);
            var container = builder.Build();
            container.Dispose();

            Assert.Throws<ObjectDisposedException>(() => container.CreateScope());
        }

        // --- DI-04 ------------------------------------------------------------------------------

        [Test]
        public void ScopeDispose_OneInstanceThrows_TheOthersAreStillReleased()
        {
            var builder = new ContainerBuilder();
            builder.Register<Throwing>(Lifetime.Scoped);
            builder.Register<Tracked>(Lifetime.Scoped);
            using var container = builder.Build();
            var scope = container.CreateScope();
            scope.Resolve<Throwing>();
            var tracked = scope.Resolve<Tracked>();
            LogAssert.Expect(LogType.Exception, new Regex("dispose boom"));

            Assert.DoesNotThrow(() => scope.Dispose());

            Assert.That(tracked.Disposed, Is.EqualTo(1));
        }

        [Test]
        public void ScopeDispose_ReleasesTheDependentBeforeItsDependency()
        {
            var order = new List<string>();
            Dependency.Order = order;
            Consumer.Order = order;
            try
            {
                // Consumer is registered (and indexed) before Dependency, so a walk by
                // registration index would release the dependency first.
                var builder = new ContainerBuilder();
                builder.Register<Consumer>(Lifetime.Scoped);
                builder.Register<Dependency>(Lifetime.Scoped);
                using var container = builder.Build();
                var scope = container.CreateScope();
                scope.Resolve<Consumer>();

                scope.Dispose();

                Assert.That(order, Is.EqualTo(new[] { "consumer", "dependency" }));
            }
            finally
            {
                Dependency.Order = null;
                Consumer.Order = null;
            }
        }

        public sealed class ValueEqual : IDisposable
        {
            public int Disposed;
            public override bool Equals(object obj) => obj is ValueEqual;   // every instance "equals" every other
            public override int GetHashCode() => 1;
            public void Dispose() => Disposed++;
        }

        [Test]
        public void ScopeDispose_TracksInstancesByReference_NotByEquals()
        {
            var builder = new ContainerBuilder();
            builder.Register<ValueEqual>(Lifetime.Scoped);
            builder.RegisterFactory<Tracked>(_ => new Tracked(), Lifetime.Scoped);
            using var container = builder.Build();
            var scope = container.CreateScope();
            var v = scope.Resolve<ValueEqual>();
            var t = scope.Resolve<Tracked>();

            scope.Dispose();

            Assert.That(v.Disposed, Is.EqualTo(1));
            Assert.That(t.Disposed, Is.EqualTo(1));
        }

        public sealed class SlowInit : IAsyncInitializable
        {
            public static TaskCompletionSource<bool> Gate;
            public async ValueTask InitializeAsync(CancellationToken cancellation = default) => await Gate.Task.ConfigureAwait(false);
        }

        [Test]
        public async Task AsyncScopeWhoseRootDiedDuringPreWarm_IsBornDisposed()
        {
            SlowInit.Gate = new TaskCompletionSource<bool>();
            var builder = new ContainerBuilder();
            builder.Register<SlowInit>(Lifetime.Scoped);
            var container = builder.Build();
            var building = container.CreateAsyncScopeBuilder()
                .PreWarm<SlowInit>()
                .RegisterAsync<Tracked>((_, ct) => new ValueTask<Tracked>(new Tracked()))
                .BuildAsync().AsTask();

            container.Dispose();            // the inner scope is torn down while pre-warm waits
            SlowInit.Gate.SetResult(true);  // BuildAsync resumes and wraps a dead inner scope
            var scope = await building;

            Exception seen = null;
            try { await scope.ResolveAsync<Tracked>(); } catch (Exception e) { seen = e; }
            Assert.That(seen, Is.InstanceOf<ObjectDisposedException>(), "the wrapper must be born disposed, not subscribe to an event that already fired");
        }

        public sealed class ThrowsOnDisposeAsync : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => throw new InvalidOperationException("async dispose boom");
        }

        [Test]
        public async Task DisposeAsync_OneInstanceThrows_TheRestAndTheInnerScopeAreStillReleased()
        {
            var builder = new ContainerBuilder();
            builder.Register<Tracked>(Lifetime.Scoped);
            using var container = builder.Build();
            var scope = await container.CreateAsyncScopeBuilder()
                .RegisterAsync<ThrowsOnDisposeAsync>((_, ct) => new ValueTask<ThrowsOnDisposeAsync>(new ThrowsOnDisposeAsync()))
                .BuildAsync();
            await scope.ResolveAsync<ThrowsOnDisposeAsync>();
            var scoped = scope.Resolve<Tracked>();
            LogAssert.Expect(LogType.Exception, new Regex("async dispose boom"));

            await scope.DisposeAsync();

            Assert.That(scoped.Disposed, Is.EqualTo(1), "the inner scope must be released although an async dispose threw");
        }

        // --- DI-05 ------------------------------------------------------------------------------

        [Test]
        public async Task AsyncFactoryCompletingAfterDispose_ResultIsReleased_AndCallerSeesDisposed()
        {
            var gate = new TaskCompletionSource<bool>();
            Tracked created = null;
            using var container = new ContainerBuilder().Build();
            var scope = await container.CreateAsyncScopeBuilder()
                .RegisterAsync<Tracked>(async (_, ct) =>
                {
                    // ConfigureAwait(false): the continuation must not be posted to the Unity
                    // main thread, which this test occupies while it waits below.
                    await gate.Task.ConfigureAwait(false);
                    return created = new Tracked();
                })
                .BuildAsync();

            var resolving = scope.ResolveAsync<Tracked>().AsTask();
            await scope.DisposeAsync();
            gate.SetResult(true);

            Exception seen = null;
            try { await resolving; } catch (Exception e) { seen = e; }

            Assert.That(seen, Is.InstanceOf<ObjectDisposedException>(), "a result completed after DisposeAsync must not be handed out");
            Assert.That(created, Is.Not.Null);
            Assert.That(created.Disposed, Is.EqualTo(1));
        }

        [Test]
        public async Task RootDispose_ReachesTheAsyncScopesCachedInstances()
        {
            var container = new ContainerBuilder().Build();
            var scope = await container.CreateAsyncScopeBuilder()
                .RegisterAsync<Tracked>((_, ct) => new ValueTask<Tracked>(new Tracked()))
                .BuildAsync();
            var instance = await scope.ResolveAsync<Tracked>();

            container.Dispose();

            Assert.That(instance.Disposed, Is.EqualTo(1), "the root's teardown must reach the wrapper's cache");
            Exception seen = null;
            try { await scope.ResolveAsync<Tracked>(); } catch (Exception e) { seen = e; }
            Assert.That(seen, Is.InstanceOf<ObjectDisposedException>());
        }

        [Test]
        public async Task SyncDispose_BeginsReleaseOfAnAsyncOnlyInstance()
        {
            using var container = new ContainerBuilder().Build();
            var scope = await container.CreateAsyncScopeBuilder()
                .RegisterAsync<AsyncOnly>((_, ct) => new ValueTask<AsyncOnly>(new AsyncOnly()))
                .BuildAsync();
            var instance = await scope.ResolveAsync<AsyncOnly>();

            scope.Dispose();

            Assert.That(instance.Disposed, Is.EqualTo(1), "an IAsyncDisposable-only instance must not be skipped by the synchronous path");
        }
    }
}
