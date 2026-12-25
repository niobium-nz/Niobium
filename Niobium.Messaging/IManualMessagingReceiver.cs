namespace Niobium.Messaging
{
    /// <summary>Optional capability for transports that acquire a delivery for explicit acknowledgement.
    /// A callback-based handler need not support this capability.</summary>
    public interface IManualMessagingReceiver<T>
    {
        Task<MessageDelivery<T>?> ReceiveAsync(TimeSpan? maxWaitTime = null, CancellationToken cancellationToken = default);

        /// <summary>Acquire up to limit deliveries; each must be acknowledged independently.</summary>
        Task<IReadOnlyList<MessageDelivery<T>>> ReceiveAsync(int limit, TimeSpan? maxWaitTime = null,
            CancellationToken cancellationToken = default);
    }

    /// <summary>A single delivery with one intentional acknowledgement attempt. Disposal without
    /// acknowledgement leaves the delivery unsettled; redelivery timing belongs to the transport.
    /// The entry is a detached message, not a legacy disposal-based settlement handle.</summary>
    public sealed class MessageDelivery<T> : IAsyncDisposable
    {
        private readonly Func<CancellationToken, Task> acknowledge;
        private readonly Func<ValueTask>? release;
        private int closed;

        public MessageDelivery(MessagingEntry<T> entry, Func<CancellationToken, Task> acknowledge, Func<ValueTask>? release = null)
        {
            Entry = entry ?? throw new ArgumentNullException(nameof(entry));
            this.acknowledge = acknowledge ?? throw new ArgumentNullException(nameof(acknowledge));
            this.release = release;
        }

        public MessagingEntry<T> Entry { get; }

        /// <summary>Call only after all required work succeeded. A failed acknowledgement is
        /// uncertain and cannot be retried on this handle. Reconcile/rededuplicate on redelivery.</summary>
        public async Task AcknowledgeAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.CompareExchange(ref closed, 1, 0) != 0)
                throw new InvalidOperationException("The delivery has already been closed.");

            try { await acknowledge(cancellationToken); }
            finally { if (release != null) await release(); }
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.CompareExchange(ref closed, 1, 0) == 0 && release != null)
                return release();
            return ValueTask.CompletedTask;
        }
    }
}
