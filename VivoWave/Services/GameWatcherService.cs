using System.Diagnostics;
using VivoWave.Models;

namespace VivoWave.Services;

public sealed class GameWatcherService : IDisposable
{
    private readonly ConfigService _config;
    private readonly AtkAcpiService _acpi;
    private readonly WindowsPowerService _power;
    private readonly EcoQoSService _ecoQoS;
    private readonly GameDiscoveryService _discovery;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private GameProfileRule? _activeRule;
    private int? _preGameAcpiMode;
    private WindowsPowerState? _preGamePowerState;
    private bool _gameUsedAc;
    private bool _gameChangedOverlay;
    private readonly List<System.Action> _restoreProcessSettings = new();

    public event System.Action<GameProfileRule?>? ActiveGameChanged;
    public GameProfileRule? ActiveRule => _activeRule;
    public bool IsActiveRuleAutoDetected { get; private set; }

    public GameWatcherService(
        ConfigService config,
        AtkAcpiService acpi,
        WindowsPowerService power,
        EcoQoSService ecoQoS,
        GameDiscoveryService discovery)
    {
        _config = config;
        _acpi = acpi;
        _power = power;
        _ecoQoS = ecoQoS;
        _discovery = discovery;
    }

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loopTask = Task.Run(() => WatchLoopAsync(token));
    }

    public async Task StopAsync()
    {
        if (_cts is null) return;
        _cts.Cancel();
        if (_loopTask is not null)
        {
            try { await _loopTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _cts.Dispose();
        _cts = null;
        _loopTask = null;
    }

    private async Task WatchLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { Tick(); }
                catch (Exception ex) { Trace.TraceError("Perfil de jogo: {0}", ex); }
            }
        }
        finally
        {
            if (_activeRule is not null)
            {
                try { RestorePreGameState(); }
                catch (Exception ex) { Trace.TraceError("Restauração do perfil de jogo: {0}", ex); }
            }
        }
    }

    private void Tick()
    {
        var cfg = _config.Current;
        RetryOverlayRestore(true, cfg.PendingGameAcOverlay);
        RetryOverlayRestore(false, cfg.PendingGameDcOverlay);
        var rules = cfg.GameProfiles.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.ProcessName)).ToList();

        if (rules.Count == 0 && !cfg.AutoDetectGamesEnabled)
        {
            if (_activeRule is not null)
                RestorePreGameState();
            return;
        }

        var runningNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try { runningNames.Add(p.ProcessName); }
            catch { }
            finally { p.Dispose(); }
        }

        // 1. Prioridade máxima: regras manuais configuradas pelo usuário
        var matched = rules.FirstOrDefault(r => runningNames.Contains(EcoQoSService.NormalizeName(r.ProcessName)));
        bool isAuto = false;

        // 2. Identificador automático de jogos (catálogo ou janela 3D em tela cheia)
        if (matched is null && cfg.AutoDetectGamesEnabled)
        {
            var autoGame = _discovery.DetectRunningGameProcess(runningNames);
            if (autoGame is not null)
            {
                if (IsActiveRuleAutoDetected
                    && _activeRule is not null
                    && string.Equals(EcoQoSService.NormalizeName(_activeRule.ProcessName), autoGame.ProcessName, StringComparison.OrdinalIgnoreCase))
                {
                    return; // Mesmo jogo detectado automaticamente ainda em execução
                }

                isAuto = true;
                matched = new GameProfileRule
                {
                    Enabled = true,
                    Name = $"{autoGame.DisplayName} (Auto - {autoGame.Method})",
                    ProcessName = autoGame.ProcessName + ".exe",
                    AcpiMode = cfg.AutoGameAcpiMode,
                    WindowsOverlayGuid = cfg.AutoGameOverlayGuid,
                    PerfBoostMode = cfg.AutoGameBoostMode,
                    ProcFreqMaxMhz = 0,
                    ThrottleBackgroundProcesses = cfg.AutoGameThrottleBackground
                };
            }
        }

        if (matched is not null && !ReferenceEquals(matched, _activeRule))
        {
            if (_activeRule is not null)
                RestorePreGameState();

            _gameUsedAc = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            _preGameAcpiMode = AppState.Instance.IsExclusiveModeActive ? _acpi.GetFanMode() : null;
            _preGamePowerState = _power.ReadCurrentState();
            _activeRule = matched;
            IsActiveRuleAutoDetected = isAuto;
            ApplyRule(matched);
            ActiveGameChanged?.Invoke(_activeRule);
        }
        else if (matched is null && _activeRule is not null)
        {
            RestorePreGameState();
        }
    }

    private void ApplyRule(GameProfileRule rule)
    {
        if (AppState.Instance.IsExclusiveModeActive)
        {
            _acpi.SetFanMode(rule.AcpiMode);
        }

        var before = _preGamePowerState!;
        bool isAc = _gameUsedAc;
        Guid originalOverlay = isAc ? before.AcOverlay : before.DcOverlay;
        Guid? pendingOverlay = isAc ? _config.Current.PendingGameAcOverlay : _config.Current.PendingGameDcOverlay;
        if (pendingOverlay is null && Guid.TryParse(rule.WindowsOverlayGuid, out var ov) && ov != originalOverlay)
        {
            SavePendingOverlay(isAc, originalOverlay);
            _gameChangedOverlay = true;
            var result = _power.ApplyOverlayForPowerSource(isAc, ov);
            if (!result.Success) Trace.TraceWarning(result.Message);
        }

        int minPct = isAc ? _config.Current.AcProfile.ProcThrottleMinPct : _config.Current.DcProfile.ProcThrottleMinPct;
        var processor = _power.ApplyProcessorSettings(before.ActiveScheme, isAc, rule.PerfBoostMode, rule.ProcFreqMaxMhz, minPct);
        if (!processor.Success) Trace.TraceWarning(processor.Message);

        if (rule.ThrottleBackgroundProcesses)
        {
            var targets = _config.Current.EcoQoSProcesses.Where(e => e.Enabled)
                .Select(e => EcoQoSService.NormalizeName(e.ProcessName)).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var target in targets)
            {
                foreach (var process in Process.GetProcessesByName(target))
                {
                    using (process)
                    {
                        if (_ecoQoS.ApplyTemporarily(process.Id) is { } restore)
                            _restoreProcessSettings.Add(restore);
                    }
                }
            }
        }
    }

    private void RestorePreGameState()
    {
        _activeRule = null;
        IsActiveRuleAutoDetected = false;

        foreach (var restore in _restoreProcessSettings)
            restore();
        _restoreProcessSettings.Clear();

        if (AppState.Instance.IsExclusiveModeActive && _preGameAcpiMode is int prevMode)
        {
            _acpi.SetFanMode(prevMode);
        }

        if (_preGamePowerState is not null)
        {
            bool isAc = _gameUsedAc;
            var ov = isAc ? _preGamePowerState.AcOverlay : _preGamePowerState.DcOverlay;
            var processor = _power.ApplyProcessorSettings(_preGamePowerState.ActiveScheme,
                isAc,
                isAc ? _preGamePowerState.AcPerfBoostMode : _preGamePowerState.DcPerfBoostMode,
                isAc ? _preGamePowerState.AcProcFreqMaxMhz : _preGamePowerState.DcProcFreqMaxMhz,
                isAc ? _preGamePowerState.AcProcThrottleMinPct : _preGamePowerState.DcProcThrottleMinPct);
            if (!processor.Success) Trace.TraceWarning(processor.Message);
            if (_gameChangedOverlay)
            {
                _gameChangedOverlay = false;
                RetryOverlayRestore(isAc, ov);
            }
        }

        _preGameAcpiMode = null;
        _preGamePowerState = null;
        ActiveGameChanged?.Invoke(null);
    }

    private void RetryOverlayRestore(bool isAc, Guid? overlay)
    {
        if (overlay is not Guid original || (_gameChangedOverlay && isAc == _gameUsedAc)) return;
        var (ac, dc) = WindowsPowerService.ReadConfiguredOverlays();
        if ((isAc ? ac : dc) == original || _power.ApplyOverlayForPowerSource(isAc, original).Success)
            SavePendingOverlay(isAc, null);
    }

    private void SavePendingOverlay(bool isAc, Guid? overlay) => _config.Update(c =>
    {
        if (isAc) c.PendingGameAcOverlay = overlay;
        else c.PendingGameDcOverlay = overlay;
    });

    public void Dispose() => StopAsync().GetAwaiter().GetResult();
}
