namespace Archiver.Application.Settings;

/// <summary>Налаштування застосунку з файлу appsettings.json.</summary>
public sealed class AppSettings
{
    /// <summary>Шлях до файлу бази даних. Підтримує змінні середовища (%LOCALAPPDATA%).</summary>
    public string DatabasePath { get; set; } = @"%LOCALAPPDATA%\Archiver\archiver_data.db";

    /// <summary>Шлях до rar.exe. Якщо не задано — пошук у PATH і в каталозі WinRAR.</summary>
    public string? RarExecutablePath { get; set; }

    /// <summary>Шлях до unace.exe. Якщо не задано — пошук у PATH і поруч із застосунком.</summary>
    public string? UnAceExecutablePath { get; set; }

    public string NodeName { get; set; } = Environment.MachineName;
    public int PeerPort { get; set; } = 47800;
    public int DiscoveryPort { get; set; } = 47801;
    public bool StartNetworkOnLaunch { get; set; } = true;
    public string IncomingDirectory { get; set; } = @"%USERPROFILE%\Downloads\Archiver";
    public long MaxIncomingFileSizeMb { get; set; } = 4096;

    public string DefaultCompression { get; set; } = "adaptive";
    public string DefaultChecksum { get; set; } = "SHA-256";
    public int DefaultVolumeSizeMb { get; set; } = 100;

    public static string Expand(string path) =>
        Environment.ExpandEnvironmentVariables(path).Replace('\\', Path.DirectorySeparatorChar);
}
