using System;

namespace Strada.Core.DI
{
    /// <summary>
    /// Registrations that belong to one scope, handed to
    /// <c>CreateScope(Action&lt;IScopeBuilder&gt;)</c>. They are visible to that scope only (not to
    /// the container, sibling scopes, or scopes created from it, which are rooted at the
    /// container as before), and they live and die with it.
    /// </summary>
    /// <remarks>
    /// <para><see cref="Lifetime.Scoped"/> (the default) is one instance per scope, released
    /// when the scope is disposed, in reverse order of acquisition together with the scope's
    /// other instances. <see cref="Lifetime.Transient"/> is a new instance per resolve, owned by
    /// the scope only with <c>[TrackTransientDisposal]</c>, as in the container.
    /// <see cref="Lifetime.Singleton"/> is refused: nothing registered here outlives the scope.
    /// An instance registered here is disposed with the scope, as the container disposes the
    /// instances registered on it.</para>
    /// <para>Constructor dependencies resolve through the scope: its own registrations, then the
    /// container's. A type the container already registers cannot be registered here (a local
    /// registration never hides a parent one), and a registration made after
    /// <c>configure</c> returned throws.</para>
    /// </remarks>
    public interface IScopeBuilder
    {
        IScopeBuilder Register<T>(Lifetime lifetime = Lifetime.Scoped) where T : class;

        IScopeBuilder Register<TInterface, TImplementation>(Lifetime lifetime = Lifetime.Scoped)
            where TInterface : class
            where TImplementation : class, TInterface;

        /// <summary>The factory is handed the scope, so it can resolve the scope's other registrations.</summary>
        IScopeBuilder RegisterFactory<T>(Func<IContainer, T> factory, Lifetime lifetime = Lifetime.Scoped) where T : class;

        IScopeBuilder RegisterInstance<T>(T instance) where T : class;
    }

    public static class ScopeBuilderExtensions
    {
        /// <summary>
        /// Creates a scope with registrations of its own; see <see cref="IScopeBuilder"/>. With
        /// no registrations this is <see cref="IContainer.CreateScope"/>.
        /// </summary>
        public static IContainerScope CreateScope(this IContainer container, Action<IScopeBuilder> configure)
        {
            switch (container)
            {
                case null: throw new ArgumentNullException(nameof(container));
                case Container root: return root.CreateScope(configure);
                case ContainerScope scope: return scope.CreateScope(configure);
                // Through the wrapped scope, so a disposed async scope refuses this as it refuses
                // CreateScope(); going around it to the root would not.
                case AsyncContainerScope async: return CreateScope(async.InnerScope, configure);
                default:
                    throw new NotSupportedException($"{container.GetType().Name} does not support scope registrations; create the scope from a Strada Container.");
            }
        }
    }
}
