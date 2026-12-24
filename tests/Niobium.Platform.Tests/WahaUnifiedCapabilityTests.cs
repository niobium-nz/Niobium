using Microsoft.Extensions.DependencyInjection;
using Niobium.WhatsApp.Waha;

namespace Niobium.Platform.Tests;

[TestClass]
public sealed class WahaUnifiedCapabilityTests
{
    private const string Key = "fictional-unified-key";
    private const string Slot = "im-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [TestMethod]
    [DataRow("reader")]
    [DataRow("sender")]
    [DataRow("receipt")]
    [DataRow("admin")]
    [DataRow("reader-history")]
    [DataRow("target-history")]
    [DataRow("invitation")]
    public void InvitationOwnsAnExclusiveRuntimeInEitherRegistrationOrder(string capability)
    {
        var invitationFirst = new ServiceCollection().AddWahaExistingLinkInvitation(Key, Slot);
        int firstCount = invitationFirst.Count;
        Assert.ThrowsExactly<InvalidOperationException>(() => Add(invitationFirst, capability));
        Assert.AreEqual(firstCount, invitationFirst.Count, "Rejected registration changed the owning runtime.");

        var capabilityFirst = new ServiceCollection();
        Add(capabilityFirst, capability);
        int secondCount = capabilityFirst.Count;
        Assert.ThrowsExactly<InvalidOperationException>(() => capabilityFirst.AddWahaExistingLinkInvitation(Key, Slot));
        Assert.AreEqual(secondCount, capabilityFirst.Count, "Rejected invitation changed the owning runtime.");
    }

    [TestMethod]
    [DataRow("reader-history")]
    [DataRow("target-history")]
    public void GroupAdminCannotAcquireEitherRetainedHistoryCapabilityInEitherOrder(string capability)
    {
        var adminFirst = new ServiceCollection().AddWahaGroupAdmin(Key);
        Assert.ThrowsExactly<InvalidOperationException>(() => Add(adminFirst, capability));

        var historyFirst = new ServiceCollection();
        Add(historyFirst, capability);
        Assert.ThrowsExactly<InvalidOperationException>(() => historyFirst.AddWahaGroupAdmin(Key));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SameOwningHistoryRoleRemainsOptInAlongsideItsOrdinaryClient(bool historyFirst)
    {
        IServiceCollection reader = new ServiceCollection();
        IServiceCollection sender = new ServiceCollection();
        if (historyFirst)
        {
            reader.AddWahaRetainedReaderHistory(Key).AddWahaReader(Key);
            sender.AddWahaRetainedTargetHistory(Key).AddWahaReceiptSender(Key);
        }
        else
        {
            reader.AddWahaReader(Key).AddWahaRetainedReaderHistory(Key);
            sender.AddWahaReceiptSender(Key).AddWahaRetainedTargetHistory(Key);
        }

        using ServiceProvider readerProvider = reader.BuildServiceProvider();
        using ServiceProvider senderProvider = sender.BuildServiceProvider();
        Assert.IsNotNull(readerProvider.GetRequiredService<IWahaReader>());
        var inbound = readerProvider.GetRequiredService<IWahaRetainedReaderHistory>();
        Assert.IsFalse(inbound is IWahaReader || inbound is IWahaSender || inbound is IWahaExistingLinkInvitation);
        Assert.IsNull(readerProvider.GetService<IWahaRetainedTargetHistory>());
        Assert.IsNull(readerProvider.GetService<IWahaExistingLinkInvitation>());

        Assert.IsNotNull(senderProvider.GetRequiredService<IWahaSender>());
        Assert.IsNotNull(senderProvider.GetRequiredService<IWahaReceiptSender>());
        var outbound = senderProvider.GetRequiredService<IWahaRetainedTargetHistory>();
        Assert.IsFalse(outbound is IWahaReader || outbound is IWahaSender || outbound is IWahaExistingLinkInvitation);
        Assert.IsNull(senderProvider.GetService<IWahaRetainedReaderHistory>());
        Assert.IsNull(senderProvider.GetService<IWahaExistingLinkInvitation>());
    }

    [TestMethod]
    public void InvitationDoesNotExposeGeneralOrHistoryOperations()
    {
        using var provider = new ServiceCollection().AddWahaExistingLinkInvitation(Key, Slot).BuildServiceProvider();
        var invitation = provider.GetRequiredService<IWahaExistingLinkInvitation>();
        Assert.IsFalse(invitation is IWahaSession || invitation is IWahaSender || invitation is IWahaReceiptSender
            || invitation is IWahaReader || invitation is IWahaGroupAdmin
            || invitation is IWahaRetainedReaderHistory || invitation is IWahaRetainedTargetHistory);
        Assert.IsNull(provider.GetService<IWahaSender>());
        Assert.IsNull(provider.GetService<IWahaRetainedReaderHistory>());
        Assert.IsNull(provider.GetService<IWahaRetainedTargetHistory>());
    }

    private static void Add(IServiceCollection services, string capability)
    {
        _ = capability switch
        {
            "reader" => services.AddWahaReader(Key),
            "sender" => services.AddWahaSender(Key),
            "receipt" => services.AddWahaReceiptSender(Key),
            "admin" => services.AddWahaGroupAdmin(Key),
            "reader-history" => services.AddWahaRetainedReaderHistory(Key),
            "target-history" => services.AddWahaRetainedTargetHistory(Key),
            "invitation" => services.AddWahaExistingLinkInvitation(Key, Slot),
            _ => throw new ArgumentOutOfRangeException(nameof(capability))
        };
    }
}
