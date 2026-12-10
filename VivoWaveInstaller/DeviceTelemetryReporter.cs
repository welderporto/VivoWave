using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace VivoWaveInstaller;

public sealed class DetectedDeviceInfo
{
    public string SystemManufacturer { get; set; } = string.Empty;
    public string SystemProductName { get; set; } = string.Empty;
    public string SystemFamily { get; set; } = string.Empty;
    public string BaseBoardManufacturer { get; set; } = string.Empty;
    public string BaseBoardProduct { get; set; } = string.Empty;
    public string BiosVersion { get; set; } = string.Empty;
    public string CpuName { get; set; } = string.Empty;
    public string DisplayModel { get; set; } = "Notebook ASUS";
    public bool IsAmdCpu { get; set; } = true;
    public bool IsAsusDevice { get; set; }
}

internal static class DeviceTelemetryReporter
{
    private const string TelemetryUrl = "https://izomqgcclxrxuatdwdcq.supabase.co/rest/v1/app_telemetry_events";
    private const string PublishableKey = "sb_publishable_7BnX54fwua-Ed54tKvJArw_Nr5VMFu8";

    public static async Task ReportUnsupportedDeviceAsync(DetectedDeviceInfo info)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            client.DefaultRequestHeaders.Add("apikey", PublishableKey);
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"VivoWave/{MainWindow.AppVersion}");

            var body = new
            {
                installation_id = Guid.NewGuid(),
                app_version = MainWindow.AppVersion,
                event_name = "hardware_report",
                device_model = Truncate($"{info.SystemManufacturer} {info.SystemProductName}".Trim(), 120),
                cpu_name = Truncate(info.CpuName, 160),
                bios_version = Truncate(info.BiosVersion, 64),
                os_version = Truncate(Environment.OSVersion.VersionString, 120),
                terms_version = MainWindow.CurrentTermsVersion,
                payload = new Dictionary<string, object?>
                {
                    ["source"] = "installer",
                    ["blocked_non_asus"] = true,
                    ["manufacturer"] = Truncate(info.SystemManufacturer, 120),
                    ["product_name"] = Truncate(info.SystemProductName, 120),
                    ["baseboard_manufacturer"] = Truncate(info.BaseBoardManufacturer, 120),
                    ["baseboard_product"] = Truncate(info.BaseBoardProduct, 120),
                    ["system_family"] = Truncate(info.SystemFamily, 120),
                    ["atkacpi_detected"] = false
                }
            };

            string json = JsonSerializer.Serialize(body);
            using var req = new HttpRequestMessage(HttpMethod.Post, TelemetryUrl);
            req.Headers.Add("Prefer", "return=minimal");
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await client.SendAsync(req).ConfigureAwait(false);
        }
        catch
        {
            // Nunca bloquear ou travar o assistente caso esteja sem internet
        }
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
