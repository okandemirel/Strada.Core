using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;

namespace Strada.Core.Sync
{
    public sealed class ViewRegistry : IDisposable
    {
        private readonly Dictionary<long, EntityView> _entityToView = new(256);
        // Keyed on managed identity. UnityEngine.Object's Equals treats any two destroyed
        // objects as equal, so the default comparer can collapse distinct dead views onto one
        // another and remove the wrong entry.
        private readonly HashSet<EntityView> _allViews = new(256, ViewIdentityComparer.Instance);
        // The entity key each view was registered under. Unregister cannot recompute it from
        // view.Entity, because a view whose GameObject was destroyed has already been unbound
        // and its Entity reset to default — the key would be wrong and the map would leak.
        private readonly Dictionary<EntityView, long> _viewToKey = new(256, ViewIdentityComparer.Instance);
        private readonly EntityManager _entityManager;
        private readonly IContainer _container;
        private bool _disposed;

        // Bumped by every membership change.
        private int _membershipVersion;

        // What AllViews hands out: a list that is never changed once handed out, rebuilt (a new
        // list) on the first read after a membership change, as before. A caller may keep it
        // and iterate it while views come and go. The registry drops its own reference on every
        // membership change, so a removed view is not kept alive by an unread snapshot.
        private List<EntityView> _publicSnapshot;

        // What the sync passes walk, separate from the public snapshot: one reusable buffer
        // per nesting depth, refilled in place (one HashSet.CopyTo) when membership changed.
        // A handler may change membership and run a nested pass; the nested pass refills the
        // next depth's buffer and the outer pass keeps walking its own. Warmed, a pass
        // allocates nothing; a fresh List per membership change did, every frame with one
        // spawn per frame (M03-12).
        private EntityView[][] _passItems = new EntityView[2][];
        private int[] _passLength = new int[2];
        private int[] _passVersion = { -1, -1 };
        private int _passDepth;

        public int ViewCount => _allViews.Count;

        public IReadOnlyList<EntityView> AllViews
        {
            get
            {
                return _publicSnapshot ??= new List<EntityView>(_allViews);
            }
        }

        /// <summary>
        /// Replaces the contents of <paramref name="buffer"/> with the registered views: the
        /// allocation-free alternative to <see cref="AllViews"/> for a caller that iterates
        /// every frame and owns the list.
        /// </summary>
        public void CopyViewsTo(List<EntityView> buffer)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            buffer.Clear();
            foreach (var view in _allViews)
                buffer.Add(view);
        }

        private void MembershipChanged()
        {
            _membershipVersion++;
            _publicSnapshot = null;
        }

        // A nested pass's buffer is emptied (its capacity kept) when that pass ends: nested
        // passes are rare, and a buffer no pass reads again would otherwise keep every view it
        // last held alive. The outermost buffer is refilled by the next ordinary pass. Only the
        // pass that just ended walks this buffer, so clearing it cannot disturb another one.
        private void EndPass()
        {
            int depth = --_passDepth;
            if (depth == 0) return;
            int length = _passLength[depth];
            if (length > 0)
                Array.Clear(_passItems[depth], 0, length);
            _passLength[depth] = 0;
            _passVersion[depth] = -1;
        }

        // The buffer for a pass at the current depth, filled for the current membership.
        private EntityView[] PassBuffer(out int count)
        {
            int depth = _passDepth;
            if (depth >= _passItems.Length)
            {
                int size = _passItems.Length * 2;
                Array.Resize(ref _passItems, size);
                Array.Resize(ref _passLength, size);
                int old = _passVersion.Length;
                Array.Resize(ref _passVersion, size);
                for (int i = old; i < size; i++) _passVersion[i] = -1;
            }

            var items = _passItems[depth];
            if (_passVersion[depth] != _membershipVersion || items == null)
            {
                int n = _allViews.Count;
                if (items == null || items.Length < n)
                    items = _passItems[depth] = new EntityView[Math.Max(Math.Max(n, 16), items == null ? 0 : items.Length * 2)];
                _allViews.CopyTo(items);
                // Drop the references past the new end, so a removed view is not kept alive.
                if (_passLength[depth] > n)
                    Array.Clear(items, n, _passLength[depth] - n);
                _passLength[depth] = n;
                _passVersion[depth] = _membershipVersion;
            }
            count = _passLength[depth];
            return items;
        }

