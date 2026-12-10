namespace VivoWave.Models;

public sealed class TelemetrySnapshot
{
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public double? CpuTempC { get; init; }
    public string CpuTempSource { get; init; } = string.Empty;
    public double? CpuUsagePct { get; init; }
    public double? CpuFreqMhz { get; init; }
    public int? CpuFanRpm { get; init; }
    public int? GpuFanRpm { get; init; }
    public int? AcpiFanMode { get; init; }

    public int? BatteryPct { get; init; }
    public bool BatteryCharging { get; init; }
    public bool BatteryDischarging { get; init; }
    public bool BatteryPowerOnline { get; init; }
    public double BatteryRateW { get; init; }
    public int? BatteryVoltageMv { get; init; }
    public int? BatteryDesignMwh { get; init; }
    public int? BatteryFullMwh { get; init; }
    public double? BatteryHealthPct { get; init; }
    public double? BatteryWearPct { get; init; }
    public int? BatteryCycles { get; init; }
}

public sealed class AlertEntry
{
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public sealed class AcpiEndpointDiagnostic
{
    public uint DeviceId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public bool Supported { get; init; }
    public uint RawStatus { get; init; }
    public int Win32Error { get; init; }
    public string Interpretation { get; init; } = string.Empty;
}
