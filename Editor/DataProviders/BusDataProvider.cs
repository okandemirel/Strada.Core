using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Strada.Core.Communication;
using Strada.Core.ECS.World;
using Strada.Core.Editor.DataProviders.Models;
using UnityEngine;

namespace Strada.Core.Editor.DataProviders
{
    /// <summary>
    /// Provides access to MessageBus message data for editor tools.
    /// Hooks into MessageBus for message interception and logging.
    /// </summary>
    public class BusDataProvider : EditorDataProviderBase<BusSnapshot>, IBusDataProvider
    {
        private static BusDataProvider _instance;
        private readonly List<MessageLogEntry> _logEntries = new List<MessageLogEntry>();
        private readonly object _logLock = new object();
        private bool _isLogging;
        private const int MaxLogEntries = 1000;

        /// <summary>
        /// Gets the singleton instance of the BusDataProvider.
        /// </summary>
        public static BusDataProvider Instance => _instance ??= new BusDataProvider();

        private BusDataProvider()
        {
            _observer = new Observer(this);
        }

        /// <summary>
        /// Gets whether the MessageBus is available.
        /// </summary>
        public override bool IsAvailable
        {
            get
            {
                if (!Application.isPlaying) return false;
                return World.Current?.EventBus != null;
            }
        }

        /// <summary>
        /// Gets whether message logging is currently active.
        /// </summary>
        public bool IsLogging => _isLogging;

        // The bus this provider watches while logging, and the observer it attached to it.
        private EventBus _observedBus;
        private readonly Observer _observer;

        /// <summary>
        /// Starts logging: attaches this provider to the ambient World's EventBus as its
        /// message observer. StartLogging used to set a flag and wait for records that no
        /// runtime path ever produced (EDX-04).
        /// </summary>
        public void StartLogging()
        {
            if (_isLogging) return;
            _isLogging = true;
            _followAmbient = true;
            AttachCore(World.Current?.EventBus);
        }

        // True while logging follows the ambient World's bus; an explicit AttachTo pins it.
        private bool _followAmbient;

        /// <summary>
        /// Stops logging and detaches from the bus.
        /// </summary>
        public void StopLogging()
        {
            _isLogging = false;
            Detach();
        }

        /// <summary>
        /// Attaches this provider's observer to <paramref name="bus"/> (replacing any bus it
        /// watched before). Public so a test can hand it a bus directly.
        /// </summary>
        public void AttachTo(EventBus bus)
        {
            _followAmbient = false;
            AttachCore(bus);
        }

        private void AttachCore(EventBus bus)
        {
            Detach();
            if (bus == null) return;
            _observedBus = bus;
            bus.Observer = _observer;
        }

        /// <summary>
        /// Called on each editor poll with the ambient World's bus. StartLogging attached once
        /// to the bus World.Current had then; a World created or replaced afterwards was never
        /// watched (M10-74). An explicit <see cref="AttachTo"/> is left in place.
        /// </summary>
        internal void FollowAmbientBus(EventBus ambient)
        {
            if (!_isLogging || !_followAmbient || ambient == null || ReferenceEquals(ambient, _observedBus))
                return;
            AttachCore(ambient);
        }

        private void Detach()
        {
            if (_observedBus == null) return;
            if (ReferenceEquals(_observedBus.Observer, _observer))
                _observedBus.Observer = null;
            _observedBus = null;
        }

        private sealed class Observer : IMessageObserver
        {
            private readonly BusDataProvider _owner;
            public Observer(BusDataProvider owner) => _owner = owner;

            public void OnEvent(Type eventType, object payload, int subscriberCount) =>
                _owner.LogMessage(new MessageLogEntry
                {
                    Timestamp = DateTime.Now,
                    Kind = MessageKind.Event,
                    MessageType = eventType,
                    Payload = payload,
                    SubscriberCount = subscriberCount,
                    HasHandler = subscriberCount > 0
                });

            public void OnSignal(Type signalType, object payload, bool handled) =>
                _owner.LogMessage(new MessageLogEntry
                {
                    Timestamp = DateTime.Now,
                    Kind = MessageKind.Command,
                    MessageType = signalType,
                    Payload = payload,
                    HasHandler = handled
                });

