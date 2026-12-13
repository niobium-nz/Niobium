namespace Niobium.Platform
{
    /// <summary>Selects one export route for the container telemetry pipeline.</summary>
    public enum ContainerTelemetryExporter
    {
        /// <summary>Prefer configured OTLP, otherwise Azure Monitor, otherwise no export.</summary>
        Auto = 0,

        /// <summary>Register instrumentation without an exporter.</summary>
        None = 1,

        /// <summary>Use the configured OTEL_EXPORTER_OTLP_ENDPOINT.</summary>
        Otlp = 2,

        /// <summary>Use the configured APPLICATIONINSIGHTS_CONNECTION_STRING.</summary>
        AzureMonitor = 3
    }
}