        public ViewRegistry(EntityManager entityManager, IContainer container)
        {
            _entityManager = entityManager;
            _container = container;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static long GetEntityKey(Entity entity) => ((long)entity.Index << 32) | (uint)entity.Version;

        private sealed class ViewIdentityComparer : IEqualityComparer<EntityView>
        {
            public static readonly ViewIdentityComparer Instance = new ViewIdentityComparer();

            public bool Equals(EntityView x, EntityView y) => ReferenceEquals(x, y);

            public int GetHashCode(EntityView obj) => RuntimeHelpers.GetHashCode(obj);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Register(EntityView view, Entity entity)
        {
            if (_disposed) return;
            if (view == null) return;

            if (!view.IsBound)
            {
                view.Bind(_container, _entityManager, entity);
            }

            var key = GetEntityKey(entity);
            // Re-registering a view under a different entity has to drop its previous key,
            // or _entityToView keeps resolving the old entity to this view forever.
            if (_viewToKey.TryGetValue(view, out var previousKey) && previousKey != key)
                _entityToView.Remove(previousKey);

            _entityToView[key] = view;
            _viewToKey[view] = key;
            if (_allViews.Add(view))
                MembershipChanged();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Unregister(EntityView view)
        {
            if (_disposed) return;
            // ReferenceEquals, not ==: UnityEngine.Object's operator== reports true for a live
            // managed wrapper whose native object was destroyed, and _allViews keys on the
            // managed instance. Returning here left destroyed views in the registry forever,
            // walked by every SyncAll.
            if (ReferenceEquals(view, null)) return;

            if (_viewToKey.TryGetValue(view, out var key))
            {
                _entityToView.Remove(key);
                _viewToKey.Remove(view);
            }

            if (_allViews.Remove(view))
            {
                MembershipChanged();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Unregister(Entity entity)
        {
            if (_disposed) return;

            var key = GetEntityKey(entity);
            if (_entityToView.TryGetValue(key, out var view))
            {
                _entityToView.Remove(key);
                _viewToKey.Remove(view);
                if (_allViews.Remove(view))
                {
                    MembershipChanged();
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityView GetView(Entity entity)
        {
            return _entityToView.TryGetValue(GetEntityKey(entity), out var view) ? view : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T GetView<T>(Entity entity) where T : EntityView
        {
            return _entityToView.TryGetValue(GetEntityKey(entity), out var view) ? view as T : null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetView(Entity entity, out EntityView view)
        {
            return _entityToView.TryGetValue(GetEntityKey(entity), out view);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetView<T>(Entity entity, out T view) where T : EntityView
        {
            if (_entityToView.TryGetValue(GetEntityKey(entity), out var baseView))
            {
                view = baseView as T;
                return view != null;
            }

            view = null;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool HasView(Entity entity)
        {
            return _entityToView.ContainsKey(GetEntityKey(entity));
        }

        public void SyncAll()
        {
            // Iterate the snapshot, not the live set: a sync handler is allowed to spawn or
            // despawn views, which mutates _allViews and throws mid-enumeration. The pass buffer
            // is refilled in place only when membership changed, and never while a pass is
            // walking it (see PassBuffer), so this allocates nothing per frame.
            var views = PassBuffer(out int count);
            _passDepth++;
            try
            {
                for (int i = 0; i < count; i++)
                    views[i].SyncBindings();
            }
            finally
            {
                EndPass();
            }
        }

        public void ForceSyncAll()
        {
            var views = PassBuffer(out int count);
            _passDepth++;
            try
            {
                for (int i = 0; i < count; i++)
                    views[i].ForceSyncBindings();
            }
            finally
            {
                EndPass();
            }
        }

        public void Clear()
        {
            foreach (var view in _allViews)
            {
                // A view whose GameObject was destroyed is still a live managed instance here,
                // and calling into it would throw MissingReferenceException mid-teardown.
                if (view != null)
                    view.Unbind();
            }

            _entityToView.Clear();
            _viewToKey.Clear();
            _allViews.Clear();
            MembershipChanged();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Clear();
        }
    }
}
