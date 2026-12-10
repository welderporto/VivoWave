using System.IO;
using System.Text.Json;
using VivoWave.Models;

namespace VivoWave.Services;

public sealed class ConfigService
{
    private readonly object _lock = new();
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = true
    };

    public string ConfigDirectory { get; }
    public string ConfigPath { get; }
    public string BackupPath { get; }

    public AppConfig Current { get; private set; }

    public ConfigService()
    {
        ConfigDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "VivoWave");
        ConfigPath = Path.Combine(ConfigDirectory, "config.json");
        BackupPath = Path.Combine(ConfigDirectory, "config.json.bak");
        Current = LoadInternal();
    }

    private AppConfig LoadInternal()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var text = File.ReadAllText(ConfigPath);
                    var cfg = JsonSerializer.Deserialize<AppConfig>(text, _jsonOptions);
                    if (cfg is not null) return cfg;
                }
            }
            catch
            {
                try
                {
                    if (File.Exists(BackupPath))
                    {
                        var text = File.ReadAllText(BackupPath);
                        var cfg = JsonSerializer.Deserialize<AppConfig>(text, _jsonOptions);
                        if (cfg is not null) return cfg;
                    }
                }
                catch { }
            }
            return new AppConfig();
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            Directory.CreateDirectory(ConfigDirectory);
            var tmpPath = ConfigPath + ".tmp";
            var json = JsonSerializer.Serialize(Current, _jsonOptions);
            File.WriteAllText(tmpPath, json);
            if (File.Exists(ConfigPath))
            {
                File.Copy(ConfigPath, BackupPath, overwrite: true);
            }
            File.Move(tmpPath, ConfigPath, overwrite: true);
        }
    }

    public void Update(Action<AppConfig> mutator)
    {
        lock (_lock)
        {
            mutator(Current);
            Save();
        }
    }

    public (bool Success, string Message) ExportTo(string destinationPath)
    {
        try
        {
            lock (_lock)
            {
                string? dir = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(Current, _jsonOptions);
                File.WriteAllText(destinationPath, json);
            }
            return (true, $"Configurações exportadas com sucesso para {Path.GetFileName(destinationPath)}.");
        }
        catch (Exception ex)
        {
            return (false, $"Não foi possível exportar as configurações ({ex.Message}).");
        }
    }

    public (bool Success, string Message) ImportFrom(string sourcePath)
    {
        try
        {
            if (!File.Exists(sourcePath))
                return (false, "Arquivo de configurações não encontrado.");

            string json = File.ReadAllText(sourcePath);
            var parsed = JsonSerializer.Deserialize<AppConfig>(json, _jsonOptions);
            if (parsed is null)
                return (false, "O arquivo selecionado não contém configurações válidas do VivoWave.");

            parsed.AcProfile ??= new PowerProfilePreset();
            parsed.DcProfile ??= new PowerProfilePreset();
            parsed.GameProfiles ??= new List<GameProfileRule>();
            parsed.EcoQoSProcesses ??= new List<EcoQoSRule>();

            lock (_lock)
            {
                Current = parsed;
                Save();
            }
            return (true, $"Configurações importadas e aplicadas de {Path.GetFileName(sourcePath)}.");
        }
        catch (Exception ex)
        {
            return (false, $"Não foi possível importar o arquivo JSON ({ex.Message}).");
        }
    }
}
