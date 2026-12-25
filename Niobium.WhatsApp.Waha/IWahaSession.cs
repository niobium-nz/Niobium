namespace Niobium.WhatsApp.Waha
{
    public enum WahaSessionState
    {
        Unavailable,
        Missing,
        Stopped,
        Starting,
        ScanQrCode,
        Working,
        Failed
    }

    public interface IWahaSession
    {
        Task VerifyRuntimeAsync(CancellationToken token = default);
        Task<WahaSessionState> GetStatusAsync(CancellationToken token = default);
        Task<byte[]> GetQrPngAsync(CancellationToken token = default);
        Task CreateStoppedAsync(CancellationToken token = default);
        Task StartAsync(CancellationToken token = default);
        Task StopAsync(CancellationToken token = default);
    }

    public interface IWahaSender : IWahaSession
    {
        Task SendTextAsync(string group, string text, CancellationToken token = default);
        Task SendImageAsync(string group, WahaImage image, string caption, CancellationToken token = default);
    }

    // Optional metadata-only capability implemented by the existing Reader.
    // A status without verified provider identity is not account evidence.
    public sealed record WahaReaderSessionObservation(WahaSessionState State, bool AccountVerified);

    public interface IWahaReaderSessionEvidence
    {
        Task<WahaReaderSessionObservation> ObserveAccountAsync(string expectedFingerprint, CancellationToken token = default);
    }

    public interface IWahaReader : IWahaSession
    {
        WahaMessage? ReadMessage(ReadOnlyMemory<byte> json, string expectedGroup);
        Task<WahaImage> DownloadImageAsync(WahaMessage message, CancellationToken token = default);
    }

    public sealed class WahaException : Exception
    {
        internal WahaException() : base("WAHA did not confirm the requested operation.") { }
    }
}
