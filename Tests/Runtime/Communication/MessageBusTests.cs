using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.Commands;
using Strada.Core.Communication;

namespace Strada.Core.Tests.Tests.Runtime.Communication
{
    [TestFixture]
    public class MessageBusTests
    {
        private EventBus _bus;

        [SetUp]
        public void SetUp()
        {
            _bus = new EventBus();
        }

        [TearDown]
        public void TearDown()
        {
            _bus?.Dispose();
        }

        [Test]
        public void Send_WithRegisteredHandler_ExecutesHandler()
        {
            var command = new TestSignal { Value = 42 };
            int receivedValue = 0;

            _bus.RegisterSignalHandler<TestSignal>(cmd => receivedValue = cmd.Value);
            _bus.Send(command);

            Assert.AreEqual(42, receivedValue);
        }

        [Test]
        public void Send_ByRef_ExecutesHandler()
        {
            var command = new TestSignal { Value = 100 };
            int receivedValue = 0;

            _bus.RegisterSignalHandler<TestSignal>(cmd => receivedValue = cmd.Value);
            _bus.Send(ref command);

            Assert.AreEqual(100, receivedValue);
        }

        [Test]
        public void Send_WithoutHandler_ThrowsException()
        {
            var command = new UnhandledCommand();

            Assert.Throws<InvalidOperationException>(() => _bus.Send(command));
        }

        [Test]
        public void Send_WithInterfaceHandler_ExecutesHandler()
        {
            var handler = new TestCommandHandler();
            var command = new TestSignal { Value = 55 };

            _bus.RegisterSignalHandler<TestSignal>(handler);
            _bus.Send(command);

            Assert.AreEqual(55, handler.LastValue);
        }

        [Test]
        public void RegisterCommandHandler_OverwritesPreviousHandler()
        {
            int handler1Called = 0;
            int handler2Called = 0;

            _bus.RegisterSignalHandler<TestSignal>(_ => handler1Called++);
            _bus.RegisterSignalHandler<TestSignal>(_ => handler2Called++);

            _bus.Send(new TestSignal());

            Assert.AreEqual(0, handler1Called);
            Assert.AreEqual(1, handler2Called);
        }

        [Test]
        public void Query_WithRegisteredHandler_ReturnsResult()
        {
            var query = new GetValueQuery { Multiplier = 5 };

            _bus.RegisterQueryHandler<GetValueQuery, int>(new GetValueQueryHandler());

            var result = _bus.Query<GetValueQuery, int>(query);

            Assert.AreEqual(50, result);
        }

        [Test]
        public void Query_ByRef_ReturnsResult()
        {
            var query = new GetValueQuery { Multiplier = 3 };

            _bus.RegisterQueryHandler<GetValueQuery, int>(new GetValueQueryHandler());

            var result = _bus.Query<GetValueQuery, int>(ref query);

            Assert.AreEqual(30, result);
        }

        [Test]
        public void Query_WithDelegateHandler_ReturnsResult()
        {
            _bus.RegisterQueryHandler<GetValueQuery, int>(q => q.Multiplier * 20);

            var result = _bus.Query<GetValueQuery, int>(new GetValueQuery { Multiplier = 2 });

            Assert.AreEqual(40, result);
        }

        [Test]
        public void Query_WithoutHandler_ThrowsException()
        {
            var query = new UnhandledQuery();

            Assert.Throws<InvalidOperationException>(() => _bus.Query<UnhandledQuery, int>(query));
        }

        [Test]
        public void Query_StringResult_ReturnsCorrectType()
        {
            _bus.RegisterQueryHandler<GetNameQuery, string>(q => $"Name_{q.Id}");

            var result = _bus.Query<GetNameQuery, string>(new GetNameQuery { Id = 42 });

            Assert.AreEqual("Name_42", result);
        }

        [Test]
        public void Publish_WithSubscriber_NotifiesSubscriber()
        {
            var evt = new TestEvent { Message = "Hello" };
            string receivedMessage = null;

            _bus.Subscribe<TestEvent>(e => receivedMessage = e.Message);
            _bus.Publish(evt);

            Assert.AreEqual("Hello", receivedMessage);
        }

        [Test]
        public void Publish_ByRef_NotifiesSubscriber()
        {
            var evt = new TestEvent { Message = "World" };
            string receivedMessage = null;

            _bus.Subscribe<TestEvent>(e => receivedMessage = e.Message);
            _bus.Publish(ref evt);

            Assert.AreEqual("World", receivedMessage);
        }

