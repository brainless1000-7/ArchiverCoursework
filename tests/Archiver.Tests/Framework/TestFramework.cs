using System.Diagnostics;
using System.Reflection;

namespace Archiver.Tests.Framework;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute(string? description = null) : Attribute
{
    public string? Description { get; } = description;
}

public sealed class AssertionException(string message) : Exception(message);

public static class Assert
{
    public static void True(bool condition, string message = "Очікувалось true")
    {
        if (!condition) throw new AssertionException(message);
    }

    public static void False(bool condition, string message = "Очікувалось false") => True(!condition, message);

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionException(message ?? $"Очікувалось «{expected}», отримано «{actual}»");
    }

    public static void NotNull(object? value, string message = "Очікувалось не null")
    {
        if (value is null) throw new AssertionException(message);
    }

    public static void Sequence<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        var e = expected.ToList();
        var a = actual.ToList();
        if (!e.SequenceEqual(a))
            throw new AssertionException($"Очікувалось [{string.Join(", ", e)}], отримано [{string.Join(", ", a)}]");
    }

    public static async Task<TException> ThrowsAsync<TException>(Func<Task> action) where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new AssertionException($"Очікувався {typeof(TException).Name}, отримано {ex.GetType().Name}: {ex.Message}");
        }
        throw new AssertionException($"Очікувався {typeof(TException).Name}, але виняток не виникнув");
    }
}

/// <summary>Тимчасовий каталог, що видаляється після тесту.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "archiver-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string relative, string content)
    {
        var full = Combine(relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);
        return full;
    }

    public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public static class TestRunner
{
    public static async Task<int> RunAsync(string? filter)
    {
        var tests = Assembly.GetExecutingAssembly().GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
                .Select(m => (Type: t, Method: m, Attr: m.GetCustomAttribute<TestAttribute>())))
            .Where(x => x.Attr is not null)
            .Where(x => filter is null || $"{x.Type.Name}.{x.Method.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Type.Name).ThenBy(x => x.Method.MetadataToken)
            .ToList();

        int passed = 0, failed = 0;
        var total = Stopwatch.StartNew();
        string? currentGroup = null;

        foreach (var (type, method, attr) in tests)
        {
            if (type.Name != currentGroup)
            {
                currentGroup = type.Name;
                Console.WriteLine();
                Console.WriteLine($"== {type.Name}");
            }

            var sw = Stopwatch.StartNew();
            try
            {
                var instance = method.IsStatic ? null : Activator.CreateInstance(type);
                var result = method.Invoke(instance, null);
                if (result is Task task) await task;
                passed++;
                Console.WriteLine($"  [PASS] {method.Name} ({sw.ElapsedMilliseconds} мс){(attr!.Description is null ? "" : " — " + attr.Description)}");
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException tie ? tie.InnerException ?? ex : ex;
                failed++;
                Console.WriteLine($"  [FAIL] {method.Name}: {inner.GetType().Name}: {inner.Message}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Разом: {tests.Count}, успішно: {passed}, з помилками: {failed}, час: {total.Elapsed.TotalSeconds:0.0} с");
        return failed == 0 ? 0 : 1;
    }
}
