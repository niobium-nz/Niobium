using Azure.Messaging.ServiceBus;
using Niobium.Messaging;
using Niobium.Messaging.ServiceBus;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class ServiceBusDeadLetterInspectorTests
{
    private const string Host = "fixture.servicebus.windows.net";
    private const string Queue = "dispatchpostcommand";

    private sealed class FixtureClient : ServiceBusClient
    {
        public FixtureReceiver Receiver = new();
        public int Opens;
        public override string FullyQualifiedNamespace => Host;
        public override ServiceBusReceiver CreateReceiver(string queueName, ServiceBusReceiverOptions options)
        {
            Opens++;
            Assert.AreEqual(Queue, queueName);
            Assert.AreEqual(SubQueue.DeadLetter, options.SubQueue);
            Assert.AreEqual(ServiceBusReceiveMode.PeekLock, options.ReceiveMode);
            Assert.AreEqual(0, options.PrefetchCount);
            return Receiver;
        }
    }

    private sealed class FixtureReceiver : ServiceBusReceiver
    {
        public override string FullyQualifiedNamespace => Host;
        public override string EntityPath => Path;
        public string Path = Queue + "/$DeadLetterQueue";
        public int Peeks;
        public int Closes;
        public int Count;
        public long? Cursor;
        public IReadOnlyList<ServiceBusReceivedMessage> Rows = [];
        public override Task<IReadOnlyList<ServiceBusReceivedMessage>> PeekMessagesAsync(int maxMessages,
            long? fromSequenceNumber = null, CancellationToken cancellationToken = default)
        {
            Peeks++;
            Count = maxMessages;
            Cursor = fromSequenceNumber;
            Assert.IsTrue(cancellationToken.CanBeCanceled);
            return Task.FromResult(Rows);
        }
        public override ValueTask DisposeAsync() { Closes++; return ValueTask.CompletedTask; }
    }

    private static ServiceBusReceivedMessage Message(long sequence, string id = "fictional-original-message")
        => ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("fixture"),
            messageId: id, sequenceNumber: sequence, deliveryCount: 10,
            properties: new Dictionary<string, object> { ["DeadLetterReason"] = "MaxDeliveryCountExceeded" });

    [TestMethod]
    public async Task ExactDeadLetterSubqueueAndInclusiveCursorWithoutSettlement()
    {
        var client = new FixtureClient();
        client.Receiver.Rows = [Message(21), Message(24, "other")];
        var inspector = new ServiceBusDeadLetterInspector(client, Host, Queue);
        var rows = await inspector.PeekAsync(20, 2);
        Assert.AreEqual(20L, client.Receiver.Cursor);
        Assert.AreEqual(2, client.Receiver.Count);
        Assert.AreEqual(1, client.Receiver.Closes);
        Assert.AreEqual(21L, rows[0].SequenceNumber);
        Assert.AreEqual(10, rows[0].DeliveryCount);
        Assert.AreEqual(64, rows[0].MessageIdSha256.Length);
        Assert.AreNotEqual(rows[0].MessageIdSha256, rows[1].MessageIdSha256);
        Assert.IsFalse(rows[0].ToString().Contains("fixture", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task NeutralInspectionResumesWithinExactLogicalDestination()
    {
        var client = new FixtureClient();
        client.Receiver.Rows = [Message(21), Message(24, "other")];
        IDeadLetterInspector inspector = new ServiceBusDeadLetterInspector(client, Host, Queue, "dispatch");
        Assert.AreEqual("dispatch", inspector.Destination);
        DeadLetterPage first = await inspector.PeekAsync(null, 5);
        Assert.AreEqual(2, first.Messages.Count);
        Assert.IsNotNull(first.Continuation);
        Assert.AreNotEqual(first.Messages[0].EvidenceId, first.Messages[1].EvidenceId);
        Assert.IsFalse(first.ToString().Contains("fixture", StringComparison.Ordinal));
        client.Receiver.Rows = [];
        DeadLetterPage second = await inspector.PeekAsync(first.Continuation, 5);
        Assert.AreEqual(25L, client.Receiver.Cursor);
        Assert.AreEqual(first.Continuation, second.Continuation);
        Assert.AreEqual(0, second.Messages.Count);

        IDeadLetterInspector other = new ServiceBusDeadLetterInspector(client, Host, Queue, "other");
        int calls = client.Receiver.Peeks;
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => other.PeekAsync(first.Continuation, 5));
        Assert.AreEqual(calls, client.Receiver.Peeks);
    }

    [TestMethod]
    public async Task NeutralEvidenceRereadRequiresExactRowAndSource()
    {
        var client = new FixtureClient();
        client.Receiver.Rows = [Message(21)];
        var native = new ServiceBusDeadLetterInspector(client, Host, Queue, "dispatch");
        IDeadLetterEvidenceReader inspector = native;
        DeadLetterPage page = await inspector.PeekAsync(null, 3);
        var recorded = page.Messages.Single();
        Assert.AreNotEqual(recorded.EvidenceReference, page.Continuation);
        var readback = await inspector.ReadEvidenceAsync(recorded.EvidenceReference);
        Assert.IsNotNull(readback);
        Assert.AreEqual(recorded.EvidenceId, readback.EvidenceId);
        Assert.AreEqual(recorded.MessageIdSha256, readback.MessageIdSha256);
        Assert.AreEqual(21L, client.Receiver.Cursor);
        Assert.AreEqual(recorded.EvidenceReference, (await native.ReadLegacyEvidenceAsync(21))?.EvidenceReference);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => inspector.ReadEvidenceAsync(page.Continuation!));
        IDeadLetterEvidenceReader other = new ServiceBusDeadLetterInspector(client, Host, Queue, "other");
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => other.ReadEvidenceAsync(recorded.EvidenceReference));

        client.Receiver.Rows = [Message(22)];
        Assert.IsNull(await inspector.ReadEvidenceAsync(recorded.EvidenceReference));
        Assert.IsNull(await native.ReadLegacyEvidenceAsync(21));
        client.Receiver.Rows = [];
        Assert.IsNull(await inspector.ReadEvidenceAsync(recorded.EvidenceReference));
    }

    [TestMethod]
    public async Task NeutralInspectionReportsOversizeWithoutReturningItsBody()
    {
        var client = new FixtureClient();
        int size = ServiceBusDeadLetterInspector.MaximumBodyBytes + 1;
        client.Receiver.Rows = [ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromBytes(new byte[size]), messageId: "oversize", sequenceNumber: 1, deliveryCount: 8)];
        IDeadLetterInspector inspector = new ServiceBusDeadLetterInspector(client, Host, Queue);
        var row = (await inspector.PeekAsync(null, 1)).Messages.Single();
        Assert.IsTrue(row.BodyOmitted);
        Assert.AreEqual(size, row.BodyLength);
        Assert.IsTrue(row.Body.IsEmpty);
    }

    private sealed class NoNetworkCredential : Azure.Core.TokenCredential
    {
        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new AssertFailedException("No credential request is expected.");
        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new AssertFailedException("No credential request is expected.");
    }

    [TestMethod]
    public async Task RealSdkConstructsExactSubqueuePathWithoutConnecting()
    {
        await using var client = new ServiceBusClient(Host, new NoNetworkCredential());
        await using var receiver = client.CreateReceiver(Queue, new ServiceBusReceiverOptions
        {
            SubQueue = SubQueue.DeadLetter, ReceiveMode = ServiceBusReceiveMode.PeekLock, PrefetchCount = 0
        });
        Assert.AreEqual(Host, receiver.FullyQualifiedNamespace);
        Assert.AreEqual(Queue + "/$DeadLetterQueue", receiver.EntityPath, ignoreCase: true);
    }

    [TestMethod]
    public async Task ScopeAndInvalidSequenceFailClosed()
    {
        var client = new FixtureClient();
        Assert.ThrowsExactly<ArgumentException>(() => new ServiceBusDeadLetterInspector(client, "other.servicebus.windows.net", Queue));
        Assert.ThrowsExactly<ArgumentException>(() => new ServiceBusDeadLetterInspector(client, Host, Queue + "/$DeadLetterQueue"));
        var inspector = new ServiceBusDeadLetterInspector(client, Host, Queue);
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => inspector.PeekAsync(0, 51));
        Assert.AreEqual(0, client.Opens);
        client.Receiver.Path = Queue;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => inspector.PeekAsync(0, 1));
        Assert.AreEqual(0, client.Receiver.Peeks);
        client.Receiver.Path = Queue + "/$DeadLetterQueue";
        client.Receiver.Rows = [Message(21), Message(21)];
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => inspector.PeekAsync(0, 2));
    }
}
