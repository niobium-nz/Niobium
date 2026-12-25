namespace Niobium.Messaging
{
    /// <summary>Publishes a message to the destination selected at composition. Acceptance does not
    /// guarantee delivery; failures can be ambiguous. Consumers own stable operation identity.</summary>
    public interface IMessagePublisher<in T> where T : class
    {
        Task PublishAsync(T message, CancellationToken cancellationToken = default);
    }

    /// <summary>Processes an offered message. Return normally only after successful processing;
    /// a failure or cancellation must not acknowledge it. Delivery may be repeated.</summary>
    public interface IMessageHandler<in T> where T : class
    {
        Task HandleAsync(T message, CancellationToken cancellationToken);
    }
}
