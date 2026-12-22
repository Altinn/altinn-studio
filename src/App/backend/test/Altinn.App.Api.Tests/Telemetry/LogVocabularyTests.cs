using System.Reflection;
using System.Text.RegularExpressions;
using Altinn.App.Core.Features;

namespace Altinn.App.Api.Tests;

// Logs name their values with the attribute names spans use, kept as constants in Telemetry, so a query finds a value
// under one name in every signal. These tests read the libraries' source, since a log template is only a string.
public partial class LogVocabularyTests
{
    [Fact]
    public void Every_log_placeholder_is_a_telemetry_label()
    {
        var labels = TelemetryLabels();
        var unknown = LogCalls()
            .SelectMany(call =>
                Placeholders(call.Arguments)
                    .Where(name => !labels.Contains(name))
                    .Select(name => $"{call.Where}: {{{name}}}")
            )
            .ToList();

        Assert.Empty(unknown);
    }

    [Fact]
    public void No_log_message_is_built_with_interpolation()
    {
        var interpolated = LogCalls()
            .Where(call => InterpolatedString().IsMatch(call.Arguments))
            .Select(call => call.Where)
            .ToList();

        Assert.Empty(interpolated);
    }

    [Fact]
    public void Every_log_message_is_text_these_tests_can_read()
    {
        var unreadable = LogCalls()
            .Where(call => !StringLiteral().IsMatch(call.Arguments))
            .Select(call => call.Where.Split(':')[0].Replace('\\', '/'))
            .ToList();

        Assert.Equal(
            [
                // A debug listing of the app's endpoints, for the console.
                "Altinn.App.Api/Infrastructure/Middleware/ScopeAuthorizationMiddleware.cs",
                // The events' own logging method, which takes constant messages and fields named by the labels.
                "Altinn.App.Core/Features/Telemetry/Telemetry.Events.cs",
            ],
            unreadable.Order(StringComparer.Ordinal)
        );
    }

    private static HashSet<string> TelemetryLabels()
    {
        const BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        return typeof(Telemetry)
            .GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .SelectMany(type => type.GetFields(Fields))
            .Where(field => field.FieldType == typeof(string))
            .Select(field => (string?)field.GetValue(null))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
    }

    private static IEnumerable<string> Placeholders(string arguments) =>
        StringLiteral()
            .Matches(arguments)
            .SelectMany(literal => Placeholder().Matches(literal.Groups["text"].Value))
            .Select(placeholder => placeholder.Groups["name"].Value.TrimStart('@'));

    private static IEnumerable<(string Where, string Arguments)> LogCalls()
    {
        var src = SourceDirectory();
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(src, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin"))
                continue;

            var text = File.ReadAllText(file);
            var constants = StringConstant()
                .Matches(text)
                .ToLookup(constant => constant.Groups["name"].Value, constant => constant.Groups["value"].Value);
            foreach (Match call in LogCall().Matches(text))
            {
                int depth = 1;
                int end = call.Index + call.Length;
                while (end < text.Length && depth > 0)
                {
                    depth += text[end] switch
                    {
                        '(' => 1,
                        ')' => -1,
                        _ => 0,
                    };
                    end++;
                }
                int line = text.AsSpan(0, call.Index).Count('\n') + 1;
                var arguments = text[(call.Index + call.Length)..end];
                // A message in a constant is read as if it stood in the call.
                var messages = Identifier()
                    .Matches(StringLiteral().Replace(arguments, ""))
                    .SelectMany(identifier => constants[identifier.Value]);
                yield return ($"{relative}:{line}", string.Join('\n', messages.Prepend(arguments)));
            }
        }
    }

    private static string SourceDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Altinn.App.Core");
            if (Directory.Exists(candidate))
                return Path.Combine(dir.FullName, "src");
        }
        throw new DirectoryNotFoundException("Could not find the app backend's src directory.");
    }

    [GeneratedRegex(@"\.\s*Log(?:Trace|Debug|Information|Warning|Error|Critical)?\s*\(")]
    private static partial Regex LogCall();

    [GeneratedRegex(@"(?<![$\w])@?""(?<text>(?:[^""\\]|\\.)*)""")]
    private static partial Regex StringLiteral();

    [GeneratedRegex(@"\bconst\s+string\s+(?<name>\w+)\s*=(?<value>(?:[^;""]|""(?:[^""\\]|\\.)*"")*);")]
    private static partial Regex StringConstant();

    [GeneratedRegex(@"\b[A-Za-z_]\w*\b")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"\{(?<name>[^{}:,]+)(?:[,:][^{}]*)?\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\$@?""|@\$""")]
    private static partial Regex InterpolatedString();
}
