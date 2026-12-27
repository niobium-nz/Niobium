# Niobium.File

Use `IFileService` for file reads, writes, tags, listing and deletion. The host selects the storage implementation and application policy controls the permitted location.

## Getting started

```sh
dotnet add package Niobium.File
```

Inject `IFileService` as `files` and authorize the partition and filename before use.

```csharp
using Stream? content = await files.GetAsync(partition, filename,
    createIfNotExist: false, cancellationToken: cancellationToken);
```

The caller owns the returned stream. Handle a missing result explicitly. Use `AddFile` from `Niobium.File.Blob` for Azure Blob Storage or supply a custom implementation of `IFileService`. See [file operations and delegated access](https://github.com/niobium-nz/Niobium/blob/main/docs/files-and-blob-storage.md).

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
