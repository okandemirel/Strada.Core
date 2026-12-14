using System;
using System.Collections.Generic;
using Strada.Core.Communication;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.Patterns;

namespace Strada.Core.Sync
{
    /// <summary>
    /// What <see cref="MediatorRegistry"/> drives: EntityMediator&lt;TView&gt; has no
    /// non-generic base, so the registry walks its mediators through this.
    /// </summary>
    internal interface IMediatorDriver : IDisposable
    {
        void SyncBindings();
        void UpdateMediator(float deltaTime);

        /// <summary>
        /// False while a teardown is running, after one failed, and after Dispose: such a
        /// mediator must never go back to the pool for the next Create to rent.
        /// </summary>
        bool CanReturnToPool { get; }

        /// <summary>True while Unbind is running further up the stack.</summary>
        bool TeardownInProgress { get; }
    }

    public abstract class EntityMediator<TView> : IDisposable, IMediatorDriver where TView : View
    {
        private readonly List<IComponentBinding> _bindings = new(8);
        private readonly List<IDisposable> _disposables = new(4);
        // Bind-scoped subscription tokens. Cleared on Unbind so that bind/unbind cycles
        // do not leak handlers on the bus or accumulate tokens for the mediator's lifetime.
        private readonly List<IDisposable> _bindSubscriptions = new(4);
        private EntityManager _entities;
        private IContainer _container;
        private IEventBus _bus;
        private TView _view;
        private Entity _entity;
        private bool _bound;
        private bool _disposed;

        protected EntityManager Entities => _entities;
        protected IContainer Container => _container;
        protected IEventBus EventBus => _bus;
        protected TView View => _view;
        protected Entity Entity => _entity;
        public bool IsBound => _bound;

        public IReadOnlyList<IComponentBinding> Bindings => _bindings;

        public void Initialize(IContainer container)
        {
            _container = container;
            _container.TryResolve(out _entities);
            _container.TryResolve(out _bus);
            OnInitialize();
        }

        public void Bind(Entity entity, TView view)
        {
            if (_bound) Unbind();

            _entity = entity;
            _view = view;
            _bound = true;
            _bindGeneration++;

            OnBind();
        }

        private bool _unbinding;
        private bool _teardownFailed;
        // Bumped by every Bind, so UpdateMediator can tell that the mediator it started with was
        // released (and perhaps rented and bound again) by one of its own binding callbacks.
        private int _bindGeneration;

        bool IMediatorDriver.CanReturnToPool => !_bound && !_unbinding && !_disposed && !_teardownFailed;
        bool IMediatorDriver.TeardownInProgress => _unbinding;

