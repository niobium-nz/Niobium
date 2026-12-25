using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Niobium.Messaging;
using Niobium.Messaging.ServiceBus;

namespace Niobium.Platform.Tests
{
    [TestClass]
    public sealed class MessagingCapabilityTests
    {
        private sealed class FixtureEvent : DomainEvent { }

        private sealed class Receiver : ServiceBusReceiver
        {
            public int Attempts;
            public ServiceBusReceivedMessage? Message;
            public bool Fail;
            public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
            {
                Attempts++;
                Message = message;
                return Fail ? Task.FromException(new IOException("fixture")) : Task.CompletedTask;
            }
        }

        private static ServiceBusReceivedMessage FixtureMessage()
            => ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{}"),
                messageId: "stable-operation", contentType: "application/json");

        [TestMethod]
        public async Task ExplicitCompletionIsNotCleanupAndCannotRunTwice()
        {
            Receiver receiver = new();
            ServiceBusReceivedMessage message = FixtureMessage();
            await using (MessageDelivery<FixtureEvent> delivery = ServiceBusQueueBroker<FixtureEvent>.CreateDelivery(receiver, message))
            {
                Assert.AreEqual("stable-operation", delivery.Entry.ID);
                await delivery.Entry.DisposeAsync();
                Assert.AreEqual(0, receiver.Attempts);
                await delivery.AcknowledgeAsync();
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => delivery.AcknowledgeAsync());
            }
            Assert.AreEqual(1, receiver.Attempts);
            Assert.AreSame(message, receiver.Message);
        }

        [TestMethod]
        public async Task HandlerFailureAndCancellationLeaveDeliveryUnsettled()
        {
            Receiver receiver = new();
            MessageDelivery<FixtureEvent> delivery = ServiceBusQueueBroker<FixtureEvent>.CreateDelivery(receiver, FixtureMessage());
            await Assert.ThrowsExactlyAsync<IOException>(async () =>
            {
                await using (delivery)
                    await Task.FromException(new IOException("fixture"));
            });
            Assert.AreEqual(0, receiver.Attempts);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => delivery.AcknowledgeAsync());
            await using MessageDelivery<FixtureEvent> canceled = ServiceBusQueueBroker<FixtureEvent>.CreateDelivery(receiver, FixtureMessage());
            await Assert.ThrowsAsync<OperationCanceledException>(() => canceled.AcknowledgeAsync(new CancellationToken(true)));
            Assert.AreEqual(0, receiver.Attempts);
        }

        [TestMethod]
        public async Task FailedAcknowledgementIsNotRetriedByCleanupOrCaller()
        {
            Receiver receiver = new() { Fail = true };
            await using MessageDelivery<FixtureEvent> delivery = ServiceBusQueueBroker<FixtureEvent>.CreateDelivery(receiver, FixtureMessage());
            await Assert.ThrowsExactlyAsync<IOException>(() => delivery.AcknowledgeAsync());
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => delivery.AcknowledgeAsync());
            await delivery.DisposeAsync();
            Assert.AreEqual(1, receiver.Attempts);
        }

        private sealed class Broker : IMessagingBroker<FixtureEvent>
        {
            public readonly List<MessagingEntry<FixtureEvent>> Messages = [];
            public Task EnqueueAsync(IEnumerable<MessagingEntry<FixtureEvent>> messages, CancellationToken cancellationToken = default)
            {
                Messages.AddRange(messages);
                return Task.CompletedTask;
            }

            public Task<IEnumerable<MessagingEntry<FixtureEvent>>> PeekAsync(int? limit, CancellationToken cancellationToken = default)
                => throw new InvalidOperationException();
            public Task<MessagingEntry<FixtureEvent>?> DequeueAsync(TimeSpan? maxWaitTime = null, CancellationToken cancellationToken = default)
                => throw new InvalidOperationException();
            public Task<IEnumerable<MessagingEntry<FixtureEvent>>> DequeueAsync(int limit, TimeSpan? maxWaitTime = null, CancellationToken cancellationToken = default)
                => throw new InvalidOperationException();
        }

        private sealed class NeutralConsumer(IMessagePublisher<FixtureEvent> publisher)
        {
            public Task SendAsync(FixtureEvent value) => publisher.PublishAsync(value);
        }

        [TestMethod]
        public async Task SharedPublisherPreservesStableEventIdentityWithoutAdapterTypes()
        {
            Broker broker = new();
            NeutralConsumer consumer = new(new BrokerMessagePublisher<FixtureEvent>(broker));
            FixtureEvent value = new() { ID = "stable" };
            await consumer.SendAsync(value);
            await consumer.SendAsync(value);
            Assert.AreEqual(2, broker.Messages.Count);
            Assert.IsTrue(broker.Messages.All(x => x.ID == "stable"));
            Assert.IsTrue(broker.Messages.All(x => x.Value.ID == "stable"));
            Assert.IsFalse(typeof(IMessagePublisher<>).Assembly.GetReferencedAssemblies()
                .Any(x => x.Name!.StartsWith("Azure.", StringComparison.Ordinal)
                    || x.Name.StartsWith("Niobium.Messaging.", StringComparison.Ordinal)));
        }

        [TestMethod]
        public void MessagingRegistrationConfiguredIndependentlyPerCollection()
        {
            ServiceCollection first = new();
            ServiceCollection second = new();
            Niobium.Messaging.DependencyModule.AddMessaging(first, testMode: true);
            int firstCount = first.Count;
            Niobium.Messaging.DependencyModule.AddMessaging(first, testMode: true);
            Niobium.Messaging.DependencyModule.AddMessaging(second, testMode: true);
            Assert.AreEqual(firstCount, first.Count);
            Assert.AreEqual(firstCount, second.Count);
            Assert.IsTrue(second.Any(x => x.ServiceType == typeof(IManualMessagingReceiver<>)));

            ServiceCollection third = new();
            ServiceCollection fourth = new();
            Niobium.Messaging.ServiceBus.DependencyModule.AddMessaging(third);
            int count = third.Count;
            Niobium.Messaging.ServiceBus.DependencyModule.AddMessaging(fourth);
            Niobium.Messaging.ServiceBus.DependencyModule.AddMessaging(third);
            Assert.AreEqual(count, third.Count);
            Assert.AreEqual(count, fourth.Count);
            Assert.IsTrue(fourth.Any(x => x.ServiceType == typeof(IMessagePublisher<>)));
        }
    }
}