        [Test]
        public void Publish_WithMultipleSubscribers_NotifiesAll()
        {
            var evt = new TestEvent { Message = "Multi" };
            var receivedMessages = new List<string>();

            _bus.Subscribe<TestEvent>(e => receivedMessages.Add(e.Message + "_1"));
            _bus.Subscribe<TestEvent>(e => receivedMessages.Add(e.Message + "_2"));
            _bus.Subscribe<TestEvent>(e => receivedMessages.Add(e.Message + "_3"));

            _bus.Publish(evt);

            Assert.AreEqual(3, receivedMessages.Count);
            Assert.Contains("Multi_1", receivedMessages);
            Assert.Contains("Multi_2", receivedMessages);
            Assert.Contains("Multi_3", receivedMessages);
        }

        [Test]
        public void Publish_WithNoSubscribers_DoesNotThrow()
        {
            var evt = new TestEvent { Message = "NoOne" };

            Assert.DoesNotThrow(() => _bus.Publish(evt));
        }

        [Test]
        public void GetSubscriberCount_ReturnsCorrectCount()
        {
            Assert.AreEqual(0, _bus.GetSubscriberCount<TestEvent>());

            _bus.Subscribe<TestEvent>(_ => { });
            Assert.AreEqual(1, _bus.GetSubscriberCount<TestEvent>());

            _bus.Subscribe<TestEvent>(_ => { });
            Assert.AreEqual(2, _bus.GetSubscriberCount<TestEvent>());
        }

        [Test]
        public void Clear_RemovesAllCommandHandlers()
        {
            _bus.RegisterSignalHandler<TestSignal>(_ => { });
            _bus.Clear();

            Assert.Throws<InvalidOperationException>(() => _bus.Send(new TestSignal()));
        }

        [Test]
        public void Clear_RemovesAllQueryHandlers()
        {
            _bus.RegisterQueryHandler<GetValueQuery, int>(q => q.Multiplier);
            _bus.Clear();

            Assert.Throws<InvalidOperationException>(() => _bus.Query<GetValueQuery, int>(new GetValueQuery()));
        }

        [Test]
        public void Clear_RemovesAllEventSubscribers()
        {
            int callCount = 0;
            _bus.Subscribe<TestEvent>(_ => callCount++);

            _bus.Clear();
            _bus.Publish(new TestEvent());

            Assert.AreEqual(0, callCount);
            Assert.AreEqual(0, _bus.GetSubscriberCount<TestEvent>());
        }

        [Test]
        public void Dispose_ClearsAllHandlers()
        {
            int delivered = 0;
            _bus.RegisterSignalHandler<TestSignal>(_ => { });
            _bus.Subscribe<TestEvent>(_ => delivered++);

            _bus.Dispose();

            // M09-69: the generic queries answer 0/false for any disposed bus, so they cannot
            // tell whether Dispose emptied the slots. The Type-based ones read the slots alone,
            // and Publish's fast path delivers to whatever channel is still there.
            Assert.IsFalse(_bus.HasSignalHandler(typeof(TestSignal)), "the signal handler must be released");
            Assert.AreEqual(0, _bus.GetSubscriberCount(typeof(TestEvent)), "the event channel must be emptied");
            Assert.Throws<ObjectDisposedException>(() => _bus.Publish(new TestEvent()));
            Assert.AreEqual(0, delivered, "a disposed bus must not deliver to the handlers it held");
        }

        [Test]
        public void Dispose_CalledMultipleTimes_DoesNotThrow()
        {
            Assert.DoesNotThrow(() =>
            {
                _bus.Dispose();
                _bus.Dispose();
                _bus.Dispose();
            });
        }

        [Test]
        public void Commands_AreSeparatedByType()
        {
            int command1Count = 0;
            int command2Count = 0;

            _bus.RegisterSignalHandler<TestSignal>(_ => command1Count++);
            _bus.RegisterSignalHandler<AnotherCommand>(_ => command2Count++);

            _bus.Send(new TestSignal());

            Assert.AreEqual(1, command1Count);
            Assert.AreEqual(0, command2Count);
        }

        [Test]
        public void Events_AreSeparatedByType()
        {
            int event1Count = 0;
            int event2Count = 0;

            _bus.Subscribe<TestEvent>(_ => event1Count++);
            _bus.Subscribe<AnotherEvent>(_ => event2Count++);

            _bus.Publish(new TestEvent());

            Assert.AreEqual(1, event1Count);
            Assert.AreEqual(0, event2Count);
        }

        [Test]
        public void Queries_AreSeparatedByType()
        {
            _bus.RegisterQueryHandler<GetValueQuery, int>(_ => 100);
            _bus.RegisterQueryHandler<GetNameQuery, string>(_ => "test");

            var intResult = _bus.Query<GetValueQuery, int>(new GetValueQuery());
            var stringResult = _bus.Query<GetNameQuery, string>(new GetNameQuery());

            Assert.AreEqual(100, intResult);
            Assert.AreEqual("test", stringResult);
        }

