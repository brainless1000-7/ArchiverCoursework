using Archiver.Domain.Archives;

namespace Archiver.Domain.Errors;

/// <summary>Базовий виняток предметної області. Повідомлення показується користувачу як є.</summary>
public class ArchiveException : Exception
{
    public ArchiveException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Архів містить запис, що виходить за межі каталогу розпакування (Zip Slip).</summary>
public sealed class UnsafeArchiveException : ArchiveException
{
    public UnsafeArchiveException(string entryPath)
        : base($"Архів містить небезпечний шлях «{entryPath}». Розпакування скасовано.")
    {
        EntryPath = entryPath;
    }

    public string EntryPath { get; }
}

/// <summary>Операція не підтримується обраним форматом.</summary>
public sealed class CapabilityNotSupportedException : ArchiveException
{
    public CapabilityNotSupportedException(ArchiveFormat format, ArchiveCapabilities capability)
        : base($"Формат {format.DisplayName()} не підтримує операцію «{Describe(capability)}».")
    {
        Format = format;
        Capability = capability;
    }

    public ArchiveFormat Format { get; }
    public ArchiveCapabilities Capability { get; }

    private static string Describe(ArchiveCapabilities c) => c switch
    {
        ArchiveCapabilities.Create => "створення архіву",
        ArchiveCapabilities.Modify => "зміна вмісту",
        ArchiveCapabilities.Comment => "запис коментаря",
        ArchiveCapabilities.Extract => "розпакування",
        ArchiveCapabilities.Test => "тестування",
        _ => c.ToString()
    };
}

/// <summary>Не знайдено зовнішню утиліту, через яку працює адаптер формату.</summary>
public sealed class ExternalToolMissingException : ArchiveException
{
    public ExternalToolMissingException(string toolName, string hint)
        : base($"Не знайдено утиліту «{toolName}». {hint}")
    {
        ToolName = toolName;
    }

    public string ToolName { get; }
}

/// <summary>Файл не є архівом відомого формату або його заголовок пошкоджено.</summary>
public sealed class UnknownArchiveFormatException : ArchiveException
{
    public UnknownArchiveFormatException(string path)
        : base($"Не вдалося визначити формат файлу «{Path.GetFileName(path)}».") { }
}
