using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.StudioctlServer.Platform;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Exceptions;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Moves the projects that depend on the app project - in practice a service owner's own test projects -
/// to the app's target framework. A project cannot reference one built for a newer framework (NU1201),
/// so leaving them behind makes the whole solution fail to restore.
/// <para>
/// Projects are evaluated with MSBuild rather than read as XML, so a framework set through a property
/// (<c>$(AppTargetFramework)</c>), a <c>Directory.Build.props</c> or a condition is understood the way
/// <c>dotnet build</c> understands it, and is changed where it is defined. Every change is checked by
/// evaluating the project again, so the step never reports a move that did not take effect.
/// </para>
/// </summary>
internal static class DependentProjectsMigration
{
    /// <summary>
    /// How many folders below the repository root a dependent project may sit, so that
    /// <c>Tests/Tests.csproj</c> and <c>test/App.Tests/App.Tests.csproj</c> are found without walking
    /// whatever else a repository holds.
    /// </summary>
    internal const int MaxProjectDepth = 3;

    private const string NetCoreIdentifier = ".NETCoreApp";

    private static readonly Regex _forwardPattern = new(
        @"^\$\(([A-Za-z_][\w.-]*)\)$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    // The "netX.Y" part of a framework, leaving any platform suffix such as "-windows".
    private static readonly Regex _netVersionPattern = new(
        @"^net\d+\.\d+",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(1)
    );

    private static readonly Regex _xmlEncodingPattern = new(
        @"^\s*<\?xml[^>]*\bencoding\s*=\s*[""']([^""']+)[""']",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    /// <summary>The element holding a literal framework value, located the way MSBuild reports it.</summary>
    private sealed record Definition(AppPath File, int Line, int Column, string Name, string Value);

    private sealed record Move(
        AppPath ProjectPath,
        Project Project,
        string From,
        Definition Definition,
        (AppPath Path, IReadOnlyList<AppPath> OtherProjects)? Shared
    );

    private readonly record struct DecodedProject(string Content, Func<string, byte[]> Encode);

    internal static Task<MigrationResult> Migrate(UpgradeApp app, Action<IReadOnlyList<WorkspaceEdit>> flushEdits)
    {
        var appEvidence = app.EvidencePath(app.ProjectPath);
        var candidates = app.EnumerateFiles(
                null,
                "*.csproj",
                recursive: true,
                maxDepth: MaxProjectDepth,
                skipBuildOutput: true,
                skipDotDirectories: true
            )
            .Where(path => !path.Equals(app.ProjectPath, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (candidates.Length == 0)
            return Task.FromResult(new MigrationResult(findings: [NoDependents(appEvidence)]));

        try
        {
            MSBuildRegistration.EnsureRegistered();
        }
        catch (InvalidOperationException ex)
        {
            return Task.FromResult(
                new MigrationResult(
                    findings:
                    [
                        UpgradeFinding.Manual(
                            "project.sdkUnavailable",
                            $"Could not find a .NET SDK to read the projects with ({ex.Message}). Make sure every project referencing the app project targets the app's framework.",
                            [UpgradeEvidence.File(appEvidence)]
                        ),
                    ]
                )
            );
        }

        // MSBuild types may only be loaded once the locator has registered them.
        return MigrateWithMSBuild(app, appEvidence, candidates, flushEdits);
    }

    private static UpgradeFinding NoDependents(AppPath appFile) =>
        UpgradeFinding.Skip(
            "project.noDependents",
            "No other projects reference the app project",
            [UpgradeEvidence.File(appFile)]
        );

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<MigrationResult> MigrateWithMSBuild(
        UpgradeApp upgradeApp,
        AppPath appEvidence,
        IReadOnlyList<AppPath> candidates,
        Action<IReadOnlyList<WorkspaceEdit>> flushEdits
    )
    {
        using var projects = new ProjectCollection();

        Project appProject;
        try
        {
            appProject = projects.LoadProject(upgradeApp.ResolveOsPath(upgradeApp.ProjectPath));
        }
        catch (InvalidProjectFileException ex)
        {
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Manual(
                        "project.appLoadFailed",
                        $"Could not read the app project: {ex.BaseMessage} Make sure every project referencing it targets the app's framework.",
                        [UpgradeEvidence.File(appEvidence)]
                    ),
                ]
            );
        }

        var appFramework = _netVersionPattern.Match(appProject.GetPropertyValue("TargetFramework")).Value;
        if (Framework(appProject) is not { } target || appFramework.Length == 0)
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Skip(
                        "project.appFrameworkUnknown",
                        "The app project does not target a single .NET framework",
                        [UpgradeEvidence.File(appEvidence)]
                    ),
                ]
            );

        var findings = new List<UpgradeFinding>();
        var loaded = new Dictionary<AppPath, Project>();
        foreach (var path in candidates)
        {
            try
            {
                loaded[path] = projects.LoadProject(upgradeApp.ResolveOsPath(path));
            }
            catch (InvalidProjectFileException ex)
            {
                var evidencePath = upgradeApp.EvidencePath(path);
                findings.Add(
                    UpgradeFinding.Manual(
                        "project.dependentLoadFailed",
                        $"Could not read {evidencePath.Value}: {ex.BaseMessage} If it references the app project, make sure it targets {appFramework}.",
                        [UpgradeEvidence.File(evidencePath)]
                    )
                );
            }
        }

        var dependents = FindDependents(upgradeApp, loaded);
        if (dependents.Count == 0)
        {
            if (findings.Count == 0)
                findings.Add(NoDependents(appEvidence));
            return new MigrationResult(findings: findings);
        }

        var dependentPaths = dependents
            .Select(static entry => entry.Path.Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var moves = new List<Move>();
        foreach (var (projectPath, project) in dependents)
        {
            var projectEvidence = upgradeApp.EvidencePath(projectPath);
            var displayName = projectEvidence.Value;
            var site = UpgradeEvidence.File(projectEvidence, symbol: "TargetFramework");
            if (project.GetPropertyValue("TargetFrameworks") is { Length: > 0 } frameworks)
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "project.dependentMultiTarget",
                        $"{displayName} targets {frameworks}. Make sure each one is {appFramework} or later, as it depends on the app project.",
                        [site with { Symbol = "TargetFrameworks" }]
                    )
                );
                continue;
            }

