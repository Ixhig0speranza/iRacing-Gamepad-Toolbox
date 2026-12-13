using System.Diagnostics;
using System.Reflection;

namespace IRacingGamepadToolbox.Core.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class FactAttribute : Attribute
{
}

public sealed class AssertionException(string message) : Exception(message);

public static class Assert
{
    public static void True(bool condition, string? message = null)
    {
        if (!condition)
            throw new AssertionException(message ?? "Expected condition to be true, but was false.");
    }

    public static void False(bool condition, string? message = null)
    {
        if (condition)
            throw new AssertionException(message ?? "Expected condition to be false, but was true.");
    }

    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionException($"Expected <{expected}>, but got <{actual}>.");
    }

    public static void Equal(double expected, double actual, double tolerance = 1e-6)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new AssertionException($"Expected <{expected}> (±{tolerance}), but got <{actual}>.");
    }

    public static void Equal(float expected, float actual, float tolerance = 1e-4f)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new AssertionException($"Expected <{expected}> (±{tolerance}), but got <{actual}>.");
    }

    public static void InRange(double actual, double low, double high)
    {
        if (actual < low || actual > high)
            throw new AssertionException($"Expected value in [{low}, {high}], but got <{actual}>.");
    }

    public static void NotNull(object? value, string? message = null)
    {
        if (value is null)
            throw new AssertionException(message ?? "Expected non-null value.");
    }
}

internal static class TestRunnerProgram
{
    private static int Main()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var methods = assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                .Where(m => m.GetCustomAttribute<FactAttribute>() is not null)
                .OrderBy(m => m.Name, StringComparer.Ordinal)
                .Select(m => (Type: t, Method: m)))
            .ToList();

        int passed = 0;
        int failed = 0;
        var totalSw = Stopwatch.StartNew();

        Console.WriteLine($"IRacingGamepadToolbox.Core.Tests — Running {methods.Count} test(s)...");
        foreach (var (type, method) in methods)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                object? instance = method.IsStatic ? null : Activator.CreateInstance(type);
                method.Invoke(instance, null);
                sw.Stop();
                passed++;
                Console.WriteLine($"  [PASS] {type.Name}.{method.Name} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (TargetInvocationException ex)
            {
                sw.Stop();
                failed++;
                var inner = ex.InnerException ?? ex;
                Console.WriteLine($"  [FAIL] {type.Name}.{method.Name} ({sw.ElapsedMilliseconds} ms)");
                Console.WriteLine($"         {inner.GetType().Name}: {inner.Message}");
            }
            catch (Exception ex)
            {
                sw.Stop();
                failed++;
                Console.WriteLine($"  [FAIL] {type.Name}.{method.Name} ({sw.ElapsedMilliseconds} ms)");
                Console.WriteLine($"         {ex.GetType().Name}: {ex.Message}");
            }
        }

        totalSw.Stop();
        Console.WriteLine($"Summary: {passed} passed, {failed} failed, {methods.Count} total ({totalSw.ElapsedMilliseconds} ms).");
        return failed == 0 ? 0 : 1;
    }
}
