using System;
using Strada.Core.Sync;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace Strada.Core.Core
{
    public static class PlayerLoop
    {
        private struct StradaInitialization { }
        private struct StradaUpdate { }
        private struct StradaLateUpdate { }
        private struct StradaFixedUpdate { }

        // Copy-on-write, as in EventBus: registration swaps in a new array and a dispatch walks
        // the array it read at the start. Dispatching a live List skipped the callback after
        // any that unregistered itself (B moved to A's index and the loop went on to C), so
        // PatternManager could miss a frame, and a callback added mid-dispatch ran that same
        // frame (M01-10). A frame allocates nothing; only Register/Unregister do.
        private static Action<float>[] _updateCallbacks = Array.Empty<Action<float>>();
        private static Action<float>[] _lateUpdateCallbacks = Array.Empty<Action<float>>();
        private static Action<float>[] _fixedUpdateCallbacks = Array.Empty<Action<float>>();
        private static Action[] _initCallbacks = Array.Empty<Action>();

        private static bool _initialized;
        private static bool _disposed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStaticState()
        {
            _updateCallbacks = Array.Empty<Action<float>>();
            _lateUpdateCallbacks = Array.Empty<Action<float>>();
            _fixedUpdateCallbacks = Array.Empty<Action<float>>();
            _initCallbacks = Array.Empty<Action>();
            _initialized = false;
            _disposed = false;
        }

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;
            _disposed = false;

            var loop = UnityEngine.LowLevel.PlayerLoop.GetCurrentPlayerLoop();
            InsertStradaSystems(ref loop);
            UnityEngine.LowLevel.PlayerLoop.SetPlayerLoop(loop);
        }

        public static void Shutdown()
        {
            if (_disposed) return;
            _disposed = true;
            _initialized = false;

            // The callback arrays are NOT cleared here. They are shared with registrants
            // (ECSAdapter, PatternManager, user code) who remove themselves via the
            // Unregister* methods; clearing them on shutdown silently and permanently
            // unhooked every one of them.

            // Remove only the systems Strada inserted, instead of resetting Unity's entire
            // player loop to default — that reset also discarded every insertion made by
            // other packages and by user code.
            var loop = UnityEngine.LowLevel.PlayerLoop.GetCurrentPlayerLoop();
            RemoveStradaSystems(ref loop);
            UnityEngine.LowLevel.PlayerLoop.SetPlayerLoop(loop);
        }

        private static void RemoveStradaSystems(ref PlayerLoopSystem loop)
        {
            var subSystems = loop.subSystemList;
            if (subSystems == null) return;

            for (int i = 0; i < subSystems.Length; i++)
            {
                var children = subSystems[i].subSystemList;
                if (children == null) continue;

                int removed = 0;
                for (int c = 0; c < children.Length; c++)
                {
                    if (IsStradaSystem(children[c].type)) removed++;
                }

                if (removed == 0) continue;

                var trimmed = new PlayerLoopSystem[children.Length - removed];
                int w = 0;
                for (int c = 0; c < children.Length; c++)
                {
                    if (!IsStradaSystem(children[c].type)) trimmed[w++] = children[c];
                }

                subSystems[i].subSystemList = trimmed;
            }
        }

        private static bool IsStradaSystem(Type type)
        {
            return type == typeof(StradaInitialization)
                || type == typeof(StradaUpdate)
                || type == typeof(StradaLateUpdate)
                || type == typeof(StradaFixedUpdate);
        }

        public static void RegisterUpdate(Action<float> callback) => Register(ref _updateCallbacks, callback);

        public static void RegisterLateUpdate(Action<float> callback) => Register(ref _lateUpdateCallbacks, callback);

        public static void RegisterFixedUpdate(Action<float> callback) => Register(ref _fixedUpdateCallbacks, callback);

        public static void RegisterInitialization(Action callback) => Register(ref _initCallbacks, callback);

        public static void UnregisterUpdate(Action<float> callback)
            => _updateCallbacks = ReactiveHandlers.RemoveMatching(_updateCallbacks, callback);

        public static void UnregisterLateUpdate(Action<float> callback)
            => _lateUpdateCallbacks = ReactiveHandlers.RemoveMatching(_lateUpdateCallbacks, callback);

        public static void UnregisterFixedUpdate(Action<float> callback)
            => _fixedUpdateCallbacks = ReactiveHandlers.RemoveMatching(_fixedUpdateCallbacks, callback);

        public static void UnregisterInitialization(Action callback)
            => _initCallbacks = ReactiveHandlers.RemoveMatching(_initCallbacks, callback);

        // Duplicates are matched by delegate equality, as List.Contains did: a registrant that
        // passes a fresh method-group delegate each time (ECSAdapter) is still one entry, and
        // its Unregister with yet another fresh delegate still finds it.
        private static void Register<T>(ref T[] callbacks, T callback) where T : Delegate
        {
            if (callback != null && Array.IndexOf(callbacks, callback) < 0)
                callbacks = ReactiveHandlers.Append(callbacks, callback);
        }

        private static void InsertStradaSystems(ref PlayerLoopSystem loop)
        {
            var subSystems = loop.subSystemList;
            if (subSystems == null) return;

            for (int i = 0; i < subSystems.Length; i++)
            {
                var subsystem = subSystems[i];

                if (subsystem.type == typeof(Initialization))
                {
                    InsertSystem<StradaInitialization>(ref subSystems[i], RunInitialization);
                }
                else if (subsystem.type == typeof(Update))
                {
                    InsertSystem<StradaUpdate>(ref subSystems[i], RunUpdate);
                }
                else if (subsystem.type == typeof(PreLateUpdate))
                {
                    InsertSystem<StradaLateUpdate>(ref subSystems[i], RunLateUpdate);
                }
                else if (subsystem.type == typeof(FixedUpdate))
                {
                    InsertSystem<StradaFixedUpdate>(ref subSystems[i], RunFixedUpdate);
                }
            }

            loop.subSystemList = subSystems;
        }

        private static void InsertSystem<T>(ref PlayerLoopSystem parent, PlayerLoopSystem.UpdateFunction callback)
        {
            var stradaSystem = new PlayerLoopSystem
            {
                type = typeof(T),
                updateDelegate = callback
            };

            var existing = parent.subSystemList ?? Array.Empty<PlayerLoopSystem>();
            var newSystems = new PlayerLoopSystem[existing.Length + 1];
            newSystems[0] = stradaSystem;
            Array.Copy(existing, 0, newSystems, 1, existing.Length);
            parent.subSystemList = newSystems;
        }

        private static void RunInitialization()
        {
            var callbacks = _initCallbacks;
            for (int i = 0; i < callbacks.Length; i++)
            {
                try
                {
                    callbacks[i].Invoke();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }
        }

        private static void RunUpdate()
        {
            if (_disposed) return;
            InvokeCallbacks(_updateCallbacks, Time.deltaTime);
        }

        private static void RunLateUpdate()
        {
            if (_disposed) return;
            InvokeCallbacks(_lateUpdateCallbacks, Time.deltaTime);
        }

        private static void RunFixedUpdate()
        {
            if (_disposed) return;
            InvokeCallbacks(_fixedUpdateCallbacks, Time.fixedDeltaTime);
        }

        // Takes the array the caller read from the field: that read is the snapshot.
        private static void InvokeCallbacks(Action<float>[] callbacks, float dt)
        {
            for (int i = 0; i < callbacks.Length; i++)
            {
                try
                {
                    callbacks[i].Invoke(dt);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }
        }
    }
}
