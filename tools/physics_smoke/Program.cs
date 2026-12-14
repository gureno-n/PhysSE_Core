using System.Reflection;

var checks = Assembly.GetExecutingAssembly().GetTypes()
    .Where(type => type.Name.EndsWith("Checks", StringComparison.Ordinal))
    .OrderBy(type => type.Name, StringComparer.Ordinal)
    .ToList();

if (checks.Count == 0)
{
    Console.Error.WriteLine("No physics smoke checks were discovered.");
    return 1;
}

var failures = 0;
foreach (var check in checks)
{
    try
    {
        var run = check.GetMethod("Run", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null, types: Type.EmptyTypes, modifiers: null)
            ?? throw new InvalidOperationException("Missing static Run() entry point.");
        run.Invoke(null, null);
        Console.WriteLine($"PASS {check.Name}");
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"FAIL {check.Name}: {error.InnerException ?? error}");
        failures++;
    }
}
Console.WriteLine($"{checks.Count - failures}/{checks.Count} physics smoke groups passed.");
return failures == 0 ? 0 : 1;
