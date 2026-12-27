# Niobium.File.Blob

Niobium.File.Blob provides Azure Blob Storage integration for file storage and retrieval in .NET applications. It enables secure, scalable, and efficient file operations using Azure's cloud storage, and is designed for use with Niobium.File abstractions.

## What is this project about?
- Implements file storage and retrieval using Azure Blob Storage.
- Provides services for uploading, downloading, and managing files in the cloud.
- Integrates with Niobium.File for shared contracts and extensibility.
- Suitable for web, Blazor, and server-side .NET applications needing cloud file storage.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.File.Blob
```

### 2. Configure a server endpoint

```csharp
using Niobium.File.Blob;

builder.Services.AddFile(options =>
{
    options.FullyQualifiedDomainName = "example.blob.core.windows.net";
    options.MaximumDownloadBytes = 1024 * 1024;
});
```

The limit is per buffered read. The default is unlimited. The configured server path uses `DefaultAzureCredential`.

### 3. Use the file service

Inject `IFileService`. The partition is the container, and individual blob operations preserve a leading slash on names. Dispose returned streams. A delegated client needs a provisioned container and `createIfNotExist: false` on Get, List, Put and Delete. The standard delegated grant covers the container. A filename prefix cannot isolate tenants. See [file access](https://github.com/niobium-nz/Niobium/blob/main/docs/files-and-blob-storage.md).

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
