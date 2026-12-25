using Azure.Messaging.ServiceBus;
using static Niobium.Messaging.ServiceBus.AuthenticationBasedQueueFactory;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.Net.Http.Headers;
using Niobium.Identity;

namespace Niobium.Messaging.ServiceBus
{
    internal sealed class ServiceBusQueueBroker<T>(AuthenticationBasedQueueFactory factory, Lazy<IAuthenticator> authenticator) : IMessagingBroker<T>, IManualMessagingReceiver<T> where T : class, IDomainEvent
    {
        public const string MessageContentType = "application/json";

        private static string QueueName
        {
            get
            {
                Type type = typeof(T);
                if (type.IsGenericType)
                {
                    Type[] arguments = type.GetGenericArguments();
                    string name = type.Name.Split('`')[0];
                    return $"{name.ToLowerInvariant()}-{string.Join("-", arguments.Select(arg => arg.Name.ToLowerInvariant()))}";
                }
                else
                {
                    return type.Name.ToLowerInvariant();
                }
            }
        }

        public async Task<MessageDelivery<T>?> ReceiveAsync(TimeSpan? maxWaitTime = null, CancellationToken cancellationToken = default)
        {
            ClientLease<ServiceBusReceiver> lease = await GetReceiverAsync(MessagingPermissions.ProcessMessages, cancellationToken);
            try
            {
                ServiceBusReceivedMessage? message = await lease.Link.ReceiveMessageAsync(maxWaitTime, cancellationToken);
                if (message != null)
                    return CreateDelivery(lease.Link, message, lease.DisposeAsync);
            }
            catch { await lease.DisposeAsync(); throw; }
            await lease.DisposeAsync();
            return null;
        }

        internal static MessageDelivery<T> CreateDelivery(ServiceBusReceiver receiver, ServiceBusReceivedMessage message, Func<ValueTask>? release = null)
        {
            if (message.ContentType != MessageContentType)
                throw new ApplicationException(InternalError.BadRequest);

            // A detached entry deliberately has no disposal-based completion behavior.
            MessagingEntry<T> entry = new()
            {
                ID = message.MessageId,
                Timestamp = message.EnqueuedTime,
                Body = message.Body.ToString(),
                Type = message.ApplicationProperties.TryGetValue(HeaderNames.ContentType, out object? type) ? type?.ToString() : null,
            };
            return new MessageDelivery<T>(entry, token => receiver.CompleteMessageAsync(message, token), release);
        }

        public async Task<IReadOnlyList<MessageDelivery<T>>> ReceiveAsync(int limit, TimeSpan? maxWaitTime = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
            ClientLease<ServiceBusReceiver> lease = await GetReceiverAsync(MessagingPermissions.ProcessMessages, cancellationToken);
            try
            {
                IReadOnlyList<ServiceBusReceivedMessage> messages = await lease.Link.ReceiveMessagesAsync(limit, maxWaitTime, cancellationToken);
                if (messages.Count > 0)
                {
                    int remaining = messages.Count;
                    ValueTask ReleaseAsync() => Interlocked.Decrement(ref remaining) == 0 ? lease.DisposeAsync() : ValueTask.CompletedTask;
                    // Each delivery shares this acquisition until the last handle closes.
                    // A malformed entry never acknowledges any delivery in the batch.
                    return messages.Select(message => CreateDelivery(lease.Link, message, ReleaseAsync)).ToArray();
                }
            }
            catch { await lease.DisposeAsync(); throw; }
            await lease.DisposeAsync();
            return [];
        }

        public async Task EnqueueAsync(IEnumerable<MessagingEntry<T>> messages, CancellationToken cancellationToken = default)
        {
            await using ClientLease<ServiceBusSender> lease = await GetSenderAsync(MessagingPermissions.Add, cancellationToken);
            ServiceBusSender q = lease.Link;
            foreach (MessagingEntry<T> message in messages)
            {
                if (string.IsNullOrWhiteSpace(message.ID))
                {
                    message.ID = Guid.NewGuid().ToString();
                }

                ServiceBusMessage sbmessage = new(message.Body)
                {
                    MessageId = message.ID,
                    ContentType = MessageContentType,
                };

                if (message.Type != null)
                {
                    sbmessage.ApplicationProperties.Add(HeaderNames.ContentType, message.Type);
                }

                JsonWebToken? accessToken = null;
                try
                {
                    accessToken = authenticator.Value.AccessToken;
                }
                catch
                {
                    // ignore access token in case if authenticator is not available
                }

                if (accessToken != null)
                {
                    sbmessage.ApplicationProperties.Add(HeaderNames.Authorization, $"{AuthenticationScheme.BearerLoginScheme} {accessToken.EncodedToken}");
                }

                if (message.Schedule.HasValue)
                {
                    sbmessage.ScheduledEnqueueTime = message.Schedule.Value;
                }

                await q.SendMessageAsync(sbmessage, cancellationToken);
            }
        }

        public async Task<IEnumerable<MessagingEntry<T>>> PeekAsync(int? limit, CancellationToken cancellationToken = default)
        {
            await using ClientLease<ServiceBusReceiver> lease = await GetReceiverAsync(MessagingPermissions.ProcessMessages, cancellationToken);
            ServiceBusReceiver q = lease.Link;
            IReadOnlyList<ServiceBusReceivedMessage> msgs = await q.PeekMessagesAsync(limit ?? 1000, cancellationToken: cancellationToken);
            if (msgs == null)
            {
                return [];
            }

            List<MessagingEntry<T>> result = [];
            foreach (ServiceBusReceivedMessage? msg in msgs)
            {
                if (msg == null)
                {
                    continue;
                }

                if (msg.ContentType != MessageContentType)
                {
                    throw new ApplicationException(InternalError.BadRequest);
                }

                if (msg.TryParse(out MessagingEntry<T>? entry))
                {
                    result.Add(entry);
                }
                else
                {
                    throw new ApplicationException(InternalError.InternalServerError, $"Error parsing service bus message into {typeof(T).FullName}: {msg.Body}");
                }
            }

            return result;
        }

        private Task<ClientLease<ServiceBusReceiver>> GetReceiverAsync(MessagingPermissions permission, CancellationToken cancellationToken)
        {
            return factory.CreateReceiverAsync([permission], QueueName, cancellationToken);
        }

        private Task<ClientLease<ServiceBusSender>> GetSenderAsync(MessagingPermissions permission, CancellationToken cancellationToken)
        {
            return factory.CreateSenderAsync([permission], QueueName, cancellationToken);
        }
    }
}
