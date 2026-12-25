namespace Niobium.Messaging
{
    /// <summary>Provides the send capability for an existing typed domain-event broker.</summary>
    public sealed class BrokerMessagePublisher<T>(IMessagingBroker<T> broker) : IMessagePublisher<T>
        where T : class, IDomainEvent
    {
        public Task PublishAsync(T message, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentException.ThrowIfNullOrWhiteSpace(message.ID);
            cancellationToken.ThrowIfCancellationRequested();
            return broker.EnqueueAsync(new MessagingEntry<T> { ID = message.ID, Value = message }, cancellationToken);
        }
    }
}
