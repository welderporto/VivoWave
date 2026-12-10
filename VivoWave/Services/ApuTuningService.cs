using System.Diagnostics.Eventing.Reader;
using VivoWave.Models;

namespace VivoWave.Services;

public sealed record InstabilityReport(
    int WheaCount,
    int GpuTdrCount,
    int KernelPower41Count,
    int BugcheckCount,
    IReadOnlyList<string> RecentEntries,
    string Summary);

/// <summary>
/// Orquestra as capacidades adaptadas da engenharia reversa do AATU/UXTU V26.3.2
/// para notebooks ASUS compatíveis (com calibração conservadora para plataformas de 15 W):
/// 1) Presets calibrados para 15W cTDP (Eco / Equilibrado / Desempenho / Restaurar Padrão);
/// 2) Modo Adaptativo em dois níveis (Zero-Driver Windows PPM + SMU PawnIO opcional);
/// 3) Timer de reaplicação SMU opcional;
/// 4) Monitor somente leitura de instabilidade no Event Log (inspirado no AutoOC.dll :: InstabilityMonitor).
/// </summary>
public sealed class ApuTuningService : IDisposable
{
    private readonly ConfigService _config;
    private readonly AtkAcpiService _acpi;
    private readonly WindowsPowerService _power;
    private readonly TelemetryService _telemetry;
    private readonly PawnIoOptionalService _pawnIo;
    private readonly ExternalMonitorService _externalMonitor;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private int _currentAdaptiveFreqMhz = 3600;
    private int _currentAdaptivePowerW = 18;
    private DateTime _lastPawnReapplyUtc = DateTime.MinValue;
    private DateTime _lastThermalGuardTimestamp = DateTime.MinValue;
    private int _hotSamplesConsecutive;
    private bool _thermalEmergencyActive;
    private int? _preEmergencyFreqMaxMhz;

    public string AdaptiveRuntimeStatus { get; private set; } = "Inativo (Modo Seguro Inicial — sem alterações automáticas).";
    public event System.Action<string>? StatusChanged;

    public ApuTuningService(
        ConfigService config,
        AtkAcpiService acpi,
        WindowsPowerService power,
        TelemetryService telemetry,
        PawnIoOptionalService pawnIo,
        ExternalMonitorService externalMonitor)
    {
        _config = config;
        _acpi = acpi;
        _power = power;
        _telemetry = telemetry;
        _pawnIo = pawnIo;
        _externalMonitor = externalMonitor;
    }

    public void Start()
    {
        if (_cts is not null) return;
        _currentAdaptiveFreqMhz = Math.Clamp(_config.Current.AdaptiveMaxFreqMhz, 2400, 4500);
        _currentAdaptivePowerW = Math.Clamp(_config.Current.AdaptiveMaxPowerW, 12, PawnIoOptionalService.MaxStapmOpenW);
        _externalMonitor.LidStateChanged += OnLidStateChanged;
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => ControlLoopAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        _externalMonitor.LidStateChanged -= OnLidStateChanged;
        if (_cts is null) return;
        _cts.Cancel();
        if (_loopTask is not null)
        {
            try { await _loopTask; } catch { }
        }
        _cts.Dispose();
        _cts = null;
    }

    private void OnLidStateChanged(bool isClosed)
    {
        if (!isClosed) return;
        var cfg = _config.Current;
        if (!cfg.EnablePawnIoOptional) return;

        var (ready, _) = _pawnIo.IsReadyToExecute(cfg.EnablePawnIoOptional, cfg.PawnRyzenSmuBinPath);
        if (!ready) return;

        var limits = new SmuSafeLimits(
            cfg.PawnTctlCapC,
            cfg.PawnStapmW,
            cfg.PawnSlowPptW,
            cfg.PawnFastPptW,
            cfg.PawnApuSkinTempC,
            cfg.PawnPowerBias);
        var res = _pawnIo.ApplySafeLimits(limits, isAutoReapply: true, cfg.EnablePawnIoOptional, cfg.PawnRyzenSmuBinPath);
        AppState.Instance.Tray.ShowBalloon("Tampa fechada detectada", "Potência limitada automaticamente (82 °C / 18 W) para evitar superaquecimento.");
        SetStatus($"Tampa fechada: {res.Summary}");
    }

    private async Task ControlLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        int adaptiveCountdown = 0;

