using System.Text.RegularExpressions;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Moves the app's Dockerfile to the forms app base images (src/App/base-images). A stage stays on Microsoft's
/// Alpine image when it runs something the base image cannot: the build image has no apk, and the last stage's image
/// has no shell. A Dockerfile that is then Studio's default is removed, since the build uses the default for an app
/// without one.
/// </summary>
internal static class DockerfileMigration
{
    internal const string BuildImage = "ghcr.io/altinn/altinn-studio/forms-app-dotnet-build";
    internal const string RuntimeImage = "ghcr.io/altinn/altinn-studio/forms-app-dotnet";

    // The .NET version the base images carry, and their tag: the major of the app libraries, then the .NET version.
    private const string BaseImageVersion = "11.0";
    private const string BaseImageTag = "9-11.0";

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(1);

    // FROM mcr.microsoft.com/dotnet/{sdk|aspnet}:<tag>[@<digest>][ AS <stage>]
    private static readonly Regex _microsoftImage = new(
        @"^FROM mcr\.microsoft\.com/dotnet/(?<image>sdk|aspnet):\S+(?<stage> AS \S+)?$",
        RegexOptions.None,
        _timeout
    );

    private static readonly Regex _baseImage = new(
        @"^FROM ghcr\.io/altinn/altinn-studio/forms-app-dotnet(-build)?:",
        RegexOptions.None,
        _timeout
    );

    // The build stage of 51 apps in production and tt02 installs npm for an npm build that MSBuild runs.
    private const string ApkNpm = "RUN apk add --no-cache npm";
    private const string AptNpm =
        "RUN apt-get update && apt-get install --yes --no-install-recommends npm && rm -rf /var/lib/apt/lists/*";

    // The RUN instructions in the fleet's last stages that the base image does instead: the user and group, ICU and
    // tzdata, the Application Insights folder v9 doesn't use, and printenv, which only prints at build time.
    private static readonly Regex _coveredRun = new(
        @"^RUN (addgroup -g \d+ dotnet && adduser -u \d+ -G dotnet -D -s /bin/false dotnet"
            + @"|(apk update && )?apk add( --no-cache)?( (icu-libs|icu-data-full|tzdata))+"
            + @"|mkdir /tmp/logtelemetry"
            + @"|printenv)$",
        RegexOptions.None,
        _timeout
    );

    // The other instructions of the last stage that the base image does instead.
    private static readonly Regex _coveredInstruction = new(
        @"^(USER dotnet|ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false|ENV ASPNETCORE_URLS=|ENV ASPNETCORE_HTTP_PORTS=)$",
        RegexOptions.None,
        _timeout
    );

    /// <returns>
    /// Returns 0 on success, 3 for manual follow up.
    /// </returns>
    internal static async Task<int> Migrate(string projectFolder, string targetFramework)
    {
        var dockerfilePath = Path.Combine(projectFolder, "Dockerfile");
        if (!File.Exists(dockerfilePath))
        {
            UpgradeConsole.Skip("No Dockerfile, so the build uses Studio's default one");
            return 0;
        }
        if (targetFramework != "net" + BaseImageVersion)
        {
            UpgradeConsole.Todo($"The forms app base images carry .NET {BaseImageVersion}, not {targetFramework}");
            return 3;
        }

        var lines = await File.ReadAllLinesAsync(dockerfilePath);
        var result = Rewrite(lines);
        if (!result.Lines.SequenceEqual(lines))
            await File.WriteAllLinesAsync(dockerfilePath, result.Lines);

        if (!result.FoundDotnetImage)
        {
            UpgradeConsole.Todo(
                "No .NET base image found in the Dockerfile. Update the .NET version by hand to match the app."
            );
            return 3;
        }
        var messages = result.Messages;
        if (messages.All(message => message.Status is UpgradeMessageStatus.Ok or UpgradeMessageStatus.Info))
        {
            var dockerignorePath = Path.Combine(projectFolder, ".dockerignore");
            var difference =
                DifferenceFromDefault(result.Lines)
                ?? (
                    File.Exists(dockerignorePath)
                    && !IsDefaultDockerignore(await File.ReadAllLinesAsync(dockerignorePath))
                        ? "its .dockerignore"
                        : null
                );
            if (difference is null)
            {
                File.Delete(dockerfilePath);
                File.Delete(dockerignorePath);
                messages =
                [
                    (
                        UpgradeMessageStatus.Ok,
                        "Removed with .dockerignore: they were Studio's default, which the build uses for an app without them"
                    ),
                    .. messages.Where(message => message.Status != UpgradeMessageStatus.Ok),
                ];
            }
            else
            {
                if (messages.Count == 0)
                    messages.Add((UpgradeMessageStatus.Ok, $"On the forms app base images {BaseImageTag}"));
                messages.Add(
                    (UpgradeMessageStatus.Info, $"Kept, since it differs from Studio's default at {difference}")
                );
            }
        }
        foreach (var (status, text) in messages)
            UpgradeConsole.Message(status, text);
        return messages.Any(message => message.Status == UpgradeMessageStatus.Todo) ? 3 : 0;
    }

