namespace Niobium.WhatsApp.Waha
{
    // Additive API: the existing IWahaSender methods retain their v5.0.104 signatures.
    // A returned receipt confirms acceptance of this operation by the pinned NOWEB
    // sender; it is not a receipt from any receiving device.
    public interface IWahaReceiptSender : IWahaSender
    {
        Task<WahaSendReceipt> SendTextWithReceiptAsync(string group, string text, CancellationToken token = default);
        Task<WahaSendReceipt> SendImageWithReceiptAsync(string group, WahaImage image, string caption, CancellationToken token = default);
    }

    public sealed class WahaSendReceipt
    {
        internal WahaSendReceipt(string providerIdentitySha256) => ProviderIdentitySha256 = providerIdentitySha256;

        // Stable for the same validated group and opaque provider message key;
        // scoped to the separately verified owning session, never to content.
        public string ProviderIdentitySha256 { get; }
    }
}
