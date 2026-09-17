using Strada.Core.DI.Attributes;
using Strada.Core.ECS;
using Strada.Core.ECS.Systems;

namespace Strada.Core.Sync
{
    /// <summary>
    /// Syncs entity views from inside the ECS update loop: the same job the MonoBehaviour
    /// <see cref="ViewSyncRunner"/> does from Unity's Update, so the two must follow the same
    /// policy. They did not: the runner defaults to <see cref="ViewSyncMode.ForceAll"/>
    /// because a plain component write through the EntityManager marks nothing dirty, while
    /// this system only ever ran the dirty-only sync — a view's first sync cleared its flag
    /// and every later change was never carried (RT-03).
    /// </summary>
    public sealed class ViewSyncSystem : SystemBase
    {
        private ViewRegistry _viewRegistry;

        /// <summary>
        /// How views are synced each frame. <see cref="ViewSyncMode.ForceAll"/> unless the game
        /// drives the dirty flag itself (via MarkDirty) and opts into
        /// <see cref="ViewSyncMode.DirtyOnly"/>.
        /// </summary>
        public ViewSyncMode Mode { get; set; } = ViewSyncMode.ForceAll;

        [Inject]
        public void InjectRegistry(ViewRegistry viewRegistry)
        {
            _viewRegistry = viewRegistry;
        }

        protected override void OnUpdate(float deltaTime)
        {
            if (_viewRegistry == null) return;
            switch (Mode)
            {
                case ViewSyncMode.ForceAll:
                    _viewRegistry.ForceSyncAll();
                    break;
                case ViewSyncMode.DirtyOnly:
                    _viewRegistry.SyncAll();
                    break;
            }
        }
    }
}
