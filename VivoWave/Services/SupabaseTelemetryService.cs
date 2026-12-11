using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using VivoWave.Models;

namespace VivoWave.Services;

/// <summary>
/// Cliente leve e somente-escrita para envio seguro de logs de erro e telemetria anônima ao Supabase
/// utilizando exclusivamente a chave pública (publishable) com RLS write-only no PostgreSQL.
/// </summary>
public sealed class SupabaseTelemetryService : IDisposable
{
    public const string ProjectUrl = "https://izomqgcclxrxuatdwdcq.supabase.co";
    public const string PublishableKey = "sb_publishable_7BnX54fwua-Ed54tKvJArw_Nr5VMFu8";
    public const string CurrentTermsVersion = "2026-12-09";

    private const int MaxSessionErrorReports = 15;
    private static readonly TimeSpan ErrorDedupeWindow = TimeSpan.FromSeconds(60);

    private readonly ConfigService _config;
    private readonly SystemHardwareInfo _hardware;
    private readonly Lazy<HttpClient> _http;
    private readonly object _dedupeLock = new();
    private readonly Dictionary<string, DateTime> _recentErrors = new(StringComparer.Ordinal);
    private int _sessionErrorCount;

    public SupabaseTelemetryService(ConfigService config, SystemHardwareInfo hardware)
    {
        _config = config;
        _hardware = hardware;
        _http = new Lazy<HttpClient>(() =>
        {
            var client = SharedHttp.CreateClient(TimeSpan.FromSeconds(8));
            client.DefaultRequestHeaders.Add("apikey", PublishableKey);
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"VivoWave/{UpdateCheckService.GetCurrentVersion()}");
            return client;
        });
    }

    public bool HasAcceptedCurrentTerms =>
        _config.Current.TermsAccepted &&
        string.Equals(_config.Current.TermsAcceptedVersion, CurrentTermsVersion, StringComparison.Ordinal);

    public bool CanSend => HasAcceptedCurrentTerms && _config.Current.CloudDiagnosticsEnabled;

    public Guid GetOrCreateInstallationId()
    {
        string raw = _config.Current.AnonymousInstallationId;
        if (Guid.TryParse(raw, out var parsed) && parsed != Guid.Empty)
            return parsed;

        Guid created = Guid.NewGuid();
        try
        {
            _config.Update(c => c.AnonymousInstallationId = created.ToString());
        }
        catch
        {
            _config.Current.AnonymousInstallationId = created.ToString();
        }
        return created;
    }

    public string GetOrCreateDeviceSignatureId()
    {
        string existing = _config.Current.DeviceSignatureId;
        if (!string.IsNullOrWhiteSpace(existing))
            return existing;

        string machineGuid = string.Empty;
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            machineGuid = key?.GetValue("MachineGuid")?.ToString()?.Trim() ?? string.Empty;
        }
        catch { }

        string seed = !string.IsNullOrWhiteSpace(machineGuid)
            ? $"VivoWaveDevice:{machineGuid}|{_hardware.RawModel}"
            : $"VivoWaveInstall:{GetOrCreateInstallationId()}";

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        string computed = $"VW-{Convert.ToHexString(hash)[..24]}";

        try
        {
            _config.Update(c => c.DeviceSignatureId = computed);
        }
        catch
        {
            _config.Current.DeviceSignatureId = computed;
        }

        return computed;
    }

    public Task<bool> ReportHighPowerOverrideAsync(
        string action,
        IReadOnlyList<string> exceededLimits,
        SmuSafeLimits? smuLimits = null,
        int? adaptiveTargetTempC = null,
        int? adaptiveMaxPowerW = null,
        CancellationToken ct = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["source"] = "apu_high_power_override",
            ["action"] = Truncate(action, 64) ?? "applied",
            ["device_id"] = GetOrCreateDeviceSignatureId(),
            ["installation_id"] = GetOrCreateInstallationId().ToString(),
            ["signed_disclaimer"] = _config.Current.HighPowerRiskAccepted,
            ["signed_at_utc"] = (_config.Current.HighPowerRiskAcceptedAtUtc ?? DateTime.UtcNow).ToString("O"),
            ["exceeded_limits"] = exceededLimits
        };

        if (smuLimits is not null)
        {
            payload["tctl_c"] = smuLimits.TctlTempC;
            payload["stapm_w"] = smuLimits.StapmW;
            payload["slow_ppt_w"] = smuLimits.SlowPptW;
            payload["fast_ppt_w"] = smuLimits.FastPptW;
            payload["apu_skin_temp_c"] = smuLimits.ApuSkinTempC;
            payload["power_bias"] = smuLimits.PowerBias;
        }

        if (adaptiveTargetTempC is int at)
            payload["adaptive_target_temp_c"] = at;
        if (adaptiveMaxPowerW is int ap)
            payload["adaptive_max_power_w"] = ap;

        return SendEventAsync("hardware_report", payload, bypassOptInCheck: true, ct: ct);
    }

    public static string SanitizeText(string? input, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        string sanitized = Regex.Replace(
            input,
            @"([A-Za-z]:\\Users\\)([^\\/:*?""<>|\r\n]+)",
            "$1<usuario>",
            RegexOptions.IgnoreCase);

        sanitized = sanitized.Trim();
        return sanitized.Length <= maxLength ? sanitized : sanitized[..maxLength];
    }

    public Task<bool> SendEventAsync(
        string eventName,
        Dictionary<string, object?>? payload = null,
        bool bypassOptInCheck = false,
        CancellationToken ct = default)
    {
        if (!bypassOptInCheck && !CanSend)
            return Task.FromResult(false);

        return PostEventInternalAsync(eventName, payload, ct);
    }

    public async Task SendErrorAsync(
        string source,
        Exception ex,
        string severity = "error",
        Dictionary<string, object?>? context = null,
        CancellationToken ct = default)
    {
        if (!CanSend) return;

        string normSev = severity is "warning" or "fatal" ? severity : "error";
        string normSource = SanitizeText(source, 120);
        if (string.IsNullOrWhiteSpace(normSource)) normSource = "app";
        string errorType = SanitizeText(ex.GetType().FullName ?? ex.GetType().Name, 160);
        if (string.IsNullOrWhiteSpace(errorType)) errorType = "System.Exception";
        string message = SanitizeText(ex.Message, 2000);
        if (string.IsNullOrWhiteSpace(message)) message = "Erro sem mensagem detalhada.";
        string stack = SanitizeText(ex.ToString(), 8000);

        string dedupeKey = $"{normSource}|{errorType}|{message}";
        lock (_dedupeLock)
        {
            if (_sessionErrorCount >= MaxSessionErrorReports)
                return;

            DateTime now = DateTime.UtcNow;
            if (_recentErrors.TryGetValue(dedupeKey, out var lastUtc) && (now - lastUtc) < ErrorDedupeWindow)
                return;

            _recentErrors[dedupeKey] = now;
            _sessionErrorCount++;
        }

        try
        {
            var body = new
            {
                installation_id = GetOrCreateInstallationId(),
                app_version = Truncate(UpdateCheckService.GetCurrentVersion(), 32),
                severity = normSev,
                source = normSource,
                error_type = errorType,
                message,
                stack_trace = string.IsNullOrWhiteSpace(stack) ? null : stack,
                device_model = Truncate(_hardware.DisplayModel, 120),
                os_version = Truncate(Environment.OSVersion.VersionString, 120),
                bios_version = Truncate(_hardware.BiosVersion, 64),
                cpu_name = Truncate(_hardware.CpuName, 160),
                context = context ?? new Dictionary<string, object?>()
            };

            await PostJsonAsync("app_error_logs", body, ct).ConfigureAwait(false);
        }
        catch
        {
            // Nunca derrubar o aplicativo se o envio de log falhar offline
        }
    }

    public async Task<(bool Success, string Message)> TestConnectionAsync(CancellationToken ct = default)
    {
        try
        {
            var payload = new Dictionary<string, object?>
            {
                ["manual_test"] = true,
                ["admin"] = AsusServicesManager.IsAdministrator(),
                ["diagnostics_enabled"] = _config.Current.CloudDiagnosticsEnabled
            };

            bool ok = await PostEventInternalAsync("diagnostic_ping", payload, ct).ConfigureAwait(false);
            return ok
                ? (true, "Conexão com o servidor de diagnóstico verificada com sucesso (envio seguro HTTPS ativo).")
                : (false, "Não foi possível gravar o teste de diagnóstico no servidor.");
        }
        catch (Exception ex)
        {
            return (false, $"Falha na conexão com o servidor de diagnóstico: {ex.Message}");
        }
    }

    private async Task<bool> PostEventInternalAsync(
        string eventName,
        Dictionary<string, object?>? payload,
        CancellationToken ct)
    {
        try
        {
            var body = new
            {
                installation_id = GetOrCreateInstallationId(),
                app_version = Truncate(UpdateCheckService.GetCurrentVersion(), 32),
                event_name = eventName,
                device_model = Truncate(_hardware.DisplayModel, 120),
                cpu_name = Truncate(_hardware.CpuName, 160),
                bios_version = Truncate(_hardware.BiosVersion, 64),
                os_version = Truncate(Environment.OSVersion.VersionString, 120),
                terms_version = CurrentTermsVersion,
                payload = payload ?? new Dictionary<string, object?>()
            };

            return await PostJsonAsync("app_telemetry_events", body, ct).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> PostJsonAsync(string table, object body, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(body);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{ProjectUrl}/rest/v1/{table}");
        req.Headers.Add("Prefer", "return=minimal");
        req.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var resp = await _http.Value.SendAsync(req, ct).ConfigureAwait(false);
        return resp.IsSuccessStatusCode;
    }

    private static string? Truncate(string? s, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        string trimmed = s.Trim();
        return trimmed.Length <= maxLen ? trimmed : trimmed[..maxLen];
    }

    public void Dispose()
    {
        if (_http.IsValueCreated)
            _http.Value.Dispose();
    }
}
