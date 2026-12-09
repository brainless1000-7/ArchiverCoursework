namespace Archiver.Domain.Archives;

/// <summary>Формати архівів, які підтримує застосунок.</summary>
public enum ArchiveFormat
{
    Zip,
    TarGz,
    Rar,
    Ace
}

/// <summary>
/// Можливості обробника конкретного формату. Інтерфейс користувача вмикає
/// або вимикає команди відповідно до цих прапорців, тому обмеження формату
/// (наприклад, ACE лише для читання) не потребують окремих перевірок у вікнах.
/// </summary>
[Flags]
public enum ArchiveCapabilities
{
    None = 0,
    List = 1,
    Extract = 2,
    Test = 4,
    Create = 8,
    Modify = 16,
    Comment = 32,

    ReadOnly = List | Extract | Test,
    Full = ReadOnly | Create | Modify | Comment
}

public static class ArchiveFormatExtensions
{
    public static string DisplayName(this ArchiveFormat format) => format switch
    {
        ArchiveFormat.Zip => "ZIP (.zip)",
        ArchiveFormat.TarGz => "TAR.GZ (.tar.gz)",
        ArchiveFormat.Rar => "RAR (.rar)",
        ArchiveFormat.Ace => "ACE (.ace)",
        _ => format.ToString()
    };

    public static string DefaultExtension(this ArchiveFormat format) => format switch
    {
        ArchiveFormat.Zip => ".zip",
        ArchiveFormat.TarGz => ".tar.gz",
        ArchiveFormat.Rar => ".rar",
        ArchiveFormat.Ace => ".ace",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };
}
