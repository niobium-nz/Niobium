using Microsoft.Extensions.Logging;

namespace Niobium.Messaging
{
    internal sealed class DevelopmentMessagingBroker<T>(ILogger<DevelopmentMessagingBroker<T>> logger) : IMessagingBroker<T>, IManualMessagingReceiver<T>
    {
        public Task<MessageDelivery<T>?> ReceiveAsync(TimeSpan? maxWaitTime = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<MessageDelivery<T>?>(null);
        }

        public Task<IReadOnlyList<MessageDelivery<T>>> ReceiveAsync(int limit, TimeSpan? maxWaitTime = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<MessageDelivery<T>>>([]);
        }

        public Task EnqueueAsync(IEnumerable<MessagingEntry<T>> messages, CancellationToken cancellationToken = default)
        {
            foreach (MessagingEntry<T> message in messages)
            {
                if (message.TimeToLive.HasValue)
                    throw new NotSupportedException("The development broker cannot enforce a message lifetime.");
#pragma warning disable CA1873 // Avoid potentially expensive logging
                logger.LogInformation($"[DevelopmentMessagingBroker] Enqueued message: {JsonMarshaller.Marshall(message)}");
#pragma warning restore CA1873 // Avoid potentially expensive logging
            }
            return Task.CompletedTask;
        }

        public Task<IEnumerable<MessagingEntry<T>>> PeekAsync(int? limit, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Enumerable.Empty<MessagingEntry<T>>());
        }
    }
}
