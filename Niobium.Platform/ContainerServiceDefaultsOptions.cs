namespace Niobium.Platform
{
    /// <summary>
    /// Configures the shared container instrumentation. These options do not
    /// configure Azure resources, application authorization or provider readiness.
    /// </summary>
    public sealed class ContainerServiceDefaultsOptions
    {
        /// <summary>
        /// Selects one exporter. Auto prefers OTLP when both export destinations
        /// are configured, avoiding accidental duplicate delivery to Azure Monitor.
        /// </summary>
        public ContainerTelemetryExporter Exporter { get; set; } = ContainerTelemetryExporter.Auto;

        /// <summary>Additional application ActivitySource names to collect.</summary>
        public ICollection<string> ActivitySourceNames { get; } = new List<string>();

        /// <summary>Additional application Meter names to collect.</summary>
        public ICollection<string> MeterNames { get; } = new List<string>();
    }
}