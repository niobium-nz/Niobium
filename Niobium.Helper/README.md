# Niobium.Helper

Niobium.Helper provides utility classes and helpers for cryptography, encoding, and other common operations in the Niobium ecosystem. It includes reusable helpers for RSA encryption, hashing, and more.

## What is this project about?
- Implements helpers for RSA encryption/decryption, signing, and verification.
- Provides utility methods for encoding, hashing, and other common tasks.
- Used by Niobium.Channel, Niobium.Identity, and other Niobium.* packages for secure and efficient operations.

## Getting Started

### 1. Install the NuGet Package
Add the package to your .NET project:

```
dotnet add package Niobium.Helper
```

### 2. Use the Helpers in Your Code
Use the provided helpers for cryptography and utility operations:

```csharp
using Niobium;

// Use separate instances for the existing private and public key formats.
using var signer = new RSAHelper(RSAType.RSA2, isOpenSSL: true, privateKey: privateKey);
using var verifier = new RSAHelper(RSAType.RSA2, isOpenSSL: true, publicKey: publicKey);
string signature = signer.Sign("data");
bool isValid = verifier.Verify("data", signature);
```

### 3. Integrate with Other Niobium Packages
Niobium.Helper is automatically referenced by Niobium.Channel and other Niobium.* packages. Just add the relevant Niobium.* packages to your project and use the shared helpers.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