            public void OnQuery(Type queryType, object payload, double milliseconds, bool handled) =>
                _owner.LogMessage(new MessageLogEntry
                {
                    Timestamp = DateTime.Now,
                    Kind = MessageKind.Query,
                    MessageType = queryType,
                    Payload = payload,
                    HasHandler = handled,
                    ProcessingTimeMs = milliseconds
                });
        }

        /// <summary>
        /// Clears all logged messages.
        /// </summary>
        public void ClearLog()
        {
            lock (_logLock)
            {
                _logEntries.Clear();
            }
            RaiseDataChanged();
        }

        /// <summary>
        /// How many messages the log holds, without copying them: the Dashboard's status
        /// bar reads this on every repaint.
        /// </summary>
        public int LogEntryCount
        {
            get { lock (_logLock) return _logEntries.Count; }
        }

        /// <summary>
        /// Gets log entries matching the specified filter.
        /// </summary>
        public IReadOnlyList<MessageLogEntry> GetLogEntries(MessageFilter filter = null)
        {
            lock (_logLock)
            {
                var results = new List<MessageLogEntry>();
                CollectFilteredEntries(results, filter);
                return results;
            }
        }

        /// <summary>
        /// Populates the provided list with log entries matching the filter, avoiding new allocations.
        /// </summary>
        public void GetLogEntriesNonAlloc(List<MessageLogEntry> results, MessageFilter filter = null)
        {
            lock (_logLock)
            {
                results.Clear();
                CollectFilteredEntries(results, filter);
            }
        }

        private void CollectFilteredEntries(List<MessageLogEntry> results, MessageFilter filter)
        {
            if (filter == null)
            {
                results.AddRange(_logEntries);
                return;
            }

            var filtered = _logEntries.AsEnumerable();

            if (filter.Kind.HasValue)
                filtered = filtered.Where(e => e.Kind == filter.Kind.Value);

            if (!string.IsNullOrEmpty(filter.TypePattern))
            {
                filtered = filtered.Where(e =>
                    MatchesTypePattern(e.MessageType?.Name, filter.TypePattern));
            }

            if (filter.StartTime.HasValue)
                filtered = filtered.Where(e => e.Timestamp >= filter.StartTime.Value);

            if (filter.EndTime.HasValue)
                filtered = filtered.Where(e => e.Timestamp <= filter.EndTime.Value);

            foreach (var entry in filtered.Take(filter.MaxResults))
            {
                results.Add(entry);
            }
        }

