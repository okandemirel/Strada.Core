using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;

namespace Strada.Core.Sync
{
    public enum BindingSyncState
    {
        NotSynced,
        Synced,
        Error,
        EntityDestroyed
    }

    public sealed class ComponentBinding<TComponent, TProperty> : IComponentBinding
        where TComponent : unmanaged, IComponent
    {
        // "Changed" is decided as it always was, by object.Equals(object, object) — which boxed
        // both values on every Sync for a value-type TProperty (M03-11). The typed default
        // comparer avoids the boxing, but it calls IEquatable<TProperty>.Equals, which a type
        // may define differently from Equals(object) (identity only, say) and so miss changes.
        // It is therefore used only where it provably agrees with object.Equals: primitives,
        // enums, string, and types that implement IEquatable<TProperty> AND override
        // Equals(object) themselves (float, Vector3, decimal...). Every other value type keeps
        // object.Equals and still boxes, as before; pass an IEqualityComparer through the
        // constructor (or EntityMediator.Bind) overload to make such a binding allocation-free.
        private static readonly bool TypedEqualityAgrees = TypedEqualityAgreesWithObjectEquals();
        private static readonly EqualityComparer<TProperty> TypedComparer = EqualityComparer<TProperty>.Default;

        private static bool TypedEqualityAgreesWithObjectEquals()
        {
            var type = typeof(TProperty);
            if (!type.IsValueType) return false;        // object.Equals does not box a reference
            if (type.IsPrimitive || type.IsEnum) return true;
            if (!typeof(IEquatable<TProperty>).IsAssignableFrom(type)) return false;
            var equalsObject = type.GetMethod(nameof(Equals), new[] { typeof(object) });
            return equalsObject != null && equalsObject.DeclaringType == type;
        }

        // Null: the rule above. Set only by the overload that takes a comparer.
        private readonly IEqualityComparer<TProperty> _comparer;

        private readonly EntityManager _entities;
        private readonly Func<TComponent, TProperty> _selector;
        private readonly Func<TComponent, TProperty, TComponent> _setter;
        private readonly Action<TProperty> _onChanged;
        private Entity _entity;
        private TProperty _lastValue;
        private bool _disposed;
        // "The last Sync observed a change", not "needs syncing". It is reset at the top of
        // every Sync: it used to be set on the first change and never cleared, so IsDirty
        // latched true for the object's lifetime and reported nothing after that.
        private bool _dirty;
        private BindingSyncState _syncState = BindingSyncState.NotSynced;
        private string _lastError;

        public TProperty Value => _lastValue;
        public bool IsDirty => _dirty;
        public Type ComponentType => typeof(TComponent);
        public BindingSyncState SyncState => _syncState;
        public string LastError => _lastError;

        public ComponentBinding(
            EntityManager entities,
            Entity entity,
            Func<TComponent, TProperty> selector,
            Action<TProperty> onChanged)
        {
            _entities = entities;
            _entity = entity;
            _selector = selector;
            _onChanged = onChanged;

            if (_entities.HasComponent<TComponent>(_entity))
            {
                var component = _entities.GetComponent<TComponent>(_entity);
                _lastValue = _selector(component);
            }
        }

        public ComponentBinding(
            EntityManager entities,
            Entity entity,
            Func<TComponent, TProperty> selector,
            Func<TComponent, TProperty, TComponent> setter,
            Action<TProperty> onChanged)
        {
            _entities = entities;
            _entity = entity;
            _selector = selector;
            _setter = setter;
            _onChanged = onChanged;

            if (_entities.HasComponent<TComponent>(_entity))
            {
                var component = _entities.GetComponent<TComponent>(_entity);
                _lastValue = _selector(component);
            }
        }

        /// <summary>
        /// A binding that decides "changed" with <paramref name="comparer"/> (null: the default
        /// rule, object.Equals). For a struct property whose default comparison boxes on every
        /// Sync (see the note on the fields). <paramref name="setter"/> may be null.
        /// </summary>
        public ComponentBinding(
            EntityManager entities,
            Entity entity,
            Func<TComponent, TProperty> selector,
            Func<TComponent, TProperty, TComponent> setter,
            Action<TProperty> onChanged,
            IEqualityComparer<TProperty> comparer)
            : this(entities, entity, selector, setter, onChanged)
        {
            _comparer = comparer;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Sync()
        {
            _dirty = false;

            try
            {
                if (!_entities.Exists(_entity))
                {
                    _syncState = BindingSyncState.EntityDestroyed;
                    _lastError = "Entity no longer exists";
                    return;
                }

                if (!_entities.HasComponent<TComponent>(_entity))
                {
                    _syncState = BindingSyncState.Error;
                    _lastError = $"Entity does not have component {typeof(TComponent).Name}";
                    return;
                }

                var component = _entities.GetComponent<TComponent>(_entity);
                var newValue = _selector(component);

                bool same = _comparer != null ? _comparer.Equals(_lastValue, newValue)
                    : TypedEqualityAgrees ? TypedComparer.Equals(_lastValue, newValue)
                    : Equals(_lastValue, newValue);
                if (!same)
                {
                    _lastValue = newValue;
                    _dirty = true;
                    _onChanged?.Invoke(newValue);
                }

                _syncState = BindingSyncState.Synced;
                _lastError = null;
            }
            catch (Exception ex)
            {
                _syncState = BindingSyncState.Error;
                _lastError = ex.Message;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Push()
        {
            if (_setter == null) return;
            if (!_entities.Exists(_entity)) return;
            if (!_entities.HasComponent<TComponent>(_entity)) return;

            var component = _entities.GetComponent<TComponent>(_entity);
            component = _setter(component, _lastValue);
            _entities.SetComponent(_entity, component);
        }

        public void Push(TProperty value)
        {
            _lastValue = value;
            Push();
        }

        public void Rebind(Entity entity)
        {
            _entity = entity;
            if (_entities.Exists(_entity) && _entities.HasComponent<TComponent>(_entity))
            {
                var component = _entities.GetComponent<TComponent>(_entity);
                _lastValue = _selector(component);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
        }
    }

    public sealed class AutoSyncBinding<TComponent> : IComponentBinding
        where TComponent : unmanaged, IComponent
    {
        private readonly EntityManager _entities;
        private readonly Action<TComponent> _onChanged;
        private Entity _entity;
        private TComponent _lastValue;
        private bool _disposed;
        // Same protocol as ComponentBinding<TComponent, TProperty>: "the last Sync observed a
        // change", reset at the top of Sync rather than latching true forever.
        private bool _dirty;
        private BindingSyncState _syncState = BindingSyncState.NotSynced;
        private string _lastError;

        public ref readonly TComponent Value => ref _lastValue;
        public bool IsDirty => _dirty;
        public Type ComponentType => typeof(TComponent);
        public BindingSyncState SyncState => _syncState;
        public string LastError => _lastError;

        public AutoSyncBinding(EntityManager entities, Entity entity, Action<TComponent> onChanged)
        {
            _entities = entities;
            _entity = entity;
            _onChanged = onChanged;

            if (_entities.HasComponent<TComponent>(_entity))
                _lastValue = _entities.GetComponent<TComponent>(_entity);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Sync()
        {
            _dirty = false;

            try
            {
                if (!_entities.Exists(_entity))
                {
                    _syncState = BindingSyncState.EntityDestroyed;
                    _lastError = "Entity no longer exists";
                    return;
                }

                if (!_entities.HasComponent<TComponent>(_entity))
                {
                    _syncState = BindingSyncState.Error;
                    _lastError = $"Entity does not have component {typeof(TComponent).Name}";
                    return;
                }

                var current = _entities.GetComponent<TComponent>(_entity);
                // Bitwise, as ComponentBinding<T> compares: _lastValue.Equals(current) was
                // ValueType.Equals(object) and boxed on every Sync (M03-11). Padding bytes or
                // -0 against +0 can differ while the fields are equal; that reports one extra
                // change, never a missed one.
                if (!ComponentBinding<TComponent>.BitwiseEquals(_lastValue, current))
                {
                    _lastValue = current;
                    _dirty = true;
                    _onChanged?.Invoke(current);
                }

                _syncState = BindingSyncState.Synced;
                _lastError = null;
            }
            catch (Exception ex)
            {
                _syncState = BindingSyncState.Error;
                _lastError = ex.Message;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Push()
        {
            if (!_entities.Exists(_entity)) return;
            _entities.SetComponent(_entity, _lastValue);
        }

        public void Push(TComponent value)
        {
            _lastValue = value;
            Push();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
        }
    }
}
