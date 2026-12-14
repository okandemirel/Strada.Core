using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Strada.Core.Communication;

namespace Strada.Core.Tests.Tests.Runtime.Communication
{
    /// <summary>
    /// M03-10: a single-slot token (signal, query, async signal, async query) cleared its slot
    /// whenever the slot still held the same handler instance. After a Clear, or h -> h2 -> h,
    /// a stale token removed the later registration of that same handler, and the next Send
    /// threw "No signal handler registered". The docs promise the earlier token is inert.
    /// </summary>
    [TestFixture]
    public class EventBusSlotTokenTests
    {
        private struct Go { }
        private struct Ask : IQuery<int> { }
        private struct GoAsync { }
        private struct AskAsync : IAsyncQuery<int> { }

        private sealed class Answer : IQueryHandler<Ask, int>
        {
            public int Handle(ref Ask query) => 42;
        }

        [Test]
        public void SignalToken_FromBeforeClear_LeavesTheReRegistrationInPlace()
        {
            using var bus = new EventBus();
            int calls = 0;
            Action<Go> handler = _ => calls++;

            var stale = bus.RegisterSignalHandler(handler);
            bus.Clear();
            var current = bus.RegisterSignalHandler(handler);
            stale.Dispose();

            Assert.That(bus.HasSignalHandler<Go>(), Is.True);
            bus.Send(new Go());
            Assert.That(calls, Is.EqualTo(1));

            // The stale dispose must not have taken the slot's ownership either.
            current.Dispose();
            Assert.That(bus.HasSignalHandler<Go>(), Is.False, "the current token no longer owns its registration");
        }

        [Test]
        public void SignalToken_AfterAReplacementAndBack_IsInert()
        {
            using var bus = new EventBus();
            string ran = null;
            Action<Go> h = _ => ran = "h";
            Action<Go> h2 = _ => ran = "h2";

            var first = bus.RegisterSignalHandler(h);
            var second = bus.RegisterSignalHandler(h2);
            var third = bus.RegisterSignalHandler(h);

            first.Dispose();
            second.Dispose();

            Assert.That(bus.HasSignalHandler<Go>(), Is.True, "a stale token removed the third registration");
            bus.Send(new Go());
            Assert.That(ran, Is.EqualTo("h"));

            third.Dispose();
            Assert.That(bus.HasSignalHandler<Go>(), Is.False, "the third token no longer owns its registration");
        }

        [Test]
        public void SignalToken_StillRemovesItsOwnRegistration()
        {
            using var bus = new EventBus();
            var token = bus.RegisterSignalHandler<Go>(_ => { });
            token.Dispose();
            Assert.That(bus.HasSignalHandler<Go>(), Is.False);
        }

        [Test]
        public void QueryToken_FromBeforeClear_LeavesTheReRegistrationInPlace()
        {
            using var bus = new EventBus();
            var handler = new Answer();

            var stale = bus.RegisterQueryHandler(handler);
            bus.Clear();
            var current = bus.RegisterQueryHandler(handler);
            stale.Dispose();

            Assert.That(bus.Query<Ask, int>(new Ask()), Is.EqualTo(42));

            current.Dispose();
            Assert.Throws<InvalidOperationException>(() => bus.Query<Ask, int>(new Ask()),
                "the current token no longer owns its registration");
        }

        [Test]
        public void AsyncSignalToken_FromBeforeClear_LeavesTheReRegistrationInPlace()
        {
            using var bus = new EventBus();
            int calls = 0;
            Func<GoAsync, CancellationToken, ValueTask> handler = (_, _) => { calls++; return default; };

            var stale = bus.RegisterAsyncSignalHandler(handler);
            bus.Clear();
            var current = bus.RegisterAsyncSignalHandler(handler);
            stale.Dispose();

            var pending = bus.SendAsync(new GoAsync());
            Assert.That(pending.IsCompletedSuccessfully, Is.True);
            Assert.That(calls, Is.EqualTo(1));

            current.Dispose();
            Assert.That(NoLongerDispatches(() => bus.SendAsync(new GoAsync()).AsTask()), Is.True,
                "the current token no longer owns its registration");
            Assert.That(calls, Is.EqualTo(1));
        }

        [Test]
        public void AsyncQueryToken_FromBeforeClear_LeavesTheReRegistrationInPlace()
        {
            using var bus = new EventBus();
            Func<AskAsync, CancellationToken, ValueTask<int>> handler = (_, _) => new ValueTask<int>(7);

            var stale = bus.RegisterAsyncQueryHandler(handler);
            bus.Clear();
            var current = bus.RegisterAsyncQueryHandler(handler);
            stale.Dispose();

            var pending = bus.QueryAsync<AskAsync, int>(new AskAsync());
            Assert.That(pending.IsCompletedSuccessfully, Is.True);
            Assert.That(pending.Result, Is.EqualTo(7));

            current.Dispose();
            Assert.That(NoLongerDispatches(() => bus.QueryAsync<AskAsync, int>(new AskAsync()).AsTask()), Is.True,
                "the current token no longer owns its registration");
        }

        // A send to an empty slot either throws or returns a faulted task; both mean nothing ran.
        private static bool NoLongerDispatches(Func<Task> send)
        {
            try { return send().IsFaulted; }
            catch (InvalidOperationException) { return true; }
        }
    }
}