    // Studio's default Dockerfile and its .dockerignore, as the build uses them (src/App/base-images).
    private static readonly Lazy<List<string>> _defaultInstructions = new(() =>
        Instruction.Parse(Resource("app.Dockerfile").Split('\n')).Select(instruction => instruction.Text).ToList()
    );
    private static readonly Lazy<HashSet<string>> _defaultDockerignore = new(() =>
        IgnoreEntries(Resource("app.Dockerfile.dockerignore").Split('\n'))
    );

    /// <returns>The first instruction where the Dockerfile differs from Studio's default, or null when it doesn't.</returns>
    internal static string? DifferenceFromDefault(IReadOnlyList<string> lines)
    {
        var instructions = Instruction.Parse(lines).Select(instruction => instruction.Text).ToList();
        var defaults = _defaultInstructions.Value;
        for (var index = 0; index < Math.Max(instructions.Count, defaults.Count); index++)
        {
            if (index >= instructions.Count)
                return $"its end, where the default has {defaults[index]}";
            if (index >= defaults.Count || instructions[index] != defaults[index])
                return instructions[index];
        }
        return null;
    }

    internal static bool IsDefaultDockerignore(IReadOnlyList<string> lines) =>
        IgnoreEntries(lines).SetEquals(_defaultDockerignore.Value);

    private static HashSet<string> IgnoreEntries(IEnumerable<string> lines) =>
        lines
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

    private static string Resource(string name)
    {
        using var stream =
            typeof(DockerfileMigration).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"studioctl-server is built without {name}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    internal sealed record Result(
        List<string> Lines,
        List<(UpgradeMessageStatus Status, string Text)> Messages,
        bool FoundDotnetImage
    );