        public void Unbind()
        {
            // As EntityView.Unbind: _bound stays true during OnUnbind so the override can still
            // read the entity, and the separate flag keeps an OnUnbind that calls Unbind again
            // from recursing without end. Every step runs even if an earlier one throws: a
            // throwing OnUnbind used to skip the rest, leaking the mediator's bus subscriptions
            // for good (M03-05). The first exception is then rethrown, so a caller of Unbind,
            // Release or Dispose still sees it, as before.
            if (!_bound || _unbinding) return;
            _unbinding = true;

            Exception first = null;
            try
            {
                try { OnUnbind(); }
                catch (Exception ex) { KeepFirst(ref first, ex); }

                for (int i = 0; i < _bindings.Count; i++)
                {
                    try { _bindings[i].Dispose(); }
                    catch (Exception ex) { KeepFirst(ref first, ex); }
                }

                for (int i = _bindSubscriptions.Count - 1; i >= 0; i--)
                {
                    try { _bindSubscriptions[i].Dispose(); }
                    catch (Exception ex) { KeepFirst(ref first, ex); }
                }

                // Drained here, not only in Dispose: a pooled mediator is Unbound and rented
                // again, and Initialize re-runs OnInitialize each time. Without this every
                // rent/release cycle left one more subscription registered forever.
                DisposeAll(_disposables, ref first);
            }
            finally
            {
                _bindings.Clear();
                _bindSubscriptions.Clear();
                _disposables.Clear();
                _entity = default;
                _view = null;
                _bound = false;
                _unbinding = false;
                if (first != null) _teardownFailed = true;
            }

            if (first != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        }

        // The first exception of a teardown is rethrown at its end; any later one is logged.
        private static void KeepFirst(ref Exception first, Exception ex)
        {
            if (first == null) first = ex;
            else UnityEngine.Debug.LogException(ex);
        }

        private static void DisposeAll(List<IDisposable> disposables, ref Exception first)
        {
            for (int i = disposables.Count - 1; i >= 0; i--)
            {
                try { disposables[i].Dispose(); }
                catch (Exception ex) { KeepFirst(ref first, ex); }
            }
            disposables.Clear();
        }

        public void SyncBindings()
        {
            if (!_bound) return;
            // A binding callback may release this mediator, and Create may rent the same
            // instance for another entity at once: the list then holds the replacement's
            // bindings, which belong to the replacement's own pass, not this one.
            int generation = _bindGeneration;
            for (int i = 0; i < _bindings.Count; i++)
            {
                _bindings[i].Sync();
                if (!_bound || generation != _bindGeneration) return;
            }
        }

        public void PushBindings()
        {
            if (!_bound) return;
            for (int i = 0; i < _bindings.Count; i++)
                _bindings[i].Push();
        }

        public void UpdateMediator(float deltaTime)
        {
            if (!_bound) return;
            int generation = _bindGeneration;
            SyncBindings();
            // A binding callback may have released this mediator, and Create may have bound it
            // again to another entity: OnUpdate belongs to the binding the pass started with.
            if (!_bound || generation != _bindGeneration) return;
            OnUpdate(deltaTime);
        }

        protected virtual void OnInitialize() { }
        protected abstract void OnBind();
        protected abstract void OnUnbind();
        protected virtual void OnUpdate(float deltaTime) { }

        protected ComponentBinding<TComponent, TProperty> Bind<TComponent, TProperty>(
            Func<TComponent, TProperty> selector,
            Action<TProperty> onChanged)
            where TComponent : unmanaged, IComponent
        {
            var binding = new ComponentBinding<TComponent, TProperty>(_entities, _entity, selector, onChanged);
            _bindings.Add(binding);
            return binding;
        }

        protected ComponentBinding<TComponent, TProperty> Bind<TComponent, TProperty>(
            Func<TComponent, TProperty> selector,
            Func<TComponent, TProperty, TComponent> setter,
            Action<TProperty> onChanged)
            where TComponent : unmanaged, IComponent
        {
            var binding = new ComponentBinding<TComponent, TProperty>(_entities, _entity, selector, setter, onChanged);
            _bindings.Add(binding);
            return binding;
        }

        /// <summary>
        /// <see cref="Bind{TComponent, TProperty}(Func{TComponent, TProperty}, Func{TComponent, TProperty, TComponent}, Action{TProperty})"/>
        /// with a typed <paramref name="comparer"/>: for a struct property without
        /// IEquatable, whose default comparison boxes on every Sync. <paramref name="setter"/> may be null.
        /// </summary>
        protected ComponentBinding<TComponent, TProperty> Bind<TComponent, TProperty>(
            Func<TComponent, TProperty> selector,
            Func<TComponent, TProperty, TComponent> setter,
            Action<TProperty> onChanged,
            IEqualityComparer<TProperty> comparer)
            where TComponent : unmanaged, IComponent
        {
            var binding = new ComponentBinding<TComponent, TProperty>(_entities, _entity, selector, setter, onChanged, comparer);
            _bindings.Add(binding);
            return binding;
        }

        protected AutoSyncBinding<TComponent> AutoSync<TComponent>(Action<TComponent> onChanged)
            where TComponent : unmanaged, IComponent
        {
            var binding = new AutoSyncBinding<TComponent>(_entities, _entity, onChanged);
            _bindings.Add(binding);
            return binding;
        }

        protected T Resolve<T>() where T : class => _container?.Resolve<T>();

        protected T GetComponent<T>() where T : unmanaged, IComponent
            => _entities.GetComponent<T>(_entity);

        protected void SetComponent<T>(T component) where T : unmanaged, IComponent
            => _entities.SetComponent(_entity, component);

        protected bool HasComponent<T>() where T : unmanaged, IComponent
            => _entities.HasComponent<T>(_entity);

        protected void AddDisposable(IDisposable disposable)
        {
            _disposables.Add(disposable);
        }

        protected void OnComponentChanged<T>(Action<ComponentChanged<T>> handler)
            where T : unmanaged, IComponent
        {
            if (_bus == null) return;

            var entity = _entity;
            Action<ComponentChanged<T>> filter = e =>
            {
                if (e.Entity == entity)
                    handler(e);
            };

            // Token-based bind-scoped subscription: the token goes into _bindSubscriptions
            // so Unbind removes the handler from the bus, preventing leaks across
            // bind/unbind cycles on pooled mediators.
            _bindSubscriptions.Add(_bus.Subscribe(filter));
        }

        protected void Subscribe<TEvent>(Action<TEvent> handler) where TEvent : struct
        {
            if (_bus == null) return;
            _bindSubscriptions.Add(_bus.Subscribe(handler));
        }

        protected void Publish<TEvent>(TEvent message) where TEvent : struct
        {
            _bus?.Publish(message);
        }

        protected void SendSignal<TSignal>(TSignal signal) where TSignal : struct
        {
            _bus?.Send(signal);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // Every step runs; the first exception is rethrown at the end.
            Exception first = null;
            try { Unbind(); }
            catch (Exception ex) { KeepFirst(ref first, ex); }

            // Disposables added while unbound (from OnInitialize, say); a bound mediator's were
            // drained by Unbind.
            DisposeAll(_disposables, ref first);

            try { OnDispose(); }
            catch (Exception ex) { KeepFirst(ref first, ex); }

            if (first != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        }

        protected virtual void OnDispose() { }
    }
}
