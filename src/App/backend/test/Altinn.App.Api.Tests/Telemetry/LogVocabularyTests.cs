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
                yield return ($"{relative}:{line}", text[(call.Index + call.Length)..end]);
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

    [GeneratedRegex(
        @"\b(?:_?[lL]ogger|Logger|log|_log)\w*\s*\.\s*Log(?:Trace|Debug|Information|Warning|Error|Critical)?\s*\("
    )]
    private static partial Regex LogCall();

    [GeneratedRegex(@"(?<![$\w])@?""(?<text>(?:[^""\\]|\\.)*)""")]
    private static partial Regex StringLiteral();

    [GeneratedRegex(@"\{(?<name>[^{}:,]+)(?:[,:][^{}]*)?\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\$@?""|@\$""")]
    private static partial Regex InterpolatedString();
}
