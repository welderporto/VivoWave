using System.Management;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32;

namespace VivoWave.Services;

public sealed record AsusServiceInfo(
    string Name,
    string DisplayName,
    string Status,
    string StartType,
    bool IsTouchpadService);

public sealed class AsusServicesManager
{
    public static readonly string[] MyAsusControllableServices =
    {
        "AsusAppService",
        "ASUSOptimization",
        "ASUSSoftwareManager",
        "ASUSSwitch",
        "ASUSSystemAnalysis",
        "ASUSSystemDiagnosis"
    };

    public const string TouchpadServiceName = "AsusPTPService";

    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool RestartAsAdministrator(string? pendingAction = null, string? targetTab = null)
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return false;

            var args = new List<string> { "--elevating" };
            if (!string.IsNullOrWhiteSpace(pendingAction))
                args.Add($"--pending-action={pendingAction}");
            if (!string.IsNullOrWhiteSpace(targetTab))
                args.Add($"--open-tab={targetTab}");

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = exePath,
                Arguments = string.Join(" ", args),
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public List<AsusServiceInfo> GetStatuses()
    {
        var allNames = MyAsusControllableServices.Append(TouchpadServiceName).ToList();
        var result = new List<AsusServiceInfo>(allNames.Count);

        foreach (var name in allNames)
        {
            try
            {
                using var sc = new ServiceController(name);
                string status = sc.Status.ToString();
                string startType = ReadStartType(name);
                result.Add(new AsusServiceInfo(
                    name,
                    sc.DisplayName,
                    status,
                    startType,
                    string.Equals(name, TouchpadServiceName, StringComparison.OrdinalIgnoreCase)));
            }
            catch
            {
                result.Add(new AsusServiceInfo(
                    name,
                    name,
                    "Não encontrado",
                    "—",
                    string.Equals(name, TouchpadServiceName, StringComparison.OrdinalIgnoreCase)));
            }
        }
        return result;
    }

    public List<string> GetInstalledControllableServiceNames()
    {
        try
        {
            var installedSet = ServiceController.GetServices()
                .Select(s =>
                {
                    string name = s.ServiceName;
                    s.Dispose();
                    return name;
                })
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return MyAsusControllableServices
                .Where(installedSet.Contains)
                .ToList();
        }
        catch
        {
            return MyAsusControllableServices.ToList();
        }
    }

    public int CountInstalledMyAsusServices() => GetInstalledControllableServiceNames().Count;

    public int CountRunningMyAsusServices() =>
        GetStatuses().Count(s => !s.IsTouchpadService && s.Status == "Running");

    public int CountPausedMyAsusServices()
    {
        var installed = GetInstalledControllableServiceNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (installed.Count == 0) return 0;

        return GetStatuses().Count(s =>
            !s.IsTouchpadService &&
            installed.Contains(s.Name) &&
            (string.Equals(s.Status, "Stopped", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(s.Status, "StopPending", StringComparison.OrdinalIgnoreCase)));
    }

    public bool HasPausedMyAsusServices() => CountPausedMyAsusServices() > 0;

    public (bool Success, string Message) PauseMyAsusServices(bool persistManualStartup = true)
    {
        if (!IsAdministrator())
            return (false, "É necessário executar como Administrador para pausar os serviços ASUS.");

        var installed = GetInstalledControllableServiceNames();
        if (installed.Count == 0)
            return (true, "Nenhum serviço em segundo plano do MyASUS foi encontrado neste sistema.");

        int stopped = 0;
        var errors = new List<string>();
        foreach (var name in installed)
        {
            try
            {
                using var sc = new ServiceController(name);
                if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                }
                if (persistManualStartup)
                {
                    SetServiceStartMode(name, "Manual");
                }
                stopped++;
            }
            catch (Exception ex)
            {
                errors.Add($"{name}: {ex.Message}");
            }
        }

        if (errors.Count > 0)
            return (false, $"Pausados {stopped}/{installed.Count} serviços. Detalhes: {string.Join("; ", errors)}");

        if (!persistManualStartup)
        {
            return (true, AppState.Instance.ShowTechnicalDetails
                ? $"{stopped}/{installed.Count} serviços MyASUS/SCI pausados apenas nesta sessão (tipo de inicialização preservado)."
                : "Controle Completo ativado apenas para esta sessão (o MyASUS voltará ao fechar o VivoWave ou reiniciar o computador).");
        }

        return (true, AppState.Instance.ShowTechnicalDetails
            ? $"{stopped}/{installed.Count} serviços MyASUS/SCI pausados (Startup=Manual). Driver ACPI\\ASUS2018 e AsusPTPService preservados."
            : "Controle Completo ativado permanentemente: os serviços em segundo plano do MyASUS foram pausados com segurança.");
    }

    public (bool Success, string Message) RestoreMyAsusServices()
    {
        if (!IsAdministrator())
            return (false, "É necessário executar como Administrador para reativar os serviços ASUS.");

        var installed = GetInstalledControllableServiceNames();
        if (installed.Count == 0)
            return (true, "Nenhum serviço em segundo plano do MyASUS foi encontrado neste sistema.");

        int started = 0;
        var errors = new List<string>();
        foreach (var name in installed)
        {
            try
            {
                SetServiceStartMode(name, "Automatic");
                using var sc = new ServiceController(name);
                if (sc.Status != ServiceControllerStatus.Running && sc.Status != ServiceControllerStatus.StartPending)
                {
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
                }
                started++;
            }
            catch (Exception ex)
            {
                errors.Add($"{name}: {ex.Message}");
            }
        }

        if (errors.Count > 0)
            return (false, $"Iniciados {started}/{installed.Count} serviços. Detalhes: {string.Join("; ", errors)}");

        return (true, AppState.Instance.ShowTechnicalDetails
            ? $"{started}/{installed.Count} serviços MyASUS/SCI restaurados para Automatic e iniciados."
            : "Serviços originais do MyASUS reativados com sucesso.");
    }

    private static string ReadStartType(string serviceName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            if (key?.GetValue("Start") is int startVal)
            {
                return startVal switch
                {
                    2 => "Automatic",
                    3 => "Manual",
                    4 => "Disabled",
                    _ => startVal.ToString()
                };
            }
        }
        catch { }
        return "Desconhecido";
    }

    private static void SetServiceStartMode(string serviceName, string mode)
    {
        using var obj = new ManagementObject($"Win32_Service.Name='{serviceName}'");
        using var inParams = obj.GetMethodParameters("ChangeStartMode");
        inParams["StartMode"] = mode;
        obj.InvokeMethod("ChangeStartMode", inParams, null);
    }
}