    internal static Result Rewrite(IReadOnlyList<string> lines)
    {
        var instructions = Instruction.Parse(lines);
        var lastFrom = instructions.FindLastIndex(instruction => instruction.Keyword == "FROM");
        var drop = new List<Instruction>();
        var replace = new Dictionary<Instruction, string>();
        var messages = new List<(UpgradeMessageStatus, string)>();
        var foundDotnetImage = false;

        for (var index = 0; index < instructions.Count; index++)
        {
            var from = instructions[index];
            if (from.Keyword != "FROM")
                continue;
            if (_baseImage.IsMatch(from.Text))
            {
                foundDotnetImage = true;
                continue;
            }
            var match = _microsoftImage.Match(from.Text);
            if (!match.Success)
                continue;
            foundDotnetImage = true;
            var end = instructions.FindIndex(index + 1, instruction => instruction.Keyword == "FROM");
            var stage = instructions[(index + 1)..(end < 0 ? instructions.Count : end)];
            var image = match.Groups["image"].Value;
            var stageName = match.Groups["stage"].Value;
            var runs = stage.Where(instruction => instruction.Keyword == "RUN").ToList();

            if (image == "sdk")
            {
                var apk = runs.Where(run => run.Text.Contains("apk ", StringComparison.Ordinal)).ToList();
                var other = apk.Find(run => run.Text != ApkNpm);
                if (other is null)
                {
                    replace[from] = $"FROM {BuildImage}:{BaseImageTag}{stageName}";
                    messages.Add((UpgradeMessageStatus.Ok, $"Build stage: forms-app-dotnet-build:{BaseImageTag}"));
                    foreach (var npm in apk)
                        replace[npm] = AptNpm;
                    if (apk.Count > 0)
                        messages.Add(
                            (UpgradeMessageStatus.Info, "Build stage: npm from apt-get, since the image is Ubuntu")
                        );
                    continue;
                }
                messages.Add(
                    (
                        UpgradeMessageStatus.Warning,
                        $"Build stage: stays on sdk:{BaseImageVersion}-alpine. forms-app-dotnet-build has no apk for {other.Text}"
                    )
                );
            }
            else if (index == lastFrom)
            {
                var other = runs.Find(run => !_coveredRun.IsMatch(run.Text));
                if (other is null)
                {
                    replace[from] = $"FROM {RuntimeImage}:{BaseImageTag}{stageName}";
                    messages.Add((UpgradeMessageStatus.Ok, $"Last stage: forms-app-dotnet:{BaseImageTag}"));
                    drop.AddRange(
                        stage.Where(instruction =>
                            _coveredRun.IsMatch(instruction.Text) || _coveredInstruction.IsMatch(instruction.Text)
                        )
                    );
                    if (runs.Any(run => run.Text == "RUN printenv"))
                        messages.Add(
                            (
                                UpgradeMessageStatus.Info,
                                "Last stage: removed RUN printenv, which only printed at build time"
                            )
                        );
                    if (!runs.Any(run => run.Text.Contains("icu-libs", StringComparison.Ordinal)))
                        messages.Add(
                            (
                                UpgradeMessageStatus.Info,
                                "Last stage: now with ICU, so the app formats for cultures such as nb-NO, not the invariant culture"
                            )
                        );
                    continue;
                }
                messages.Add(
                    (
                        UpgradeMessageStatus.Todo,
                        $"Last stage: stays on aspnet:{BaseImageVersion}-alpine, without Studio's patches. forms-app-dotnet has no shell for {other.Text}: remove it, or copy the files it adds from another stage"
                    )
                );
            }

            var alpine = $"FROM mcr.microsoft.com/dotnet/{image}:{BaseImageVersion}-alpine{stageName}";
            if (from.Text != alpine)
                replace[from] = alpine;
        }

        if (replace.Count == 0)
            return new Result([.. lines], messages, foundDotnetImage);
        return new Result(Write(lines, replace, drop), messages, foundDotnetImage);
    }

    private static List<string> Write(
        IReadOnlyList<string> lines,
        Dictionary<Instruction, string> replace,
        List<Instruction> drop
    )
    {
        var skipped = new HashSet<int>();
        foreach (var instruction in drop)
        {
            for (var line = instruction.Start; line <= instruction.End; line++)
                skipped.Add(line);
            // The comment directly above a dropped instruction is about it.
            for (var line = instruction.Start - 1; line >= 0 && lines[line].TrimStart().StartsWith('#'); line--)
                skipped.Add(line);
        }
        var replacements = new Dictionary<int, string>();
        foreach (var (instruction, text) in replace)
        {
            replacements[instruction.Start] = text;
            for (var line = instruction.Start + 1; line <= instruction.End; line++)
                skipped.Add(line);
        }

        var output = new List<string>();
        for (var line = 0; line < lines.Count; line++)
        {
            if (replacements.TryGetValue(line, out var replacement))
                output.Add(replacement);
            // One blank line where removed lines leave several.
            else if (
                !skipped.Contains(line)
                && (
                    !string.IsNullOrWhiteSpace(lines[line])
                    || output.Count == 0
                    || !string.IsNullOrWhiteSpace(output[^1])
                )
            )
                output.Add(lines[line]);
        }
        return output;
    }

    /// <summary>A Dockerfile instruction, from its first to its last line, with its continuations joined.</summary>
    private sealed class Instruction(int start, int end, string text)
    {
        public int Start { get; } = start;
        public int End { get; } = end;
        public string Text { get; } = text;
        public string Keyword { get; } = text.Split(' ', 2)[0];

        public static List<Instruction> Parse(IReadOnlyList<string> lines)
        {
            var instructions = new List<Instruction>();
            var start = 0;
            while (start < lines.Count)
            {
                var text = lines[start].Trim();
                if (text.Length == 0 || text.StartsWith('#'))
                {
                    start++;
                    continue;
                }
                var end = start;
                while (text.EndsWith('\\') && end + 1 < lines.Count)
                {
                    end++;
                    text = text[..^1] + " " + lines[end].Trim();
                }
                instructions.Add(
                    new Instruction(start, end, Regex.Replace(text, @"\s+", " ", RegexOptions.None, _timeout))
                );
                start = end + 1;
            }
            return instructions;
        }
    }
}
