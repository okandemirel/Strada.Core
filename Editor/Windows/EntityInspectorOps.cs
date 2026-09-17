using Strada.Core.ECS;
using Strada.Core.ECS.Core;

namespace Strada.Core.Editor.Windows
{
    /// <summary>
    /// The entity operations the Entity Inspector window performs, against the typed
    /// EntityManager API. The window used to reach the manager by reflection against an
    /// older shape — DestroyEntity(int), a Dictionary called _entityVersions — so Delete
    /// found no method and did nothing, Create could not select the entity it made, and the
    /// version column showed 0 (EDX-05). Kept separate from the window so it can be tested.
    /// </summary>
    public static class EntityInspectorOps
    {
        /// <summary>Creates an entity and returns its index, or -1 without a manager.</summary>
        public static int CreateEntity(EntityManager entityManager)
        {
            if (entityManager == null) return -1;
            return entityManager.CreateEntity().Index;
        }

        /// <summary>Destroys the live entity at <paramref name="index"/>; false when none is live there.</summary>
        public static bool TryDestroyEntity(EntityManager entityManager, int index)
        {
            if (entityManager == null) return false;
            var entity = entityManager.GetEntity(index);
            if (entity == Entity.Null) return false;
            entityManager.DestroyEntity(entity);
            return true;
        }

        /// <summary>The current version of the live entity at <paramref name="index"/>, or 0.</summary>
        public static int VersionOf(EntityManager entityManager, int index)
        {
            if (entityManager == null) return 0;
            var entity = entityManager.GetEntity(index);
            return entity == Entity.Null ? 0 : entity.Version;
        }
    }
}
