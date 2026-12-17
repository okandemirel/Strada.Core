using System;

namespace Strada.Core.Communication
{
    /// <summary>
    /// Sees every message that passes through an <see cref="EventBus"/>: events published,
    /// signals sent, queries answered, on the synchronous and asynchronous paths alike. The
    /// bus calls this after the dispatch, with the payload boxed — the boxing happens only
    /// while an observer is attached, so a bus without one pays a single null check per
    /// message. A synchronous dispatch calls it on the dispatching thread. SendAsync and
    /// QueryAsync call it where the handler's await resumes, which without a
    /// SynchronizationContext is a thread-pool thread, so an implementation must be
    /// thread-safe.
    ///
    /// This is what the editor's Bus Debugger attaches; its Log button used to set a flag and
    /// wait for records that nothing produced, because no path in the runtime reported a
    /// message to it (EDX-04).
    /// </summary>
    public interface IMessageObserver
    {
        void OnEvent(Type eventType, object payload, int subscriberCount);
        void OnSignal(Type signalType, object payload, bool handled);
        void OnQuery(Type queryType, object payload, double milliseconds, bool handled);
    }
}
