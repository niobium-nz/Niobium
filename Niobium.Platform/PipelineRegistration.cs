using System.Runtime.CompilerServices;

namespace Niobium.Platform
{
    /// <summary>Tracks pipeline configuration against the actual builder identity.
    /// Weak keys do not retain a completed host; separate builders and pipeline branches
    /// can register independently.</summary>
    public static class PipelineRegistration
    {
        private static readonly ConditionalWeakTable<object, HashSet<Type>> markers = new();

        public static bool TryBegin<TModule>(object owner)
        {
            ArgumentNullException.ThrowIfNull(owner);
            HashSet<Type> registrations = markers.GetOrCreateValue(owner);
            lock (registrations)
                return registrations.Add(typeof(TModule));
        }
    }
}
