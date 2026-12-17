using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Strada.Core.DI;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// M10-15: an async scope released the instances its async factories built in registration
    /// order, so a connection registered first was closed before a later component that flushes
    /// through it on dispose. README promises LIFO: dependents before their dependencies. Each
    /// teardown path (Dispose, DisposeAsync, and the root container's Dispose) must release them
    /// in the reverse of the order they were acquired.
    /// </summary>
    [TestFixture]
    public sealed class AsyncScopeDisposalOrderTests
    {
        private static readonly List<string> Released = new List<string>();

        private sealed class Connection : IDisposable
        {
            public void Dispose() => Released.Add("connection");
        }

        private sealed class Flusher : IDisposable, IAsyncDisposable
        {
            public void Dispose() => Released.Add("flusher");
            public ValueTask DisposeAsync() { Released.Add("flusher"); return default; }
        }

        [SetUp]
        public void SetUp() => Released.Clear();

        private static async Task<(IContainer, AsyncContainerScope)> AcquireConnectionThenFlusher(bool registerFlusherFirst)
        {
            var container = new ContainerBuilder().Build();
            var builder = container.CreateAsyncScopeBuilder();
            if (registerFlusherFirst)
                builder.RegisterAsync<Flusher>((c, ct) => new ValueTask<Flusher>(new Flusher()));
            builder.RegisterAsync<Connection>((c, ct) => new ValueTask<Connection>(new Connection()));
            if (!registerFlusherFirst)
                builder.RegisterAsync<Flusher>((c, ct) => new ValueTask<Flusher>(new Flusher()));

            var scope = await builder.BuildAsync();
            // The flusher is acquired after the connection it writes through.
            await scope.ResolveAsync<Connection>();
            await scope.ResolveAsync<Flusher>();
            return (container, scope);
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task Dispose_ReleasesInReverseAcquisitionOrder(bool registerFlusherFirst)
        {
            var (container, scope) = await AcquireConnectionThenFlusher(registerFlusherFirst);
            scope.Dispose();
            Assert.That(Released, Is.EqualTo(new[] { "flusher", "connection" }));
            container.Dispose();
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task DisposeAsync_ReleasesInReverseAcquisitionOrder(bool registerFlusherFirst)
        {
            var (container, scope) = await AcquireConnectionThenFlusher(registerFlusherFirst);
            await scope.DisposeAsync();
            Assert.That(Released, Is.EqualTo(new[] { "flusher", "connection" }));
            container.Dispose();
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task RootContainerDispose_ReleasesInReverseAcquisitionOrder(bool registerFlusherFirst)
        {
            var (container, _) = await AcquireConnectionThenFlusher(registerFlusherFirst);
            container.Dispose();
            Assert.That(Released, Is.EqualTo(new[] { "flusher", "connection" }));
        }

        // Review round 1, item 6: a factory that returned null took an acquisition slot, so
        // retrying it overran the order array and the retried instance was never released.
        [Test]
        public async Task AFactoryThatReturnedNull_ThenAnInstance_HasThatInstanceReleased()
        {
            var container = new ContainerBuilder().Build();
            var builder = container.CreateAsyncScopeBuilder();
            int calls = 0;
            builder.RegisterAsync<Connection>((c, ct) => new ValueTask<Connection>(++calls == 1 ? null : new Connection()));
            var scope = await builder.BuildAsync();

            Assert.That(await scope.ResolveAsync<Connection>(), Is.Null);
            Assert.That(await scope.ResolveAsync<Connection>(), Is.Not.Null);
            scope.Dispose();

            Assert.That(Released, Is.EqualTo(new[] { "connection" }));
            container.Dispose();
        }
    }
}
