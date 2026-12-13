using System.Text;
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
    private static readonly string[] _files =
    [
        AppPaths.Dockerfile,
        Path.Combine(AppPaths.App, AppPaths.Dockerfile),
        Path.Combine(".vscode", "launch.json"),
        Path.Combine(AppPaths.App, ".vscode", "launch.json"),
    ];

    internal static async Task<MigrationResult> Plan(
        string projectFolder,
        string projectFile,
        CancellationToken cancellationToken
    )
    {
        var project = new ProjectFileRewriter(projectFile);
        var site = UpgradeEvidence.File(UpgradeEvidence.Relative(projectFolder, projectFile), symbol: "AssemblyName");
        if (!project.RenameAssembly(OldName, NewName))
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Skip("project.assemblyUnchanged", $"The assembly is not named {OldName}", [site]),
                ]
            );

        var builder = new MigrationResultBuilder();
        await RenameInFiles(projectFolder, builder, cancellationToken);
        await RenameInCode(projectFolder, builder, cancellationToken);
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
        string projectFolder,
        MigrationResultBuilder builder,
        CancellationToken cancellationToken
    )
    {
        foreach (var file in _files)
        {
            var path = Path.Combine(projectFolder, file);
            if (!File.Exists(path))
                continue;
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            string text;
            try
            {
                (text, _) = Utf8TextFile.Decode(bytes);
            }
            catch (DecoderFallbackException)
            {
                if (OldFile().IsMatch(Encoding.Latin1.GetString(bytes)))
                {
                    var site = UpgradeEvidence.File(file, symbol: OldName + ".dll");
                    builder.Findings.Add(
                        UpgradeFinding.Manual(
                            "project.assemblyLaunchEncoding",
                            $"{ProjectPath(site.Path)} is not UTF-8. Replace {OldName}.dll in it with {NewName}.dll by hand",
                            [site]
                        )
                    );
                }
                continue;
            }
            var renamed = OldFile().Replace(text, NewName + ".dll");
            if (renamed == text)
                continue;
            builder.Edits.Add(Utf8TextFile.ReplaceSource(path, bytes, renamed));
            var launch = UpgradeEvidence.File(file, symbol: OldName + ".dll");
            builder.Findings.Add(
                UpgradeFinding.Changed(
                    "project.assemblyLaunchFile",
                    $"{ProjectPath(launch.Path)} starts {NewName}.dll",
                    [launch]
                )
            );
        }
    }

    // The app's C# files, its tests' too, outside build output.
    private static async Task RenameInCode(
        string projectFolder,
        MigrationResultBuilder builder,
        CancellationToken cancellationToken
    )
    {
        var files = Directory
            .EnumerateFiles(projectFolder, "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(projectFolder, path))
            .Where(file => !BuildOutputPaths.IsBuildOutput(file))
            .Order(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var path = Path.Combine(projectFolder, file);
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            string text;
            try
            {
                (text, _) = Utf8TextFile.Decode(bytes);
            }
            catch (DecoderFallbackException)
            {
                if (OldAssemblyInCode().IsMatch(Encoding.Latin1.GetString(bytes)))
                {
                    var site = UpgradeEvidence.File(file, symbol: OldName);
                    builder.Findings.Add(
                        UpgradeFinding.Manual(
                            "project.assemblySourceEncoding",
                            $"{ProjectPath(site.Path)} is not UTF-8. Replace the assembly name {OldName} in it by hand",
                            [site]
                        )
                    );
                }
                continue;
            }
            var matches = OldAssemblyInCode().Matches(text);
            if (matches.Count == 0)
                continue;
            builder.Edits.Add(Utf8TextFile.ReplaceSource(path, bytes, OldAssemblyInCode().Replace(text, NewName)));
            var line = 1;
            var offset = 0;
            foreach (Match match in matches)
            {
                line += text.AsSpan(offset, match.Index - offset).Count('\n');
                offset = match.Index;
                var site = UpgradeEvidence.File(file, line, OldName);
                builder.Findings.Add(
                    UpgradeFinding.Changed(
                        "project.assemblyUsages",
                        $"{ProjectPath(site.Path)}:{site.Line} names the assembly {NewName}",
                        [site]
                    )
                );
            }
        }
    }

    private static string ProjectPath(string relativePath) => relativePath.Replace('/', Path.DirectorySeparatorChar);
}
