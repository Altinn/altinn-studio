namespace Altinn.Studio.Cli.Upgrade;

/// <summary>Text output for the original frontend-v4 and backend-v8 importers.</summary>
internal static class UpgradeConsole
{
    private static readonly AsyncLocal<Writers?> Current = new();

    public static TextWriter Out => Current.Value?.Output ?? throw new InvalidOperationException("No output writer.");
    public static TextWriter Error =>
        Current.Value?.StandardError ?? throw new InvalidOperationException("No error writer.");

    public static IDisposable Use(TextWriter output, TextWriter error)
    {
        var previous = Current.Value;
        Current.Value = new Writers(output, error);
        return new Scope(previous);
    }

    public static void WriteLine(string message) => Out.WriteLine(message);

    public static void WriteErrorLine(string message) => Error.WriteLine(message);

    private sealed record Writers(TextWriter Output, TextWriter StandardError);

    private sealed class Scope(Writers? previous) : IDisposable
    {
        public void Dispose()
        {
            Current.Value = previous;
        }
    }
}