        while (await timer.WaitForNextTickAsync(ct))
        {
            try
            {
                var cfg = _config.Current;
                CheckEmergencyThermalGuard(cfg);

                if (_thermalEmergencyActive)
                {
                    adaptiveCountdown = Math.Clamp(cfg.AdaptiveIntervalSec, 2, 10);
                    continue;
                }

                if (cfg.AdaptiveModeEnabled)
                {
                    if (adaptiveCountdown <= 0)
                    {
                        RunAdaptiveStep(cfg);
                        adaptiveCountdown = Math.Clamp(cfg.AdaptiveIntervalSec, 2, 10);
                    }
                    else
                    {
                        adaptiveCountdown--;
                    }
                    continue;
                }

                adaptiveCountdown = 0;

                if (cfg.EnablePawnIoOptional && cfg.PawnAutoReapplyEnabled)
                {
                    int interval = Math.Clamp(cfg.PawnReapplySec, 10, 60);
                    if ((DateTime.UtcNow - _lastPawnReapplyUtc).TotalSeconds >= interval)
                    {
                        _lastPawnReapplyUtc = DateTime.UtcNow;
                        var (ready, _) = _pawnIo.IsReadyToExecute(cfg.EnablePawnIoOptional, cfg.PawnRyzenSmuBinPath);
                        if (ready)
                        {
                            var limits = cfg.HighPowerRiskAccepted
                                ? new SmuSafeLimits(
                                    cfg.PawnTctlCapC,
                                    cfg.PawnStapmW,
                                    cfg.PawnSlowPptW,
                                    cfg.PawnFastPptW,
                                    cfg.PawnApuSkinTempC,
                                    cfg.PawnPowerBias)
                                : new SmuSafeLimits(
                                    Math.Min(cfg.PawnTctlCapC, PawnIoOptionalService.SafeRefTctlC),
                                    Math.Min(cfg.PawnStapmW, PawnIoOptionalService.SafeRefStapmW),
                                    Math.Min(cfg.PawnSlowPptW, PawnIoOptionalService.SafeRefSlowW),
                                    Math.Min(cfg.PawnFastPptW, PawnIoOptionalService.SafeRefFastW),
                                    Math.Min(cfg.PawnApuSkinTempC, PawnIoOptionalService.SafeRefSkinC),
                                    cfg.PawnPowerBias);
                            var res = _pawnIo.ApplySafeLimits(limits, isAutoReapply: true, cfg.EnablePawnIoOptional, cfg.PawnRyzenSmuBinPath);
                            SetStatus($"Reaplicação SMU ({interval}s): {res.Summary}");
                        }
                    }
                }
            }
            catch { }
        }
    }

    private void CheckEmergencyThermalGuard(AppConfig cfg)
    {
        var snap = _telemetry.Latest;
        if (snap?.CpuTempC is not double temp)
            return;

        if (snap.Timestamp != _lastThermalGuardTimestamp)
        {
            _lastThermalGuardTimestamp = snap.Timestamp;
            if (temp >= 95.0)
                _hotSamplesConsecutive++;
            else if (temp < 93.0)
                _hotSamplesConsecutive = 0;
        }

        bool isAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;

        if (!_thermalEmergencyActive && _hotSamplesConsecutive >= 3)
        {
            _thermalEmergencyActive = true;
            var ps = _power.ReadCurrentState();
            _preEmergencyFreqMaxMhz = isAc ? ps.AcProcFreqMaxMhz : ps.DcProcFreqMaxMhz;

            var (ready, _) = _pawnIo.IsReadyToExecute(cfg.EnablePawnIoOptional, cfg.PawnRyzenSmuBinPath);
            if (ready)
            {
                _pawnIo.ApplySafeLimits(new SmuSafeLimits(80, 15, 18, 20, 45, "Auto"),
                    isAutoReapply: false, cfg.EnablePawnIoOptional, cfg.PawnRyzenSmuBinPath);
            }

            _power.ApplyProcessorSettings(isAc, boostMode: 3, maxFreqMhz: 3000, minThrottlePct: 5);
            AppState.Instance.Tray.ShowBalloon("Proteção térmica ativada", "Temperatura acima de 95 °C — potência reduzida automaticamente para evitar reinício.");
            SetStatus("Proteção térmica de emergência ativa (>= 95 °C): potência reduzida para 15W / 3000 MHz.");
        }
        else if (_thermalEmergencyActive && temp <= 85.0)
        {
            _thermalEmergencyActive = false;
            _hotSamplesConsecutive = 0;
            int restoreFreq = _preEmergencyFreqMaxMhz ?? (cfg.AdaptiveModeEnabled ? cfg.AdaptiveMaxFreqMhz : 0);
            _preEmergencyFreqMaxMhz = null;
            _power.ApplyProcessorSettings(isAc, boostMode: isAc ? 2 : 3, maxFreqMhz: restoreFreq, minThrottlePct: 5);
            SetStatus("Temperatura normalizada (<= 85 °C): proteção térmica encerrada.");
        }
    }

    private void RunAdaptiveStep(AppConfig cfg)
    {
        var snap = _telemetry.Latest;
        if (snap?.CpuTempC is not double temp)
        {
            SetStatus("Modo Adaptativo aguardando leitura térmica (_TZ.THRM)...");
            return;
        }

        double cpuPct = snap.CpuUsagePct ?? 0;
        int targetTempMax = cfg.HighPowerRiskAccepted ? 95 : PawnIoOptionalService.SafeRefTctlC;
        int targetTemp = Math.Clamp(cfg.AdaptiveTargetTempC, 70, targetTempMax);
        int minFreq = Math.Clamp(cfg.AdaptiveMinFreqMhz, 1600, 3000);
        int maxFreq = Math.Clamp(cfg.AdaptiveMaxFreqMhz, 2400, 4500);
        if (maxFreq < minFreq) maxFreq = minFreq;

        if (_currentAdaptiveFreqMhz == 0 || _currentAdaptiveFreqMhz > maxFreq)
            _currentAdaptiveFreqMhz = maxFreq;
        if (_currentAdaptiveFreqMhz < minFreq)
            _currentAdaptiveFreqMhz = minFreq;

        bool isAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        string actionLabel;

        // Nível 1: Governador Zero-Driver (Windows PPM PERFBOOSTMODE + PROCFREQMAX)
        if (temp >= targetTemp + 2.0)
        {
            int nextFreq = Math.Max(minFreq, _currentAdaptiveFreqMhz - 200);
            if (nextFreq != _currentAdaptiveFreqMhz)
            {
                _currentAdaptiveFreqMhz = nextFreq;
                _power.ApplyProcessorSettings(isAc, boostMode: 3, maxFreqMhz: nextFreq, minThrottlePct: 5);
                actionLabel = $"Reduzindo teto térmico -> {nextFreq} MHz";
            }
            else
            {
                actionLabel = $"No piso térmico ({minFreq} MHz)";
            }
        }
        else if (temp <= targetTemp - 5.0 && cpuPct >= 35.0)
        {
            int nextFreq = Math.Min(maxFreq, _currentAdaptiveFreqMhz + 200);
            if (nextFreq != _currentAdaptiveFreqMhz)
            {
                _currentAdaptiveFreqMhz = nextFreq;
                int appliedFreq = nextFreq >= 4200 && maxFreq >= 4200 ? 0 : nextFreq;
                int boost = isAc ? 2 : 3;
                _power.ApplyProcessorSettings(isAc, boostMode: boost, maxFreqMhz: appliedFreq, minThrottlePct: 5);
                actionLabel = appliedFreq == 0
                    ? "Liberando clock sob carga (Ilimitado)"
                    : $"Liberando clock sob carga -> {nextFreq} MHz";
            }
            else
            {
                actionLabel = $"No teto configurado ({maxFreq} MHz)";
            }
        }
        else
        {
            actionLabel = $"Estável na faixa alvo (teto {_currentAdaptiveFreqMhz} MHz)";
        }

        // Nível 2 (Opcional): Governador SMU via PawnIO caso habilitado e pronto
        string smuNote = "Nível Zero-Driver OS";
        var (pawnReady, _) = _pawnIo.IsReadyToExecute(cfg.EnablePawnIoOptional, cfg.PawnRyzenSmuBinPath);
        if (pawnReady)
        {
            int maxAllowedW = cfg.HighPowerRiskAccepted ? PawnIoOptionalService.MaxStapmOpenW : PawnIoOptionalService.SafeRefStapmW;
            int minW = Math.Clamp(cfg.AdaptiveMinPowerW, 10, 18);
            int maxW = Math.Clamp(Math.Max(cfg.AdaptiveMaxPowerW, minW), 15, maxAllowedW);
            _currentAdaptivePowerW = Math.Clamp(_currentAdaptivePowerW, minW, maxW);

            if (temp >= targetTemp + 1.5)
                _currentAdaptivePowerW = Math.Max(minW, _currentAdaptivePowerW - 1);
            else if (temp <= targetTemp - 4.0 && cpuPct >= 40.0)
                _currentAdaptivePowerW = Math.Min(maxW, _currentAdaptivePowerW + 1);

            int w = _currentAdaptivePowerW;
            var smuLimits = new SmuSafeLimits(
                Math.Clamp(targetTemp + 3, 75, cfg.HighPowerRiskAccepted ? PawnIoOptionalService.MaxTctlOpenC : PawnIoOptionalService.SafeRefTctlC),
                w,
                Math.Min(w + 3, cfg.HighPowerRiskAccepted ? PawnIoOptionalService.MaxSlowOpenW : PawnIoOptionalService.SafeRefSlowW),
                Math.Min(w + 5, cfg.HighPowerRiskAccepted ? PawnIoOptionalService.MaxFastOpenW : PawnIoOptionalService.SafeRefFastW),
                cfg.HighPowerRiskAccepted ? cfg.PawnApuSkinTempC : Math.Min(cfg.PawnApuSkinTempC, PawnIoOptionalService.SafeRefSkinC),
                "Auto");
            _pawnIo.ApplySafeLimits(smuLimits, isAutoReapply: true, cfg.EnablePawnIoOptional, cfg.PawnRyzenSmuBinPath);
            smuNote = $"OS + PawnIO SMU ({w}W)";
        }

        SetStatus(AppState.Instance.ShowTechnicalDetails
            ? $"[{smuNote}] Temp {temp:F1}°C (alvo {targetTemp}°C) | CPU {cpuPct:F0}% | {actionLabel}"
            : $"Temp {temp:F1}°C (alvo {targetTemp}°C) • Uso CPU {cpuPct:F0}% • {actionLabel}");
    }

    public string ApplyPreset(string presetKey)
    {
        var cfg = _config.Current;
        bool isAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        var msgs = new List<string>();

        if (string.Equals(presetKey, "Default", StringComparison.OrdinalIgnoreCase))
        {
            _config.Update(c =>
            {
                c.ActiveApuPreset = "Default";
                c.AdaptiveModeEnabled = false;
                c.PawnAutoReapplyEnabled = false;
            });

            if (cfg.BaselineSnapshot is not null)
                msgs.Add(_power.RestoreBaseline(cfg.BaselineSnapshot).Message);
            else
                msgs.Add(_power.ApplyProcessorSettings(isAc, boostMode: 2, maxFreqMhz: 0, minThrottlePct: 5).Message);

            if (AppState.Instance.IsExclusiveModeActive)
                msgs.Add(_acpi.SetFanMode(0).Message);

            SetStatus("Preset padrão restaurado; Modo Adaptativo desativado.");
            return string.Join(" | ", msgs);
        }

        int boostMode;
        int maxFreq;
        Guid overlay;
        int acpiMode;
        SmuSafeLimits smuLimits;
        string displayName;

        switch (presetKey)
        {
            case "Eco":
                displayName = "Eco / Silencioso (12W / 75°C)";
                overlay = WindowsPowerService.OverlayEfficiency;
                boostMode = 0; // Base 2.0 GHz
                maxFreq = 2400;
                acpiMode = 1; // Sussurro
                smuLimits = new SmuSafeLimits(75, 12, 14, 16, 44, "PowerSaving");
                break;

            case "Balanced":
                displayName = "Equilibrado (15-18W / 82°C)";
                overlay = WindowsPowerService.OverlayBalanced;
                boostMode = 3; // Eficiente
                maxFreq = 3600;
                acpiMode = 0; // Padrão
                smuLimits = new SmuSafeLimits(82, 15, 18, 22, 48, "Auto");
                break;

            case "Performance":
                displayName = "Desempenho (20-25W / 85°C)";
                overlay = WindowsPowerService.OverlayBestPerformance;
                boostMode = 2; // Agressivo
                maxFreq = 0; // Ilimitado
                acpiMode = 2; // Desempenho
                smuLimits = new SmuSafeLimits(85, 20, 22, 25, 48, "Auto");
                break;

            default:
                return $"Preset desconhecido: {presetKey}";
        }

        _config.Update(c =>
        {
            c.ActiveApuPreset = presetKey;
            c.AdaptiveModeEnabled = false;
            c.PawnTctlCapC = smuLimits.TctlTempC;
            c.PawnStapmW = smuLimits.StapmW;
            c.PawnSlowPptW = smuLimits.SlowPptW;
            c.PawnFastPptW = smuLimits.FastPptW;
            c.PawnApuSkinTempC = smuLimits.ApuSkinTempC;
            c.PawnPowerBias = smuLimits.PowerBias;
        });

        msgs.Add(_power.ApplyOverlayForCurrentLine(overlay).Message);
        msgs.Add(_power.ApplyProcessorSettings(isAc, boostMode, maxFreq, minThrottlePct: 5).Message);

        if (AppState.Instance.IsExclusiveModeActive)
            msgs.Add(_acpi.SetFanMode(acpiMode).Message);
        else
            msgs.Add("Ventoinha mantida no controle atual (Controle Completo desativado).");

        if (cfg.EnablePawnIoOptional)
        {
            var (pawnReady, pawnReason) = _pawnIo.IsReadyToExecute(cfg.EnablePawnIoOptional, cfg.PawnRyzenSmuBinPath);
            if (pawnReady)
            {
                var res = _pawnIo.ApplySafeLimits(smuLimits, isAutoReapply: false, cfg.EnablePawnIoOptional, cfg.PawnRyzenSmuBinPath);
                msgs.Add(res.Summary);
            }
            else
            {
                msgs.Add(pawnReason);
            }
        }

        SetStatus($"Perfil '{displayName}' aplicado.");
        return string.Join(" | ", msgs);
    }

    public InstabilityReport ScanRecentInstabilityEvents(int hours = 72)
    {
        long ms = (long)Math.Clamp(hours, 1, 168) * 3600L * 1000L;
        string xpath =
            $"*[System[(" +
            $"Provider[@Name='WHEA-Logger'] or " +
            $"Provider[@Name='Microsoft-Windows-Kernel-WHEA'] or " +
            $"Provider[@Name='amdkmdag'] or " +
            $"Provider[@Name='amdwddmg'] or " +
            $"Provider[@Name='Display'] or " +
            $"(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or " +
            $"(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001)" +
            $") and TimeCreated[timediff(@SystemTime) <= {ms}]]]";

        int whea = 0, tdr = 0, kp41 = 0, bugcheck = 0;
        var entries = new List<string>();

        try
        {
            var query = new EventLogQuery("System", PathType.LogName, xpath) { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            EventRecord? rec;
            int inspected = 0;
            while ((rec = reader.ReadEvent()) is not null && inspected < 100)
            {
                using (rec)
                {
                    inspected++;
                    string prov = rec.ProviderName ?? string.Empty;
                    int id = rec.Id;
                    if (prov.Contains("WHEA", StringComparison.OrdinalIgnoreCase)) whea++;
                    else if (prov.Equals("amdkmdag", StringComparison.OrdinalIgnoreCase)
                          || prov.Equals("amdwddmg", StringComparison.OrdinalIgnoreCase)
                          || prov.Equals("Display", StringComparison.OrdinalIgnoreCase)) tdr++;
                    else if (prov.Equals("Microsoft-Windows-Kernel-Power", StringComparison.OrdinalIgnoreCase) && id == 41) kp41++;
                    else if (prov.Equals("Microsoft-Windows-WER-SystemErrorReporting", StringComparison.OrdinalIgnoreCase) && id == 1001) bugcheck++;

                    if (entries.Count < 12)
                    {
                        string ts = rec.TimeCreated?.ToString("dd/MM HH:mm") ?? "--";
                        string level = rec.LevelDisplayName ?? "Aviso";
                        string friendlyProv = prov switch
                        {
                            "WHEA-Logger" or "Microsoft-Windows-Kernel-WHEA" => "Erro de Hardware (WHEA)",
                            "amdkmdag" or "amdwddmg" or "Display" => "Reinício do Driver de Vídeo",
                            "Microsoft-Windows-Kernel-Power" => "Desligamento Inesperado",
                            "Microsoft-Windows-WER-SystemErrorReporting" => "Tela Azul / Reinício Crítico",
                            _ => prov
                        };
                        entries.Add(AppState.Instance.ShowTechnicalDetails
                            ? $"[{ts}] {prov} (ID {id} / {level})"
                            : $"[{ts}] {friendlyProv} ({level})");
                    }
                }
            }

            string summary = (whea + tdr + kp41 + bugcheck) == 0
                ? $"Tudo saudável! Nenhuma falha ou travamento registrado nas últimas {hours} horas."
                : AppState.Instance.ShowTechnicalDetails
                    ? $"Últimas {hours}h: WHEA={whea}, GPU TDR={tdr}, Kernel-Power 41={kp41}, Bugcheck 1001={bugcheck}."
                    : $"Últimas {hours}h: {whea} erro(s) de hardware, {tdr} reinício(s) de vídeo, {kp41} queda(s) de energia e {bugcheck} reinício(s) crítico(s).";

            return new InstabilityReport(whea, tdr, kp41, bugcheck, entries, summary);
        }
        catch (Exception ex)
        {
            return new InstabilityReport(0, 0, 0, 0, Array.Empty<string>(),
                $"Leitura do Event Log indisponível ({ex.Message}).");
        }
    }

    private void SetStatus(string msg)
    {
        AdaptiveRuntimeStatus = msg;
        StatusChanged?.Invoke(msg);
    }

    public void Dispose()
    {
        _externalMonitor.LidStateChanged -= OnLidStateChanged;
        _cts?.Cancel();
        _cts?.Dispose();
    }
}
