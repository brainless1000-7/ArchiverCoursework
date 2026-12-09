using System.Text.Json;
using Archiver.Application.Settings;

namespace Archiver.Infrastructure.Settings;

/// <summary>Читання appsettings.json. Відсутній чи пошкоджений файл не заважає запуску.</summary>
public static class AppSettingsLoader
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true
    };

    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new AppSettings();
        }
        catch (JsonException)
        {
            // Пошкоджений файл налаштувань: працюємо зі значеннями за замовчуванням.
        }
        return new AppSettings();
    }

    public static void Save(string path, AppSettings settings) =>
        File.WriteAllText(path, JsonSerializer.Serialize(settings, Options));
}
