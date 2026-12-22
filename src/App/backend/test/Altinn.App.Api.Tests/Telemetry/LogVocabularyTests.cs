using System.Reflection;
using System.Text;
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
                Placeholders(call.Message ?? "")
                    .Where(name => !labels.Contains(name))
                    .Select(name => $"{call.Where}: {{{name}}}")
            )
            .ToList();

        Assert.Empty(unknown);
    }

    // A message built from values, by interpolation or concatenation, is not constant and is listed here too.
    [Fact]
    public void Every_log_message_is_constant_text()
    {
        var others = LogCalls()
            .Where(call => call.Message is null)
            .Select(call => call.Where.Split(':')[0].Replace('\\', '/'))
            .ToList();

        Assert.Equal(
            [
                // A debug listing of the app's endpoints, for the console.
                "Altinn.App.Api/Infrastructure/Middleware/ScopeAuthorizationMiddleware.cs",
                // The events' own logging method, which takes constant messages and fields named by the labels.
                "Altinn.App.Core/Features/Telemetry/Telemetry.Events.cs",
            ],
            others.Order(StringComparer.Ordinal)
        );
    }

    [Theory]
    [InlineData("""logger.LogInformation("In {a}", $"{id:D}");""", "In {a}")]
    [InlineData("""logger?.LogWarning(new Exception(")"), "Failed {a}", value);""", "Failed {a}")]
    [InlineData("""logger.LogError(ex, Prefix + " with {b}", value);""", "Failed {a} with {b}")]
    [InlineData("""logger.Log(level, ex, "One " + "two {a}", Name("x", 1));""", "One two {a}")]
    [InlineData("""logger.LogInformation(paid ? "Paid {a}" : "Skipped {b}", value);""", "Paid {a}Skipped {b}")]
    [InlineData("""logger.LogWarning("Failed: " + reason);""", null)]
    [InlineData("""logger.LogInformation(paid ? "Paid" : reason);""", null)]
    [InlineData("""logger.LogWarning(ex, $"Failed: {reason}");""", null)]
    [InlineData("""logger.LogWarning(ex, reason + " {a}", value);""", null)]
    [InlineData("""logger.LogWarning(message);""", null)]
    public void The_message_of_a_log_call_is_read_apart_from_its_values(string call, string? message)
    {
        var read = Assert.Single(LogCalls("const string Prefix = \"Failed {a}\";\n" + call));

        Assert.Equal(message, read.Message);
    }

    [Fact]
    public void A_message_constant_is_read_from_every_method_that_declares_it()
    {
        const string Source = """
            void A() { const string Message = "First {a}"; logger.LogWarning(Message, value); }
            void B() { const string Message = "Second {b}"; logger.LogWarning(Message, value); }
            """;

        Assert.All(LogCalls(Source), call => Assert.Equal(["a", "b"], Placeholders(call.Message ?? "")));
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

    private static IEnumerable<string> Placeholders(string message) =>
        Placeholder().Matches(message).Select(placeholder => placeholder.Groups["name"].Value.TrimStart('@'));

    private static IEnumerable<(string Where, string? Message)> LogCalls()
    {
        var src = SourceDirectory();
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(src, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin"))
                continue;

            foreach (var (line, message) in LogCalls(File.ReadAllText(file)))
                yield return ($"{relative}:{line}", message);
        }
    }

    private static IEnumerable<(int Line, string? Message)> LogCalls(string text)
    {
        // A message in a constant is read as if it stood in the call. Methods can each have a constant of the same
        // name, and it is then all of them.
        var constants = StringConstant()
            .Matches(text)
            .GroupBy(constant => constant.Groups["name"].Value)
            .ToDictionary(
                group => group.Key,
                group => ConstantText(group.SelectMany(constant => Tokens(constant.Groups["value"].Value)), [])
            );
        foreach (Match call in LogCall().Matches(text))
        {
            // The message is the first argument that starts as text. Those before it are a level or an exception.
            // For a choice between two texts it is both.
            var message = Arguments(text[(call.Index + call.Length)..])
                .Select(argument => argument[(argument.IndexOf("?") + 1)..])
                .FirstOrDefault(argument =>
                    argument is [{ } first, ..]
                    && (
                        first.StartsWith('"')
                        || first.StartsWith('@')
                        || first.StartsWith('$')
                        || constants.ContainsKey(first)
                    )
                );
            yield return (
                text.AsSpan(0, call.Index).Count('\n') + 1,
                message is null ? null : ConstantText(message, constants)
            );
        }
    }

    // The arguments of a call, each as its tokens. The text starts after the call's opening parenthesis.
    private static List<List<string>> Arguments(string text)
    {
        List<List<string>> arguments =
        [
            [],
        ];
        int depth = 1;
        foreach (var token in Tokens(text))
        {
            depth += token switch
            {
                "(" or "[" or "{" => 1,
                ")" or "]" or "}" => -1,
                _ => 0,
            };
            if (depth == 0)
                break;
            if (depth == 1 && token == ",")
                arguments.Add([]);
            else
                arguments[^1].Add(token);
        }
        return arguments;
    }

    // The text of literals and constants, joined by + or chosen between, or null when anything else is part of it.
    private static string? ConstantText(IEnumerable<string> tokens, Dictionary<string, string?> constants)
    {
        var text = new StringBuilder();
        foreach (var token in tokens)
        {
            if (token.StartsWith('"') || token.StartsWith('@'))
                text.Append(token.TrimStart('@').Trim('"'));
            else if (constants.GetValueOrDefault(token) is { } constant)
                text.Append(constant);
            else if (token is not ("+" or ":"))
                return null;
        }
        return text.ToString();
    }

    private static IEnumerable<string> Tokens(string text)
    {
        for (var token = Token().Match(text); token.Success; token = token.NextMatch())
        {
            if (!token.Groups["skip"].Success)
                yield return token.Value;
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

    // Text and characters are one token each, so a parenthesis or comma inside them is not the call's.
    [GeneratedRegex(
        """"
            (?<skip>\s+|//[^\n]*|/\*.*?\*/)
            |\$*(?<quotes>"{3,}).*?\k<quotes>
            |(?:@\$?|\$@)"(?:[^"]|"")*"
            |\$?"(?:[^"\\]|\\.)*"
            |'(?:[^'\\]|\\[^']+|\\')'
            |\w+
            |.
            """",
        RegexOptions.IgnorePatternWhitespace | RegexOptions.Singleline
    )]
    private static partial Regex Token();

    [GeneratedRegex(@"\bconst\s+string\s+(?<name>\w+)\s*=(?<value>(?:[^;""]|""(?:[^""\\]|\\.)*"")*);")]
    private static partial Regex StringConstant();

    [GeneratedRegex(@"\{(?<name>[^{}:,]+)(?:[,:][^{}]*)?\}")]
    private static partial Regex Placeholder();
}
