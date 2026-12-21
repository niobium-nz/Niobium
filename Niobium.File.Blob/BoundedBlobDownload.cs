using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Niobium.File.Blob
{
    internal static class BoundedBlobDownload
    {
        public static async Task<Stream?> ReadAsync(BlobClient blob, int maximumBytes, CancellationToken cancellationToken)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
            cancellationToken.ThrowIfCancellationRequested();
            Response<BlobProperties> metadata;
            try
            {
                metadata = await blob.GetPropertiesAsync(cancellationToken: cancellationToken);
            }
            catch (RequestFailedException error) when (error.Status == 404
                && error.ErrorCode is "BlobNotFound" or "ContainerNotFound")
            {
                return null;
            }

            BlobProperties snapshot = metadata.Value;
            long length = snapshot.ContentLength;
            if (length < 0 || length > maximumBytes)
            {
                throw new InvalidDataException("Blob length exceeds the configured download limit.");
            }

            ETag version = snapshot.ETag;
            if (version == default)
            {
                throw new InvalidDataException("Blob version was not provided.");
            }

            BlobDownloadOptions download = new() { Conditions = new BlobRequestConditions { IfMatch = version } };
            Response<BlobDownloadStreamingResult> response = await blob.DownloadStreamingAsync(download, cancellationToken);
            await using Stream content = response.Value.Content;
            if (response.Value.Details.ETag != version || response.Value.Details.ContentLength != length)
            {
                throw new InvalidDataException("Blob metadata changed during download.");
            }

            byte[] bytes = new byte[(int)length];
            await content.ReadExactlyAsync(bytes, cancellationToken);
            int trailing = await content.ReadAsync(new byte[1], cancellationToken);
            if (trailing != 0)
            {
                throw new InvalidDataException("Blob length changed during download.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new MemoryStream(bytes, writable: true);
        }
    }
}