        /// <summary>
        /// Checks if a message type name matches the filter pattern.
        /// Supports wildcards (* for any characters, ? for single character) and partial matches.
        /// </summary>
        /// <param name="typeName">The type name to check.</param>
        /// <param name="pattern">The filter pattern.</param>
        /// <returns>True if the type matches the pattern.</returns>
        public static bool MatchesTypePattern(string typeName, string pattern)
        {
            if (string.IsNullOrEmpty(pattern)) return true;
            if (string.IsNullOrEmpty(typeName)) return false;

            if (pattern.Contains("*") || pattern.Contains("?"))
            {
                try
                {
                    var regexPattern = "^" + Regex.Escape(pattern)
                        .Replace("\\*", ".*")
                        .Replace("\\?", ".") + "$";
                    return Regex.IsMatch(typeName, regexPattern, RegexOptions.IgnoreCase,
                        TimeSpan.FromMilliseconds(100));
                }
                catch
                {
                    return typeName.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }

            return typeName.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Gets the subscriber count for a specific event type.
        /// </summary>
        public int GetSubscriberCount(Type messageType)
        {
            if (!IsAvailable) return 0;

            try
            {
                // The bus's Type overload. GetMethod("GetSubscriberCount") matched two
                // overloads, threw AmbiguousMatchException, and this always returned 0.
                return World.Current.EventBus.GetSubscriberCount(messageType);
            }
            catch { }

            return 0;
        }

        /// <summary>
        /// Logs a message entry. Called by message interceptors.
        /// </summary>
        public void LogMessage(MessageLogEntry entry)
        {
            if (!_isLogging) return;

            lock (_logLock)
            {
                _logEntries.Add(entry);

                if (_logEntries.Count > MaxLogEntries)
                {
                    var excess = _logEntries.Count - MaxLogEntries;
                    _logEntries.RemoveRange(0, excess);
                }
            }

            RaiseDataChanged();
        }

        /// <summary>
        /// Logs an event publication.
        /// </summary>
        public void LogEvent<T>(T evt, int subscriberCount) where T : struct
        {
            LogMessage(new MessageLogEntry
            {
                Timestamp = DateTime.Now,
                Kind = MessageKind.Event,
                MessageType = typeof(T),
                Payload = evt,
                SubscriberCount = subscriberCount,
                HasHandler = subscriberCount > 0
            });
        }

        /// <summary>
        /// Logs a command send.
        /// </summary>
        public void LogCommand<T>(T command, bool hasHandler) where T : struct
        {
            LogMessage(new MessageLogEntry
            {
                Timestamp = DateTime.Now,
                Kind = MessageKind.Command,
                MessageType = typeof(T),
                Payload = command,
                HasHandler = hasHandler
            });
        }

        /// <summary>
        /// Logs a query execution.
        /// </summary>
        public void LogQuery<TQuery, TResult>(TQuery query, double processingTimeMs)
            where TQuery : struct
        {
            LogMessage(new MessageLogEntry
            {
                Timestamp = DateTime.Now,
                Kind = MessageKind.Query,
                MessageType = typeof(TQuery),
                Payload = query,
                HasHandler = true,
                ProcessingTimeMs = processingTimeMs
            });
        }

        /// <summary>
        /// Checks if a command type has a registered handler.
        /// </summary>
        public bool HasCommandHandler(Type commandType)
        {
            if (!IsAvailable || commandType == null) return false;
            // Typed diagnostic on the bus itself: the fields this used to reflect on
            // (_commandHandlers, _maxCommandId) never existed on EventBus.
            return World.Current.EventBus.HasSignalHandler(commandType);
        }

        protected override BusSnapshot FetchData()
        {
            FollowAmbientBus(World.Current?.EventBus);

            var snapshot = new BusSnapshot
            {
                Timestamp = DateTime.Now,
                IsLogging = _isLogging,
                SubscriberCounts = new Dictionary<Type, int>()
            };

            lock (_logLock)
            {
                snapshot.TotalMessageCount = _logEntries.Count;
                snapshot.LogEntries = _logEntries.ToList();
            }

            return snapshot;
        }

        protected override void OnPlayModeStateChanged(UnityEditor.PlayModeStateChange state)
        {
            base.OnPlayModeStateChanged(state);

            if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode)
            {
                lock (_logLock)
                {
                    _logEntries.Clear();
                }
                _isLogging = false;
                Detach();
            }
        }

        public struct SubscriberInfo
        {
            public object Target;
            public MethodInfo Method;
        }

        public List<SubscriberInfo> GetSubscriberDetails(Type eventType)
        {
            var results = new List<SubscriberInfo>();
            if (!IsAvailable || eventType == null) return results;
            // The bus copies its current subscriber delegates; the channel fields this used to
            // reflect on (_handlers, _count) were never the real ones.
            var delegates = new List<Delegate>();
            World.Current.EventBus.GetSubscribers(eventType, delegates);
            foreach (var d in delegates)
                results.Add(new SubscriberInfo { Target = d.Target, Method = d.Method });
            return results;
        }
    }

    /// <summary>
    /// Extended interface for bus data provider.
    /// </summary>
    public interface IBusDataProvider : IEditorDataProvider<BusSnapshot>
    {
        void StartLogging();
        void StopLogging();
        IReadOnlyList<MessageLogEntry> GetLogEntries(MessageFilter filter);
        void GetLogEntriesNonAlloc(List<MessageLogEntry> results, MessageFilter filter);
        int GetSubscriberCount(Type messageType);
        List<BusDataProvider.SubscriberInfo> GetSubscriberDetails(Type eventType);
    }
}
