namespace Niobium.Messaging.Dapr
{
    /// <summary>A queue bound to the component on this application's Dapr sidecar.</summary>
    public sealed class DaprQueue<T> where T : class
    {
        public string Component { get; }
        public string Name { get; }

        public DaprQueue(string component, string? name = null)
        {
            Component = ValidateSegment(component);
            Name = ValidateSegment(name ?? DefaultName());
        }

        private static string DefaultName()
        {
            Type contract = typeof(T);
            string name = contract.Name.Split('`')[0];
            return string.Join('-', new[] { name }.Concat(contract.GetGenericArguments().Select(arg => arg.Name)))
                .ToLowerInvariant();
        }

        // Keep each name in one literal URI path segment.
        internal static string ValidateSegment(string value)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            if (!char.IsAsciiLetterOrDigit(value[0]) ||
                value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
            {
                throw new ArgumentException("Expected a single queue or component name.", nameof(value));
            }

            return value;
        }
    }

    public interface IDaprQueuePublisher<in T> where T : class
    {
        Task PublishAsync(T message, CancellationToken cancellationToken = default);
    }

    /// <summary>Return normally only when all required operations have succeeded.</summary>
    public interface IDaprQueueHandler<in T> where T : class
    {
        Task HandleAsync(T message, CancellationToken cancellationToken);
    }
}