            var current = project.GetPropertyValue("TargetFramework");
            if (Framework(project) is not { } version)
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "project.dependentUnsupported",
                        $"{displayName} depends on the app project but targets '{current}'. Make sure it targets {appFramework} or later.",
                        [site]
                    )
                );
                continue;
            }

            if (version >= target)
            {
                findings.Add(
                    UpgradeFinding.Skip("project.dependentCurrent", $"{displayName} already targets {current}", [site])
                );
                continue;
            }

            if (FindDefinition(upgradeApp, project) is not { } definition)
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "project.dependentComputed",
                        $"{displayName} targets {current}, set outside the app repository or computed from other properties. Make it target {appFramework}.",
                        [site]
                    )
                );
                continue;
            }

            moves.Add(
                new Move(
                    projectPath,
                    project,
                    current,
                    definition,
                    FindSharedDefinition(upgradeApp, definition, projectPath, loaded, dependentPaths)
                )
            );
        }

        var applied = new HashSet<Definition>();
        var writeErrors = new Dictionary<Definition, string>();
        foreach (var definition in moves.Select(move => move.Definition).Distinct())
        {
            var (replaced, error) = await TryReplaceValue(
                upgradeApp,
                definition,
                Retarget(definition.Value, appFramework),
                flushEdits
            );
            if (replaced)
                applied.Add(definition);
            else if (error is not null)
                writeErrors[definition] = error;
        }

        // Evaluate again rather than trust the edit: a later definition, a condition or markup the edit
        // could not see would otherwise leave the project behind while the step reports it moved.
        using var updated = new ProjectCollection();
        var results = moves
            .Select(move =>
                (
                    Move: move,
                    Moved: applied.Contains(move.Definition)
                        && Reevaluate(updated, upgradeApp.ResolveOsPath(move.ProjectPath)) is { } version
                        && version >= target
                )
            )
            .ToList();

        // An edit that moved none of its projects is undone, so a failed move leaves the files as they were.
        var leftChanged = new HashSet<Definition>();
        foreach (var definition in applied.Where(d => !results.Any(r => r.Moved && r.Move.Definition == d)))
        {
            var edited = definition with { Value = Retarget(definition.Value, appFramework) };
            if (!(await TryReplaceValue(upgradeApp, edited, definition.Value, flushEdits)).Replaced)
                leftChanged.Add(definition);
        }

        foreach (var (move, moved) in results)
        {
            var projectEvidence = upgradeApp.EvidencePath(move.ProjectPath);
            var site = UpgradeEvidence.File(
                upgradeApp.EvidencePath(move.Definition.File),
                move.Definition.Line,
                move.Definition.Name
            );
            UpgradeEvidence[] evidence =
                site.Path == projectEvidence
                    ? [site]
                    : [UpgradeEvidence.File(projectEvidence, symbol: "TargetFramework"), site];
            if (moved)
            {
                findings.Add(
                    UpgradeFinding.Changed(
                        "project.dependentMoved",
                        $"{projectEvidence.Value} moved from {move.From} to {Retarget(move.From, appFramework)}{SharedDefinition(move.Shared)}",
                        evidence
                    )
                );
                continue;
            }

            findings.Add(
                UpgradeFinding.Manual(
                    "project.dependentMoveFailed",
                    $"{projectEvidence.Value} targets {move.From} and could not be changed automatically"
                        + $"{EditProblem(site.Path, leftChanged.Contains(move.Definition), writeErrors.GetValueOrDefault(move.Definition))}. "
                        + $"Make it target {appFramework}, as it depends on the app project.",
                    evidence
                )
            );
        }

        return new MigrationResult(findings: findings);
    }

    private static Version? Reevaluate(ProjectCollection projects, string path)
    {
        try
        {
            return Framework(projects.LoadProject(path));
        }
        catch (InvalidProjectFileException)
        {
            return null;
        }
    }

    /// <summary>
    /// The projects that reference the app project, directly or through another project - a test project
    /// referencing shared test utilities that reference the app has to move as well.
    /// </summary>
    private static List<(AppPath Path, Project Project)> FindDependents(
        UpgradeApp upgradeApp,
        Dictionary<AppPath, Project> loaded
    )
    {
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { upgradeApp.ProjectPath.Value };
        var dependents = new List<(AppPath Path, Project Project)>();
        bool added;
        do
        {
            added = false;
            foreach (var (path, project) in loaded)
            {
                if (!targets.Contains(path.Value) && ReferencesAny(upgradeApp, project, targets))
                {
                    targets.Add(path.Value);
                    dependents.Add((path, project));
                    added = true;
                }
            }
        } while (added);

        return [.. dependents.OrderBy(static entry => entry.Path)];
    }

    /// <summary>The .NET version a project builds for, as MSBuild resolved it, or null for anything else.</summary>
    private static Version? Framework(Project project)
    {
        if (
            project.GetPropertyValue("TargetFrameworks").Length > 0
            || project.GetPropertyValue("TargetFrameworkIdentifier") != NetCoreIdentifier
        )
            return null;

        return Version.TryParse(project.GetPropertyValue("TargetFrameworkVersion").TrimStart('v'), out var version)
            ? version
            : null;
    }

    private static bool ReferencesAny(UpgradeApp upgradeApp, Project project, HashSet<string> targets) =>
        project
            .GetItems("ProjectReference")
            .Select(item => upgradeApp.TryResolveRelativeOsPath(project.DirectoryPath, item.EvaluatedInclude))
            .Any(path => path is not null && targets.Contains(path.Value));

    /// <summary>
    /// Follows <c>TargetFramework</c> through properties that only forward another one
    /// (<c>$(AppTargetFramework)</c>) to the element holding the literal value, as long as that element
    /// is in a file inside the app repository.
    /// </summary>
    private static Definition? FindDefinition(UpgradeApp upgradeApp, Project project)
    {
        var property = project.GetProperty("TargetFramework");
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (property?.Xml is { } element && visited.Add(property.Name))
        {
            var value = property.UnevaluatedValue.Trim();
            if (_forwardPattern.Match(value) is { Success: true } forward)
            {
                property = project.GetProperty(forward.Groups[1].Value);
                continue;
            }

            var isLiteral = value.IndexOfAny(['$', '%', '@', ';']) < 0 && _netVersionPattern.IsMatch(value);
            return isLiteral && upgradeApp.TryToAppPath(element.ContainingProject.FullPath) is { } file
                ? new Definition(file, element.Location.Line, element.Location.Column, property.Name, value)
                : null;
        }

        return null;
    }

    /// <summary>
    /// Names the other projects found that take their framework from the same element in a shared file such
    /// as <c>Directory.Build.props</c>, so the report says the change reaches beyond the dependent project.
    /// Projects the search does not load, or that only build on the value, are not named.
    /// </summary>
    private static (AppPath Path, IReadOnlyList<AppPath> OtherProjects)? FindSharedDefinition(
        UpgradeApp upgradeApp,
        Definition definition,
        AppPath projectPath,
        Dictionary<AppPath, Project> loaded,
        HashSet<string> dependentPaths
    )
    {
        if (definition.File.Equals(projectPath, StringComparison.OrdinalIgnoreCase))
            return null;

        var others = loaded
            .Where(other => !dependentPaths.Contains(other.Key.Value))
            .Where(other => FindDefinition(upgradeApp, other.Value) == definition)
            .Select(other => upgradeApp.EvidencePath(other.Key))
            .Order();
        return (upgradeApp.EvidencePath(definition.File), [.. others]);
    }

    private static string SharedDefinition((AppPath Path, IReadOnlyList<AppPath> OtherProjects)? shared)
    {
        if (shared is not var (path, others))
            return "";
        return others.Count == 0
            ? $" (set in {path.Value})"
            : $" (set in {path.Value}, also used by {string.Join(", ", others.Select(static other => other.Value))})";
    }

    private static string EditProblem(AppPath definition, bool leftChanged, string? writeError)
    {
        if (writeError is not null)
            return $" (could not write {definition.FileName}: {writeError})";
        return leftChanged ? $", but {definition.Value} was changed anyway, so check it" : "";
    }

    /// <summary>Swaps the <c>netX.Y</c> part and keeps a platform suffix: net8.0-windows becomes net10.0-windows.</summary>
    private static string Retarget(string framework, string to) =>
        to + framework[_netVersionPattern.Match(framework).Length..];

    /// <summary>
    /// Edits only the value of the one element MSBuild located, in the file's own encoding, so the rest of
    /// a file the service owner wrote stays as it was.
    /// </summary>
    /// <returns>
    /// Whether the value was found where MSBuild placed it and replaced, and why not when the file could
    /// not be written.
    /// </returns>
    private static async Task<(bool Replaced, string? Error)> TryReplaceValue(
        UpgradeApp upgradeApp,
        Definition definition,
        string to,
        Action<IReadOnlyList<WorkspaceEdit>> flushEdits
    )
    {
        try
        {
            return (await ReplaceValue(upgradeApp, definition, to, flushEdits), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, ex.Message);
        }
    }

    private static async Task<bool> ReplaceValue(
        UpgradeApp upgradeApp,
        Definition definition,
        string to,
        Action<IReadOnlyList<WorkspaceEdit>> flushEdits
    )
    {
        var file = await upgradeApp.Read(definition.File, CancellationToken.None);
        if (file is null)
            return false;
        var bytes = file.Bytes.ToArray();
        if (TryDecode(bytes) is not { } decoded)
            return false;
        var content = decoded.Content;
        var lineStart = 0;
        for (var line = 1; line < definition.Line && lineStart >= 0; line++)
            lineStart = content.IndexOf('\n', lineStart) is var newline and >= 0 ? newline + 1 : -1;
        if (lineStart < 0)
            return false;

        var name = Regex.Escape(definition.Name);
        var pattern = new Regex(
            $@"\G<{name}(\s[^>]*)?>(\s*){Regex.Escape(definition.Value)}\s*</{name}>",
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1)
        );
        // The element starts at the column MSBuild reports; matching only there, never searching on,
        // keeps a commented-out copy earlier in the file from being edited instead.
        var start = Math.Min(content.Length, lineStart + Math.Max(definition.Column - 1, 0));
        var match = pattern.Match(content, start);
        if (!match.Success)
            return false;

        var valueStart = match.Groups[2].Index + match.Groups[2].Length;
        var updated = string.Concat(
            content.AsSpan(0, valueStart),
            to,
            content.AsSpan(valueStart + definition.Value.Length)
        );

        flushEdits([file.Replace(decoded.Encode(updated))]);
        return true;
    }

    /// <summary>
    /// Decodes a project file in its own encoding: its byte order mark, else its XML declaration, else
    /// strict UTF-8. Null for invalid UTF-8 or a declared encoding this runtime cannot write, so the file
    /// is left alone.
    /// </summary>
    private static DecodedProject? TryDecode(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble))
        {
            return AppFileText.TryDecode(bytes, out var text, out _)
                ? new DecodedProject(text, static updated => AppFileText.Encode(updated, withBom: true))
                : null;
        }

        foreach (
            var unicode in new Encoding[]
            {
                new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
                new UnicodeEncoding(bigEndian: true, byteOrderMark: true),
            }
        )
        {
            var preamble = unicode.GetPreamble();
            if (bytes.AsSpan().StartsWith(preamble))
            {
                var text = unicode.GetString(bytes, preamble.Length, bytes.Length - preamble.Length);
                return new DecodedProject(text, updated => [.. preamble, .. unicode.GetBytes(updated)]);
            }
        }

        var declaration = _xmlEncodingPattern.Match(Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 200)));
        if (!declaration.Success)
        {
            return AppFileText.TryDecode(bytes, out var text, out _)
                ? new DecodedProject(text, static updated => AppFileText.Encode(updated, withBom: false))
                : null;
        }

        try
        {
            var declared = Encoding.GetEncoding(declaration.Groups[1].Value);
            return new DecodedProject(declared.GetString(bytes), declared.GetBytes);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
