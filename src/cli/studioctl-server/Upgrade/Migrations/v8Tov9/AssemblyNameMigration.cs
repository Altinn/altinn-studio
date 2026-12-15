using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade.ProjectFile;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Renames the app's assembly from Altinn.App to Altinn.Application, the name the template has had since v8, so that
/// the app starts the way Studio's default Dockerfile starts it. The Dockerfile and the VS Code launch configuration
/// name the assembly's file, and C# code can look the assembly up by name, so they follow.
/// </summary>
/// <remarks>
/// Later C# rules must see the new name. Put the project last in the batch so an interrupted upgrade
/// still sees the old assembly name on retry and finishes updating the other files.
/// </remarks>
internal static partial class AssemblyNameMigration
{
    internal const string OldName = "Altinn.App";
    internal const string NewName = "Altinn.Application";

    // The assembly's file in an exec-form or shell-form instruction, or in a path.
    [GeneratedRegex(@"(?<=[""/\\\s])Altinn\.App\.dll(?=[""\s]|$)", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OldFile();

    // The two forms in C# that always name the assembly, and never the namespace, which keeps its name: the end of an
    // assembly-qualified type name, such as "Altinn.App.Models.Model,Altinn.App" or ",Altinn.App" added to one, and
    // Assembly.Load("Altinn.App"), with a regular or verbatim string.
    [GeneratedRegex(
        @"(?<=,[ \t]*|Assembly\.Load\(\s*@?"")Altinn\.App(?="")",
        RegexOptions.None,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex OldAssemblyInCode();

    // The files outside the project file that name the assembly's file, relative to the app's root.
    private static readonly AppPath[] _files =
    [
        AppPath.Parse(AppPaths.Dockerfile),
        AppPath.Parse($"{AppPaths.App}/{AppPaths.Dockerfile}"),
        AppPath.Parse(".vscode/launch.json"),
        AppPath.Parse($"{AppPaths.App}/.vscode/launch.json"),
    ];

    internal static async Task<MigrationResult> Plan(UpgradeApp app, CancellationToken cancellationToken)
    {
        var project = new ProjectFileRewriter(app);
        var site = UpgradeEvidence.File(app.EvidencePath(app.ProjectPath), symbol: "AssemblyName");
        if (!project.RenameAssembly(OldName, NewName))
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Skip("project.assemblyUnchanged", $"The assembly is not named {OldName}", [site]),
                ]
            );

        var builder = new MigrationResultBuilder();
        await RenameInFiles(app, builder, cancellationToken);
        await RenameInCode(app, builder, cancellationToken);
        builder.Edits.AddRange(project.PlanEdits(cancellationToken));
        builder.Findings.Add(
            UpgradeFinding.Changed(
                "project.assemblyRenamed",
                $"Assembly renamed from {OldName} to {NewName}, as in the template",
                [site]
            )
        );
        return builder.Build();
    }

    private static async Task RenameInFiles(
        UpgradeApp app,
        MigrationResultBuilder builder,
        CancellationToken cancellationToken
    )
    {
        foreach (var path in _files)
        {
            if (await app.Read(path, cancellationToken) is not { } file)
                continue;
            if (!file.TryAsText(out var doc))
            {
                if (OldFile().IsMatch(RawTextBytes.DecodeLatin1(file.Bytes.Span)))
                {
                    var site = UpgradeEvidence.File(app.EvidencePath(file.Path), symbol: OldName + ".dll");
                    builder.Findings.Add(
                        UpgradeFinding.Manual(
                            "project.assemblyLaunchEncoding",
                            $"{site.Path.Value} is not UTF-8. Replace {OldName}.dll in it with {NewName}.dll by hand",
                            [site]
                        )
                    );
                }
                continue;
            }
            var renamed = OldFile().Replace(doc.Text, NewName + ".dll");
            if (doc.ReplaceVerbatim(renamed) is not { } edit)
                continue;
            builder.Edits.Add(edit);
            var launch = UpgradeEvidence.File(app.EvidencePath(file.Path), symbol: OldName + ".dll");
            builder.Findings.Add(
                UpgradeFinding.Changed(
                    "project.assemblyLaunchFile",
                    $"{launch.Path.Value} starts {NewName}.dll",
                    [launch]
                )
            );
        }
    }

    // The app's C# files, its tests' too, outside build output.
    private static async Task RenameInCode(
        UpgradeApp app,
        MigrationResultBuilder builder,
        CancellationToken cancellationToken
    )
    {
        foreach (var path in app.EnumerateFiles(null, "*.cs", recursive: true, skipBuildOutput: true))
        {
            if (await app.Read(path, cancellationToken) is not { } file)
                continue;
            if (!file.TryAsText(out var doc))
            {
                if (OldAssemblyInCode().IsMatch(RawTextBytes.DecodeLatin1(file.Bytes.Span)))
                {
                    var site = UpgradeEvidence.File(app.EvidencePath(file.Path), symbol: OldName);
                    builder.Findings.Add(
                        UpgradeFinding.Manual(
                            "project.assemblySourceEncoding",
                            $"{site.Path.Value} is not UTF-8. Replace the assembly name {OldName} in it by hand",
                            [site]
                        )
                    );
                }
                continue;
            }
            var text = doc.Text;
            var matches = OldAssemblyInCode().Matches(text);
            if (matches.Count == 0)
                continue;
            if (doc.ReplaceVerbatim(OldAssemblyInCode().Replace(text, NewName)) is not { } edit)
                continue;
            builder.Edits.Add(edit);
            var line = 1;
            var offset = 0;
            foreach (Match match in matches)
            {
                line += text.AsSpan(offset, match.Index - offset).Count('\n');
                offset = match.Index;
                var site = UpgradeEvidence.File(app.EvidencePath(file.Path), line, OldName);
                builder.Findings.Add(
                    UpgradeFinding.Changed(
                        "project.assemblyUsages",
                        $"{site.Path.Value}:{site.Line} names the assembly {NewName}",
                        [site]
                    )
                );
            }
        }
    }
}
