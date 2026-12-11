using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using VivoWave.Models;

namespace VivoWave.Services;

public sealed record UpdateCheckResult(
    bool Success,
    bool UpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string Message,
    string? SetupDownloadUrl = null);

public static class UpdateCheckService
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/welderporto/VivoWave/releases/latest";
    private const string LatestReleaseWebUrl = "https://github.com/welderporto/VivoWave/releases/latest";
    private const string ReleasesPageUrl = "https://github.com/welderporto/VivoWave/releases";

    public static UpdateCheckResult? LastResult { get; private set; }

    private static readonly Lazy<HttpClient> LazyHttp = new(CreateClient);
    private static HttpClient Http => LazyHttp.Value;

    private static HttpClient CreateClient()
    {
        var client = SharedHttp.CreateClient(TimeSpan.FromSeconds(10));
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"VivoWave/{GetCurrentVersion()}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static string GetCurrentVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        var infoAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoAttr))
        {
            string clean = infoAttr.Split('+', '-', ' ')[0].Trim();
            if (!string.IsNullOrWhiteSpace(clean))
                return clean;
        }

        var ver = asm.GetName().Version;
        if (ver is null) return "1.1.0";
        return ver.Build > 0
            ? $"{ver.Major}.{ver.Minor}.{ver.Build}"
            : $"{ver.Major}.{ver.Minor}.0";
    }

    public static bool IsNewerVersion(string candidate, string current)
    {
        string cNorm = NormalizeThreePart(candidate.Trim().TrimStart('v', 'V'));
        string curNorm = NormalizeThreePart(current.Trim().TrimStart('v', 'V'));
        return Version.TryParse(cNorm, out var cv) &&
               Version.TryParse(curNorm, out var curv) &&
               cv > curv;
    }

    public static UpdateCheckResult? CheckCachedRequirement(AppConfig cfg)
    {
        string current = GetCurrentVersion();
        if (string.IsNullOrWhiteSpace(cfg.LastKnownLatestVersion))
            return null;

        if (!IsNewerVersion(cfg.LastKnownLatestVersion, current))
            return null;

        string latest = cfg.LastKnownLatestVersion.Trim().TrimStart('v', 'V');
        string releaseUrl = string.IsNullOrWhiteSpace(cfg.LastKnownReleaseUrl)
            ? $"https://github.com/welderporto/VivoWave/releases/tag/v{latest}"
            : cfg.LastKnownReleaseUrl;
        string setupUrl = string.IsNullOrWhiteSpace(cfg.LastKnownSetupUrl)
            ? BuildDefaultSetupUrl(latest)
            : cfg.LastKnownSetupUrl;

        return new UpdateCheckResult(
            true,
            true,
            current,
            latest,
            releaseUrl,
            $"Atualização obrigatória detectada anteriormente: versão {latest} (instalada: {current}).",
            setupUrl);
    }

    public static async Task<UpdateCheckResult> CheckLatestAsync(CancellationToken ct = default)
    {
        string current = GetCurrentVersion();
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var webFallback = await TryCheckViaWebRedirectAsync(current, ct).ConfigureAwait(false);
                if (webFallback is not null)
                    return webFallback;

                return new UpdateCheckResult(false, false, current, current, ReleasesPageUrl,
                    $"Não foi possível consultar o GitHub agora (HTTP {(int)resp.StatusCode}).");
            }

            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            string tag = doc.RootElement.TryGetProperty("tag_name", out var tagEl)
                ? (tagEl.GetString() ?? string.Empty)
                : string.Empty;
            string htmlUrl = doc.RootElement.TryGetProperty("html_url", out var urlEl)
                ? (urlEl.GetString() ?? ReleasesPageUrl)
                : ReleasesPageUrl;

            string normalizedLatest = tag.Trim().TrimStart('v', 'V');
            string? setupUrl = null;
            if (doc.RootElement.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    string assetName = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? string.Empty) : string.Empty;
                    if (assetName.StartsWith("VivoWave-Setup-", StringComparison.OrdinalIgnoreCase) &&
                        assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        asset.TryGetProperty("browser_download_url", out var dlEl))
                    {
                        setupUrl = dlEl.GetString();
                        break;
                    }
                }
            }
            setupUrl ??= BuildDefaultSetupUrl(normalizedLatest);

            if (!Version.TryParse(NormalizeThreePart(normalizedLatest), out var latestVer) ||
                !Version.TryParse(NormalizeThreePart(current), out var currentVer))
            {
                return new UpdateCheckResult(false, false, current, normalizedLatest, htmlUrl,
                    $"Versão retornada pelo GitHub ({tag}) em formato desconhecido.");
            }

            bool hasUpdate = latestVer > currentVer;
            string msg = hasUpdate
                ? $"Nova versão disponível: {normalizedLatest} (você está na {current})."
                : $"Você já está na versão mais recente do VivoWave ({current}).";

            var res = new UpdateCheckResult(true, hasUpdate, current, normalizedLatest, htmlUrl, msg, setupUrl);
            LastResult = res;
            return res;
        }
        catch (TaskCanceledException)
        {
            var webFallback = await TryCheckViaWebRedirectAsync(current, CancellationToken.None).ConfigureAwait(false);
            if (webFallback is not null)
                return webFallback;

            return new UpdateCheckResult(false, false, current, current, ReleasesPageUrl,
                "Tempo esgotado ao verificar atualizações no GitHub.");
        }
        catch (Exception ex)
        {
            var webFallback = await TryCheckViaWebRedirectAsync(current, ct).ConfigureAwait(false);
            if (webFallback is not null)
                return webFallback;

            return new UpdateCheckResult(false, false, current, current, ReleasesPageUrl,
                $"Sem conexão com o GitHub no momento ({ex.Message}).");
        }
    }

    private static async Task<UpdateCheckResult?> TryCheckViaWebRedirectAsync(string current, CancellationToken ct)
    {
        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"VivoWave/{current}");

            using var resp = await client.GetAsync(LatestReleaseWebUrl, ct).ConfigureAwait(false);
            int status = (int)resp.StatusCode;
            if (status is < 300 or > 399) return null;

            string? loc = resp.Headers.Location?.ToString();
            if (string.IsNullOrWhiteSpace(loc)) return null;

            int tagIdx = loc.LastIndexOf("/tag/", StringComparison.OrdinalIgnoreCase);
            if (tagIdx < 0) return null;

            string rawTag = loc[(tagIdx + 5)..].Split('?', '#')[0].Trim();
            string normalizedLatest = rawTag.TrimStart('v', 'V');

            if (!Version.TryParse(NormalizeThreePart(normalizedLatest), out var latestVer) ||
                !Version.TryParse(NormalizeThreePart(current), out var currentVer))
            {
                return null;
            }

            bool hasUpdate = latestVer > currentVer;
            string releaseUrl = loc.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? loc
                : $"https://github.com{loc}";
            string setupUrl = BuildDefaultSetupUrl(normalizedLatest);
            string msg = hasUpdate
                ? $"Nova versão disponível: {normalizedLatest} (você está na {current})."
                : $"Você já está na versão mais recente do VivoWave ({current}).";

            var res = new UpdateCheckResult(true, hasUpdate, current, normalizedLatest, releaseUrl, msg, setupUrl);
            LastResult = res;
            return res;
        }
        catch
        {
            return null;
        }
    }

    private static string BuildDefaultSetupUrl(string version) =>
        $"https://github.com/welderporto/VivoWave/releases/download/v{version}/VivoWave-Setup-{version}.exe";

    private static string NormalizeThreePart(string v)
    {
        var parts = v.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            1 => $"{parts[0]}.0.0",
            2 => $"{parts[0]}.{parts[1]}.0",
            _ => v
        };
    }
}
