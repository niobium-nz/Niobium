# Niobium.Device.IoTHub

Niobium.Device.IoTHub provides a ready-to-use implementation of the `IIoTCommander` interface for Azure IoT Hub, enabling .NET applications to send commands to IoT devices using Azure's secure, scalable device messaging infrastructure.

## What is this project about?

- Implements `AzureIoTHubCommander`, an `IIoTCommander` for Azure IoT Hub.
- Provides dependency injection modules for easy integration.
- Handles both direct method invocation and cloud-to-device messaging.
- Supports fire-and-forget and request/response command patterns.
- Integrates with the Niobium.Device abstraction for seamless device command execution.

## Getting Started

### 1. Install the NuGet Package

Add the package to your .NET project:

```
dotnet add package Niobium.Device.IoTHub
```

### 2. Register Azure IoT Hub Commander in Dependency Injection

In your DI setup (e.g., `Program.cs`):

```csharp
using Niobium.Device.IoTHub;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddDevice();
```

This registers `AzureIoTHubCommander` as the default `IIoTCommander`.

### 3. Configure Azure IoT Hub Connection

Supply `IOT_HUB_CONN` through the server’s private configuration provider. Ensure the host supplies `Niobium.IConfigurationProvider` and `ILogger`. Keep service credentials out of client code and logs.

### 4. Execute Commands on Devices

```csharp
using Niobium.Device;

public class DeviceService
{
    private readonly IIoTCommander _commander;
    public DeviceService(IIoTCommander commander)
    {
        _commander = commander;
    }

    public async Task<bool> TurnOnDeviceAsync(string deviceId)
    {
        var command = new { Action = "TurnOn" };
        var result = await _commander.ExecuteAsync(deviceId, command, fireAndForget: false);
        if (result != null && result.Status == 200)
        {
            var payload = result.GetPayload<MyDeviceResponse>();
            // Use payload as needed
            return true;
        }
        return false;
    }
}

public class MyDeviceResponse
{
    public string Result { get; set; } = string.Empty;
}
```

### 5. Fire-and-Forget Commands

```csharp
await _commander.ExecuteAsync("device-id", new { Action = "Ping" }, fireAndForget: true);
```

### 6. Account for retries and uncertain execution

The direct `Execute` method can make up to five attempts. It can return null after failures. A repeated device command can have repeated effects. Verify device-side idempotency and the meaning of its status codes. `OnDeviceOfflineAsync` is a limited timeout hook.

The default fire-and-forget path submits a cloud-to-device message and returns null. **If the device queue is full, this adapter attempts to purge the queue before resending.** Review the impact on other pending commands before adoption. Keep sensitive data out of payloads because failure logging can include the command.

## How Niobium.Device.IoTHub is Consumed

Consumer projects use Niobium.Device.IoTHub to:
- Register and use Azure IoT Hub device command senders via DI.
- Standardize command execution and result handling for Azure-connected IoT devices.
- Rapidly prototype and deploy device integration features in business applications.

## Contributing

Use a feature branch and include relevant tests and documentation in your pull request. See the [contributor instructions](https://github.com/niobium-nz/Niobium/blob/main/AGENTS.md) and [review process](https://github.com/niobium-nz/Niobium/blob/main/docs/pr-approval-handoff.md).

## License

This project is licensed under the MIT License. See the [LICENSE](https://github.com/niobium-nz/Niobium/blob/main/LICENSE) file for details.
