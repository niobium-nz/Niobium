using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Azure.Messaging.ServiceBus;

namespace Niobium.Messaging.ServiceBus;

// Read-only raw evidence for a trusted application adapter. Do not serialize/log
// Body, Reason or identifiers from an untrusted payload. No lock/settlement API.
public sealed record ServiceBusDeadLetter(long SequenceNumber, string MessageIdSha256,
    ReadOnlyMemory<byte> Body, string? Reason, int DeliveryCount)
{
    public override string ToString() => nameof(ServiceBusDeadLetter);
}

public interface IServiceBusDeadLetterInspector
{
    string FullyQualifiedNamespace { get; }
    string QueueName { get; }
    Task<IReadOnlyList<ServiceBusDeadLetter>> PeekAsync(long fromSequenceNumber, int maximumMessages,
        CancellationToken cancellationToken = default);
}

// Explicitly constructed with an already authorized client and one exact queue.
// Never uses the ordinary broker's receiver cache (normal queue != DLQ).
// Caller owns the client and supplies a suitably scoped Data Receiver identity.
public sealed class ServiceBusDeadLetterInspector : IServiceBusDeadLetterInspector, IDeadLetterEvidenceReader
{
    public const int MaximumPage = 50;
    public const int MaximumBodyBytes = 256 * 1024;
    private readonly ServiceBusClient client;
    private readonly string queue;
    private readonly string namespaceName;
    private readonly string destination;
    private readonly string cursorScope;

    public ServiceBusDeadLetterInspector(ServiceBusClient client, string fullyQualifiedNamespace, string queueName)
        : this(client, fullyQualifiedNamespace, queueName, queueName) { }

    public ServiceBusDeadLetterInspector(ServiceBusClient client, string fullyQualifiedNamespace, string queueName,
        string logicalDestination)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (string.IsNullOrWhiteSpace(fullyQualifiedNamespace) || !fullyQualifiedNamespace.EndsWith(".servicebus.windows.net", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(client.FullyQualifiedNamespace, fullyQualifiedNamespace, StringComparison.OrdinalIgnoreCase)
            || queueName is not { Length: > 0 and <= 260 }
            || !queueName.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            throw new ArgumentException("Expected an exact authorized Service Bus namespace and queue.");
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalDestination);
        this.client = client;
        queue = queueName;
        namespaceName = fullyQualifiedNamespace;
        destination = logicalDestination;
        cursorScope = Hash($"{namespaceName.ToUpperInvariant()}|{queue}|{destination}");
    }

    public string FullyQualifiedNamespace => namespaceName;
    public string QueueName => queue;
    public string Destination => destination;

    async Task<DeadLetterPage> IDeadLetterInspector.PeekAsync(string? continuation, int maximumMessages,
        CancellationToken cancellationToken)
    {
        long start = continuation == null ? 0 : ParsePosition("v1.", continuation);
        IReadOnlyList<ServiceBusDeadLetter> observed = await PeekAsync(start, maximumMessages, cancellationToken);
        var messages = observed.Select(Map).ToArray();
        string? next = observed.Count == 0 ? continuation : Position("v1.", observed[^1].SequenceNumber + 1);
        return new DeadLetterPage(Array.AsReadOnly(messages), next);
    }

    public Task<DeadLetterMessage?> ReadEvidenceAsync(string evidenceReference, CancellationToken cancellationToken = default)
        => ReadLegacyEvidenceAsync(ParsePosition("e1.", evidenceReference), cancellationToken);

    /// <summary>Adapter-local bridge for existing trusted native-sequence records during migration.
    /// New records persist EvidenceReference. A peek after a removed record can return a later row;
    /// never treat that row as the requested evidence.</summary>
    public async Task<DeadLetterMessage?> ReadLegacyEvidenceAsync(long sequence, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ServiceBusDeadLetter> observed = await PeekAsync(sequence, 1, cancellationToken);
        return observed.Count == 1 && observed[0].SequenceNumber == sequence ? Map(observed[0]) : null;
    }

    private DeadLetterMessage Map(ServiceBusDeadLetter row)
    {
        bool omitted = row.Body.Length > MaximumBodyBytes;
        string reference = Position("e1.", row.SequenceNumber);
        return new DeadLetterMessage(Hash(reference), reference,
            row.MessageIdSha256, omitted ? ReadOnlyMemory<byte>.Empty : row.Body, row.Body.Length, omitted,
            row.Reason, row.DeliveryCount);
    }

    private string Position(string kind, long sequence)
        => kind + cursorScope + "." + sequence.ToString(CultureInfo.InvariantCulture);

    private long ParsePosition(string kind, string token)
    {
        string prefix = kind + cursorScope + ".";
        if (token == null || token.Length > 100 || !token.StartsWith(prefix, StringComparison.Ordinal)
            || !long.TryParse(token.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long start)
            || start == long.MaxValue)
            throw new ArgumentException("Invalid dead-letter position for this destination.", nameof(token));
        return start;
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public async Task<IReadOnlyList<ServiceBusDeadLetter>> PeekAsync(long fromSequenceNumber, int maximumMessages,
        CancellationToken cancellationToken = default)
    {
        if (fromSequenceNumber < 0 || maximumMessages is < 1 or > MaximumPage)
            throw new ArgumentOutOfRangeException(nameof(maximumMessages));
        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        await using ServiceBusReceiver receiver = client.CreateReceiver(queue, new ServiceBusReceiverOptions
        {
            SubQueue = SubQueue.DeadLetter,
            ReceiveMode = ServiceBusReceiveMode.PeekLock,
            PrefetchCount = 0
        });
        if (!string.Equals(receiver.FullyQualifiedNamespace, namespaceName, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(receiver.EntityPath, queue + "/$DeadLetterQueue", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected Service Bus dead-letter receiver identity.");
        var rows = await receiver.PeekMessagesAsync(maximumMessages, fromSequenceNumber, deadline.Token);
        if (rows.Count > maximumMessages)
            throw new InvalidDataException("Service Bus returned an oversized peek page.");
        List<ServiceBusDeadLetter> result = [];
        long minimum = fromSequenceNumber;
        foreach (var row in rows)
        {
            if (row.SequenceNumber < minimum || row.SequenceNumber == long.MaxValue || row.DeliveryCount < 0
                || string.IsNullOrWhiteSpace(row.MessageId) || row.MessageId.Length > 128)
                throw new InvalidDataException("Malformed Service Bus dead-letter metadata.");
            minimum = row.SequenceNumber + 1;
            // The SDK already owns this buffered body; do not allocate another
            // unbounded array. Accept at most the Basic message size for parsing
            // at the application boundary; oversize is preserved as malformed.
            ReadOnlyMemory<byte> body = row.Body.ToMemory();
            result.Add(new(row.SequenceNumber, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(row.MessageId))),
                body, row.DeadLetterReason, row.DeliveryCount));
        }
        return result.AsReadOnly();
    }
}
