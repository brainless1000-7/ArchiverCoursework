using Archiver.Application.Abstractions;
using Archiver.Domain.Archives;

namespace Archiver.Application.Formats;

/// <summary>
/// Творець обробників одного формату (Factory Method). Підклас знає, як створити
/// обробник свого формату і як упізнати файл цього формату за розширенням та
/// сигнатурою. Щоб додати новий формат, достатньо реалізувати <see cref="IArchiveHandler"/>
/// і нового творця та зареєструвати його в <see cref="ArchiveHandlerProvider"/>;
/// фасад та інтерфейс користувача не змінюються.
/// </summary>
public abstract class ArchiveHandlerCreator
{
    public abstract ArchiveFormat Format { get; }

    /// <summary>Розширення файлів у нижньому регістрі, найдовші — першими (".tar.gz" раніше ".gz").</summary>
    public abstract IReadOnlyList<string> Extensions { get; }

    /// <summary>Можливі сигнатури («магічні байти») формату.</summary>
    protected abstract IReadOnlyList<byte[]> Signatures { get; }

    /// <summary>Зсув сигнатури від початку файлу (для ACE він дорівнює 7).</summary>
    protected virtual int SignatureOffset => 0;

    /// <summary>Фабричний метод.</summary>
    public abstract IArchiveHandler CreateHandler();

    public bool MatchesExtension(string path) =>
        Extensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    public bool MatchesSignature(ReadOnlySpan<byte> header)
    {
        foreach (var signature in Signatures)
        {
            if (header.Length >= SignatureOffset + signature.Length &&
                header.Slice(SignatureOffset, signature.Length).SequenceEqual(signature))
                return true;
        }
        return false;
    }
}
