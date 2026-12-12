using System.Text;
using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Renames the app's assembly from Altinn.App to Altinn.Application, the name the template has had since v8, so that
/// the app starts the way Studio's default Dockerfile starts it. The Dockerfile and the VS Code launch configuration
/// name the assembly's file, and C# code can look the assembly up by name, so they follow.
/// </summary>
/// <remarks>
/// The upgrade runs it before it reads the app's C# code, so that its later steps start from the renamed code. The
/// project file changes last: an upgrade stopped before it renames the rest when it runs again, and once the assembly
/// has its new name, the step leaves the app alone.
/// </remarks>
internal static partial class AssemblyNameMigration
{
    internal const string OldName = "Altinn.App";
    internal const string NewName = "Altinn.Application";
    private static readonly AssemblyRename _rename = new(OldName, NewName);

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
        "Dockerfile",
        Path.Combine(AppPaths.App, AppPaths.Dockerfile),
        Path.Combine(".vscode", "launch.json"),
        Path.Combine(AppPaths.App, ".vscode", "launch.json"),
    ];

    /// <param name="projectFolder">The app's root.</param>
    /// <param name="projectFile">The app's project file.</param>
    internal static async Task<MigrationResult> Migrate(string projectFolder, string projectFile, CandidateWriter edits)
    {
        var project = new ProjectFile.ProjectFileRewriter(projectFile, edits: edits);
        var site = ProjectEvidence.File(ProjectEvidence.Relative(projectFolder, projectFile), symbol: "AssemblyName");
        if (!project.NamesAssembly(OldName))
            return new MigrationResult(
                findings: [UpgradeFinding.Skip("project.assemblyUnchanged", _rename, evidence: [site])]
            );

        var log = new MigrationLog();
        await RenameInFiles(projectFolder, edits, log);
        await RenameInCode(projectFolder, edits, log);
        await project.RenameAssembly(OldName, NewName);
        log.Add(UpgradeFinding.Changed("project.assemblyRenamed", _rename, evidence: [site]));
        return log.Result;
    }

    private static async Task RenameInFiles(string projectFolder, CandidateWriter edits, MigrationLog log)
    {
        foreach (var file in _files)
        {
            var path = Path.Combine(projectFolder, file);
            if (!File.Exists(path))
                continue;
            var bytes = await File.ReadAllBytesAsync(path);
            string text;
            bool hadBom;
            try
            {
                (text, hadBom) = Utf8TextFile.Decode(bytes);
            }
            catch (DecoderFallbackException)
            {
                if (OldFile().IsMatch(Encoding.Latin1.GetString(bytes)))
                {
                    var site = ProjectEvidence.File(file, symbol: OldName + ".dll");
                    log.Add(UpgradeFinding.Manual("project.assemblyLaunchEncoding", _rename, site.Path, [site]));
                }
                continue;
            }
            var renamed = OldFile().Replace(text, NewName + ".dll");
            if (renamed == text)
                continue;
            Utf8TextFile.Write(path, renamed, hadBom, edits);
            var launch = ProjectEvidence.File(file, symbol: OldName + ".dll");
            log.Add(UpgradeFinding.Changed("project.assemblyLaunchFile", _rename, launch.Path, [launch]));
        }
    }

    // The app's C# files, its tests' too, outside build output.
    private static async Task RenameInCode(string projectFolder, CandidateWriter edits, MigrationLog log)
    {
        var files = Directory
            .EnumerateFiles(projectFolder, "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(projectFolder, path))
            .Where(file => !BuildOutputPaths.IsBuildOutput(file))
            .Order(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var path = Path.Combine(projectFolder, file);
            var bytes = await File.ReadAllBytesAsync(path);
            string text;
            bool hadBom;
            try
            {
                (text, hadBom) = Utf8TextFile.Decode(bytes);
            }
            catch (DecoderFallbackException)
            {
                if (OldAssemblyInCode().IsMatch(Encoding.Latin1.GetString(bytes)))
                {
                    var site = ProjectEvidence.File(file, symbol: OldName);
                    log.Add(UpgradeFinding.Manual("project.assemblySourceEncoding", _rename, site.Path, [site]));
                }
                continue;
            }
            var matches = OldAssemblyInCode().Matches(text);
            if (matches.Count == 0)
                continue;
            Utf8TextFile.Write(path, OldAssemblyInCode().Replace(text, NewName), hadBom, edits);
            var sites = new List<UpgradeEvidence>(matches.Count);
            var line = 1;
            var offset = 0;
            foreach (Match match in matches)
            {
                line += text.AsSpan(offset, match.Index - offset).Count('\n');
                offset = match.Index;
                sites.Add(ProjectEvidence.File(file, line, OldName));
            }
            log.Add(UpgradeFinding.Changed("project.assemblyUsages", _rename, sites[0].Path, [.. sites]));
        }
    }
}
