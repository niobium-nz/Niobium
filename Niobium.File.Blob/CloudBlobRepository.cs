using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Options;
using System.Runtime.CompilerServices;

namespace Niobium.File.Blob
{
    internal sealed class CloudBlobRepository(AzureBlobClientFactory clientFactory, IOptions<StorageBlobOptions> options) : IFileService
    {
        public async IAsyncEnumerable<string> GetPartitionsAsync(string? prefix = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            BlobServiceClient client = await clientFactory.CreateClientAsync(cancellationToken);
            AsyncPageable<BlobContainerItem> containers = client.GetBlobContainersAsync(prefix: prefix, cancellationToken: cancellationToken);
            await foreach (BlobContainerItem container in containers)
            {
                yield return container.Name;
            }
        }

        public async IAsyncEnumerable<string> ListAsync(string partition, string? prefix = null, bool createIfNotExist = true, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            BlobContainerClient container = await GetBlobContainerAsync(FilePermissions.List, partition, createIfNotExist, cancellationToken);
            AsyncPageable<BlobItem> blobs = container.GetBlobsAsync(new GetBlobsOptions { Prefix = prefix }, cancellationToken: cancellationToken);
            await foreach (BlobItem blob in blobs)
            {
                yield return blob.Name;
            }
        }

        public async Task<Stream?> GetAsync(string partition, string filename, bool createIfNotExist = true, CancellationToken cancellationToken = default)
        {
            int? maximum = options.Value.MaximumDownloadBytes;
            if (maximum is <= 0)
            {
                throw new InvalidOperationException("MaximumDownloadBytes must be positive when configured.");
            }

            if (!filename.StartsWith('/'))
            {
                filename = $"/{filename}";
            }

            FilePermissions permission = FilePermissions.Read;
            if (createIfNotExist)
            {
                permission |= FilePermissions.Create;
            }

            BlobContainerClient container = await GetBlobContainerAsync(permission, partition, createIfNotExist, cancellationToken);
            BlobClient blob = container.GetBlobClient(filename);
            if (maximum is int limit)
            {
                return await BoundedBlobDownload.ReadAsync(blob, limit, cancellationToken);
            }

            Response<bool> exist = await blob.ExistsAsync(cancellationToken);
            if (!exist.Value)
            {
                return null;
            }

            Response<BlobDownloadStreamingResult> response = await blob.DownloadStreamingAsync(cancellationToken: cancellationToken);
            if (!response.HasValue)
            {
                return null;
            }

            MemoryStream ms = new();
            await response.Value.Content.CopyToAsync(ms, cancellationToken);
            ms.Seek(0, SeekOrigin.Begin);
            return ms;
        }

        public async Task PutAsync(string partition, string filename, Stream stream, bool replaceIfExist = false, IDictionary<string, string>? tags = null, bool createIfNotExist = true, CancellationToken cancellationToken = default)
        {
            if (!filename.StartsWith('/'))
            {
                filename = $"/{filename}";
            }

            if (stream.CanSeek)
            {
                stream.Seek(0, SeekOrigin.Begin);
            }

            BlobContainerClient container = await GetBlobContainerAsync(FilePermissions.Write, partition, createIfNotExist, cancellationToken);
            BlobClient blob = container.GetBlobClient(filename);
            await blob.UploadAsync(stream, overwrite: replaceIfExist, cancellationToken: cancellationToken);
            if (tags != null)
            {
                await blob.SetTagsAsync(tags, cancellationToken: cancellationToken);
            }
        }

        public async Task TagAsync(string partition, string filename, IDictionary<string, string> tags, CancellationToken cancellationToken = default)
        {
            if (!filename.StartsWith('/'))
            {
                filename = $"/{filename}";
            }

            if (tags.Any())
            {
                BlobContainerClient container = await GetBlobContainerAsync(FilePermissions.Write, partition, false, cancellationToken);
                if (await container.ExistsAsync(cancellationToken))
                {
                    BlobClient blob = container.GetBlobClient(filename);
                    if (await blob.ExistsAsync(cancellationToken))
                    {
                        await blob.SetTagsAsync(tags, cancellationToken: cancellationToken);
                    }
                }
            }

        }

        public async Task DeleteAsync(string partition, IEnumerable<string> filename, bool ignoreIfNotExist = true, bool createIfNotExist = true, CancellationToken cancellationToken = default)
        {
            BlobContainerClient container = await GetBlobContainerAsync(FilePermissions.Delete, partition, createIfNotExist, cancellationToken);
            foreach (string blobName in filename)
            {
                string path = blobName;

                if (!path.StartsWith('/'))
                {
                    path = $"/{path}";
                }

                if (ignoreIfNotExist)
                {
                    await container.DeleteBlobIfExistsAsync(path, cancellationToken: cancellationToken);
                }
                else
                {
                    await container.DeleteBlobAsync(path, cancellationToken: cancellationToken);
                }
            }
        }

        private async Task<BlobContainerClient> GetBlobContainerAsync(FilePermissions permission, string partition, bool createIfNotExist, CancellationToken cancellationToken)
        {
            BlobServiceClient client = await clientFactory.CreateClientAsync([permission], partition, cancellationToken);
            BlobContainerClient container = client.GetBlobContainerClient(partition);
            if (createIfNotExist)
            {
                await container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
            }

            return container;
        }
    }
}
