using System.Diagnostics;
using System.Reflection;

namespace Nexus.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute { }

public sealed class AssertionException : Exception { public AssertionException(string m) : base(m) { } }

public static class Assert
{
    public static void True(bool c, string msg = "esperado verdadeiro") { if (!c) throw new AssertionException(msg); }
    public static void False(bool c, string msg = "esperado falso") { if (c) throw new AssertionException(msg); }
    public static void Equal<T>(T expected, T actual, string msg = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionException($"esperado <{expected}>, obtido <{actual}> {msg}");
    }
    public static void NotEqual<T>(T a, T b) { if (EqualityComparer<T>.Default.Equals(a, b)) throw new AssertionException($"não deveria ser <{a}>"); }
    public static T NotNull<T>(T? v, string msg = "esperado não nulo") where T : class => v ?? throw new AssertionException(msg);
    public static T HasValue<T>(T? v, string msg = "esperado valor") where T : struct => v ?? throw new AssertionException(msg);
    public static void Null(object? v, string msg = "") { if (v != null) throw new AssertionException($"esperado nulo, obtido <{v}> {msg}"); }
    public static void Contains(string part, string? whole) { if (whole == null || !whole.Contains(part)) throw new AssertionException($"\"{part}\" não encontrado em \"{whole}\""); }
    public static void DoesNotContain(string part, string? whole) { if (whole != null && whole.Contains(part)) throw new AssertionException($"\"{part}\" não deveria aparecer em \"{whole}\""); }
    public static void Less(double a, double b, string what = "") { if (!(a < b)) throw new AssertionException($"{what}: {a} deveria ser < {b}"); }
    public static TEx Throws<TEx>(Action a) where TEx : Exception
    {
        try { a(); }
        catch (TEx e) { return e; }
        catch (Exception e) { throw new AssertionException($"esperada {typeof(TEx).Name}, obtida {e.GetType().Name}: {e.Message}"); }
        throw new AssertionException($"esperada exceção {typeof(TEx).Name}");
    }
}

public static class Runner
{
    public static int Main(string[] args)
    {
        string? filter = args.FirstOrDefault();
        var tests = typeof(Runner).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.GetCustomAttribute<TestAttribute>() != null).Select(m => (t, m)))
            .Where(x => filter == null || $"{x.t.Name}.{x.m.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.t.Name).ThenBy(x => x.m.Name).ToList();
        int passed = 0, failed = 0;
        var sw = Stopwatch.StartNew();
        var failures = new List<string>();
        foreach (var (type, method) in tests)
        {
            string name = $"{type.Name}.{method.Name}";
            object? inst = null;
            var t0 = Stopwatch.StartNew();
            try
            {
                inst = Activator.CreateInstance(type);
                var r = method.Invoke(inst, null);
                if (r is Task task) task.GetAwaiter().GetResult();
                passed++;
                Console.WriteLine($"  ok    {name} ({t0.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                failed++;
                failures.Add($"{name}: {inner.GetType().Name}: {inner.Message}");
                Console.WriteLine($"  FALHA {name}: {inner.GetType().Name}: {inner.Message}");
                if (inner is not AssertionException) Console.WriteLine(inner.StackTrace);
            }
            finally { (inst as IDisposable)?.Dispose(); }
        }
        Console.WriteLine();
        Console.WriteLine($"{passed} passaram, {failed} falharam, {tests.Count} no total ({sw.Elapsed.TotalSeconds:0.0} s)");
        foreach (var f in failures) Console.WriteLine(" - " + f);
        return failed == 0 && tests.Count > 0 ? 0 : 1;
    }
}
