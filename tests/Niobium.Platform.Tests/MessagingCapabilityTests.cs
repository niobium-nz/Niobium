using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Niobium.Identity;
using System.Text.Json;
using Niobium.Messaging;
using Niobium.Messaging.ServiceBus;

namespace Niobium.Platform.Tests
{
    [TestClass]
    public sealed class MessagingCapabilityTests
    {
        public sealed class FixtureEvent : DomainEvent { }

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

        private sealed class Sender : ServiceBusSender
        {
            public List<ServiceBusMessage> Messages { get; } = [];
            public Action? OnSend { get; set; }
            public bool Fail { get; set; }

            public override Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Messages.Add(message);
                OnSend?.Invoke();
                return Fail ? Task.FromException(new IOException("fixture send failure")) : Task.CompletedTask;
            }
        }

        private sealed class SendFixture
        {
            public Sender Link { get; } = new();
            public int Acquisitions { get; private set; }
            private readonly Lazy<IAuthenticator> unavailableAuthenticator = new(() => throw new InvalidOperationException("Fictional optional authenticator unavailable."));

            public Task EnqueueAsync(IEnumerable<MessagingEntry<FixtureEvent>> entries, CancellationToken token = default)
                => ServiceBusQueueBroker<FixtureEvent>.EnqueueCoreAsync(entries, cancellation =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    Acquisitions++;
                    return Task.FromResult(new AuthenticationBasedQueueFactory.ClientLease<ServiceBusSender>(Link));
                }, unavailableAuthenticator, token);
        }

        [TestMethod]
        public async Task OutgoingSdkEnvelopePreservesNullDefaultAndExplicitLifetime()
        {
            SendFixture fixture = new();
            MessagingEntry<FixtureEvent> ordinary = new() { ID = "ordinary", Value = new FixtureEvent { ID = "body-1" } };
            DateTimeOffset schedule = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
            MessagingEntry<FixtureEvent> expiring = new()
            {
                ID = "stable-operation", Value = new FixtureEvent { ID = "body-2" },
                TimeToLive = TimeSpan.FromMinutes(10) + TimeSpan.FromTicks(9999), Schedule = schedule,
            };
            await fixture.EnqueueAsync([ordinary, expiring]);
            Assert.AreEqual(1, fixture.Acquisitions);
            Assert.AreEqual(2, fixture.Link.Messages.Count);
            ServiceBusMessage first = fixture.Link.Messages[0];
            ServiceBusMessage second = fixture.Link.Messages[1];
            Assert.IsNull(first.GetRawAmqpMessage().Header.TimeToLive);
            Assert.AreEqual(TimeSpan.FromMinutes(10), second.GetRawAmqpMessage().Header.TimeToLive);
            Assert.AreEqual(TimeSpan.FromMinutes(10), second.TimeToLive);
            Assert.AreEqual(schedule, second.ScheduledEnqueueTime);
            foreach ((MessagingEntry<FixtureEvent> entry, ServiceBusMessage native) in new[] { (ordinary, first), (expiring, second) })
            {
                Assert.AreEqual(entry.ID, native.MessageId);
                Assert.AreEqual(entry.Body, native.Body.ToString());
                Assert.AreEqual("application/json", native.ContentType);
                Assert.AreEqual(entry.Type, native.ApplicationProperties["Content-Type"]);
            }
            Assert.IsNull(ordinary.TimeToLive);
            Assert.AreEqual(TimeSpan.FromMinutes(10) + TimeSpan.FromTicks(9999), expiring.TimeToLive);
        }

        [TestMethod]
        public async Task EmptySequenceRetainsExistingAcquisitionWithoutSend()
        {
            SendFixture fixture = new();
            await fixture.EnqueueAsync([]);
            Assert.AreEqual(1, fixture.Acquisitions);
            Assert.AreEqual(0, fixture.Link.Messages.Count);
        }

        [TestMethod]
        public async Task NeutralAndProviderLifetimeLimitsFailBeforeAcquisitionAndDoNotWiden()
        {
            MessagingEntry<FixtureEvent> entry = new() { ID = "", Body = "{}" };
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => entry.TimeToLive = TimeSpan.Zero);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => entry.TimeToLive = TimeSpan.FromTicks(-1));
            Assert.IsNull(entry.TimeToLive);

            SendFixture fixture = new();
            long maximumTicks = (long)uint.MaxValue * TimeSpan.TicksPerMillisecond;
            foreach (TimeSpan invalid in new[] { TimeSpan.FromTicks(1), TimeSpan.FromTicks(maximumTicks + 1), TimeSpan.MaxValue })
            {
                entry.TimeToLive = invalid;
                await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => fixture.EnqueueAsync([entry]));
                Assert.AreEqual("", entry.ID);
            }
            Assert.AreEqual(0, fixture.Acquisitions);
            Assert.AreEqual(0, fixture.Link.Messages.Count);

            entry.TimeToLive = TimeSpan.FromTicks(maximumTicks);
            await fixture.EnqueueAsync([entry]);
            Assert.AreEqual(1, fixture.Acquisitions);
            Assert.AreEqual(TimeSpan.FromTicks(maximumTicks), fixture.Link.Messages.Single().TimeToLive);
            Assert.IsFalse(string.IsNullOrWhiteSpace(entry.ID));
        }

        [TestMethod]
        public async Task SequentialBatchFailureAndApplicationRetryPreserveEarlierSendsAndStableId()
        {
            SendFixture fixture = new();
            MessagingEntry<FixtureEvent> first = new() { ID = "first", TimeToLive = TimeSpan.FromSeconds(20) };
            MessagingEntry<FixtureEvent> invalid = new() { ID = "later", TimeToLive = TimeSpan.FromTicks(1) };
            await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => fixture.EnqueueAsync([first, invalid]));
            Assert.AreEqual(1, fixture.Acquisitions);
            Assert.AreEqual(1, fixture.Link.Messages.Count);
            Assert.AreEqual("first", fixture.Link.Messages[0].MessageId);
            Assert.AreEqual(TimeSpan.FromSeconds(20), fixture.Link.Messages[0].TimeToLive);

            fixture.Link.Fail = true;
            await Assert.ThrowsExactlyAsync<IOException>(() => fixture.EnqueueAsync([first]));
            Assert.AreEqual(2, fixture.Link.Messages.Count);
            fixture.Link.Fail = false;
            first.TimeToLive = TimeSpan.FromSeconds(7);
            await fixture.EnqueueAsync([first]);
            Assert.AreEqual(3, fixture.Link.Messages.Count);
            Assert.IsTrue(fixture.Link.Messages.All(message => message.MessageId == "first"));
            Assert.AreEqual(TimeSpan.FromSeconds(7), fixture.Link.Messages[2].TimeToLive);
            Assert.AreEqual(TimeSpan.FromSeconds(20), fixture.Link.Messages[1].TimeToLive);
        }

        [TestMethod]
        public async Task CancellationBeforeAcquisitionAndBetweenItemsPreventsFurtherSend()
        {
            SendFixture fixture = new();
            MessagingEntry<FixtureEvent> one = new() { ID = "one", TimeToLive = TimeSpan.FromSeconds(1) };
            MessagingEntry<FixtureEvent> two = new() { ID = "two", TimeToLive = TimeSpan.FromSeconds(2) };
            await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.EnqueueAsync([one], new CancellationToken(true)));
            Assert.AreEqual(0, fixture.Acquisitions);

            using CancellationTokenSource cancellation = new();
            fixture.Link.OnSend = cancellation.Cancel;
            await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.EnqueueAsync([one, two], cancellation.Token));
            Assert.AreEqual(1, fixture.Acquisitions);
            Assert.AreEqual(1, fixture.Link.Messages.Count);
        }

        [TestMethod]
        public async Task LifetimeOmittedFromLegacyJsonAndReceiptsDoNotRenewIt()
        {
            MessagingEntry<FixtureEvent> value = new() { ID = "stable", Value = new FixtureEvent { ID = "body" } };
            using JsonDocument omitted = JsonDocument.Parse(JsonSerializer.Serialize(value));
            Assert.IsFalse(omitted.RootElement.TryGetProperty(nameof(MessagingEntry<FixtureEvent>.TimeToLive), out _));
            value.TimeToLive = TimeSpan.FromSeconds(12);
            string json = JsonSerializer.Serialize(value);
            Assert.AreEqual(TimeSpan.FromSeconds(12), JsonSerializer.Deserialize<MessagingEntry<FixtureEvent>>(json)!.TimeToLive);

            ServiceBusReceivedMessage received = ServiceBusModelFactory.ServiceBusReceivedMessage(
                body: BinaryData.FromString("{}"), messageId: "received", contentType: "application/json",
                timeToLive: TimeSpan.FromMinutes(5));
            await using MessageDelivery<FixtureEvent> delivery = ServiceBusQueueBroker<FixtureEvent>.CreateDelivery(new Receiver(), received);
            Assert.IsNull(delivery.Entry.TimeToLive);
            Assert.IsTrue(received.TryParse(out MessagingEntry<FixtureEvent>? peek));
            Assert.IsNull(peek.TimeToLive);
        }

        private sealed class LogProbe : ILoggerProvider
        {
            public int Writes;
            public ILogger CreateLogger(string categoryName) => new ProbeLogger(this);
            public void Dispose() { }
            private sealed class ProbeLogger(LogProbe parent) : ILogger
            {
                public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
                public bool IsEnabled(LogLevel logLevel) => true;
                public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                    Func<TState, Exception?, string> formatter) => parent.Writes++;
            }
        }

        [TestMethod]
        public async Task DevelopmentBrokerRejectsExplicitLifetimeWithoutLoggingThatEntry()
        {
            ServiceCollection services = new();
            LogProbe log = new();
            services.AddLogging(builder => builder.AddProvider(log));
            Niobium.Messaging.DependencyModule.AddMessaging(services, testMode: true);
            await using ServiceProvider provider = services.BuildServiceProvider();
            IMessagingBroker<FixtureEvent> broker = provider.GetRequiredService<IMessagingBroker<FixtureEvent>>();
            MessagingEntry<FixtureEvent> ordinary = new();
            MessagingEntry<FixtureEvent> explicitLifetime = new() { TimeToLive = TimeSpan.FromSeconds(2) };
            await Assert.ThrowsExactlyAsync<NotSupportedException>(() => broker.EnqueueAsync([explicitLifetime]));
            Assert.AreEqual(0, log.Writes);
            await broker.EnqueueAsync([ordinary]);
            Assert.AreEqual(1, log.Writes);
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