        [Test]
        public void Subscribe_ManyHandlers_AllReceiveEvents()
        {
            const int handlerCount = 100;
            int totalCalls = 0;

            for (int i = 0; i < handlerCount; i++)
            {
                _bus.Subscribe<TestEvent>(_ => totalCalls++);
            }

            _bus.Publish(new TestEvent());

            Assert.AreEqual(handlerCount, totalCalls);
            Assert.AreEqual(handlerCount, _bus.GetSubscriberCount<TestEvent>());
        }

        [Test]
        public void RegisterManyCommandTypes_AllWork()
        {
            // M09-69: this registered one type while it claimed a hundred. Ten tags squared
            // give a hundred distinct closed types, written out so IL2CPP sees every one.
            const int typeCount = 100;
            var results = new int[typeCount];

            RegisterRow<T0>(0, results); RegisterRow<T1>(1, results); RegisterRow<T2>(2, results); RegisterRow<T3>(3, results); RegisterRow<T4>(4, results);
            RegisterRow<T5>(5, results); RegisterRow<T6>(6, results); RegisterRow<T7>(7, results); RegisterRow<T8>(8, results); RegisterRow<T9>(9, results);

            SendRow<T0>(0); SendRow<T1>(1); SendRow<T2>(2); SendRow<T3>(3); SendRow<T4>(4);
            SendRow<T5>(5); SendRow<T6>(6); SendRow<T7>(7); SendRow<T8>(8); SendRow<T9>(9);

            for (int i = 0; i < typeCount; i++)
                Assert.AreEqual(1000 + i, results[i], $"signal type #{i} reached the wrong handler or none");
        }

        private struct ManySignal<TRow, TColumn> { public int Value; }
        private struct T0 { } private struct T1 { } private struct T2 { } private struct T3 { } private struct T4 { }
        private struct T5 { } private struct T6 { } private struct T7 { } private struct T8 { } private struct T9 { }

        private void RegisterRow<TRow>(int row, int[] results)
        {
            RegisterOne<TRow, T0>(row * 10 + 0, results); RegisterOne<TRow, T1>(row * 10 + 1, results);
            RegisterOne<TRow, T2>(row * 10 + 2, results); RegisterOne<TRow, T3>(row * 10 + 3, results);
            RegisterOne<TRow, T4>(row * 10 + 4, results); RegisterOne<TRow, T5>(row * 10 + 5, results);
            RegisterOne<TRow, T6>(row * 10 + 6, results); RegisterOne<TRow, T7>(row * 10 + 7, results);
            RegisterOne<TRow, T8>(row * 10 + 8, results); RegisterOne<TRow, T9>(row * 10 + 9, results);
        }

        private void RegisterOne<TRow, TColumn>(int slot, int[] results) =>
            _bus.RegisterSignalHandler<ManySignal<TRow, TColumn>>(s => results[slot] = s.Value);

        private void SendRow<TRow>(int row)
        {
            SendOne<TRow, T0>(row * 10 + 0); SendOne<TRow, T1>(row * 10 + 1); SendOne<TRow, T2>(row * 10 + 2);
            SendOne<TRow, T3>(row * 10 + 3); SendOne<TRow, T4>(row * 10 + 4); SendOne<TRow, T5>(row * 10 + 5);
            SendOne<TRow, T6>(row * 10 + 6); SendOne<TRow, T7>(row * 10 + 7); SendOne<TRow, T8>(row * 10 + 8);
            SendOne<TRow, T9>(row * 10 + 9);
        }

        private void SendOne<TRow, TColumn>(int slot) => _bus.Send(new ManySignal<TRow, TColumn> { Value = 1000 + slot });

        private struct TestSignal
        {
            public int Value;
        }

        private struct AnotherCommand
        {
            public string Data;
        }

        private struct UnhandledCommand { }

        private struct TestEvent
        {
            public string Message;
        }

        private struct AnotherEvent
        {
            public int Code;
        }

        private struct GetValueQuery : IQuery<int>
        {
            public int Multiplier;
        }

        private struct GetNameQuery : IQuery<string>
        {
            public int Id;
        }

        private struct UnhandledQuery : IQuery<int> { }

        private class TestCommandHandler : ISignalHandler<TestSignal>
        {
            public int LastValue;

            public void Handle(TestSignal signal)
            {
                LastValue = signal.Value;
            }
        }

        private class GetValueQueryHandler : IQueryHandler<GetValueQuery, int>
        {
            public int Handle(ref GetValueQuery query)
            {
                return 10 * query.Multiplier;
            }
        }
    }
}
