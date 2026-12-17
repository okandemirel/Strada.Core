using System;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.Editor.Validation;
using UnityEngine;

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

        /// <summary>
        /// Whether the Entity Inspector and the Query Tester offer <paramref name="type"/> as a
        /// component: a concrete, unmanaged struct implementing IComponent. Shared by both
        /// windows, which each kept their own copy of this check.
        /// </summary>
        internal static bool IsPickableComponentType(Type type)
        {
            // An open generic struct has no layout and cannot be stored or queried.
            if (type == null || type.IsAbstract || type.IsInterface || type.ContainsGenericParameters)
                return false;

            if (!typeof(IComponent).IsAssignableFrom(type) || !type.IsValueType)
                return false;

            return ComponentTypeValidator.IsUnmanagedType(type);
        }

        /// <summary>
        /// The value the uint field writes back after the user typed <paramref name="value"/>.
        /// Clamped in long: Mathf.Max has no long overload, so it rounded through float and
        /// lost every bit past the 24th (M05-01).
        /// </summary>
        internal static uint ToUInt(long value) => (uint)Math.Clamp(value, 0L, uint.MaxValue);

        /// <summary>
        /// The quaternion a Euler-angle field writes back: the original, bit for bit, unless
        /// the angles were edited. Re-deriving it from its own Euler angles changed it, and
        /// turned a default (0,0,0,0) into identity (M05-01).
        /// </summary>
        internal static Quaternion FromEulerEdit(Quaternion original, Vector3 shownEuler, Vector3 editedEuler)
            => editedEuler == shownEuler ? original : Quaternion.Euler(editedEuler);
    }
}
