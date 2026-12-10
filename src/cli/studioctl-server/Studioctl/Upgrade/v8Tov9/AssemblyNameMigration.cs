using System.Text;
using System.Text.RegularExpressions;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Renames the app's assembly from Altinn.App to Altinn.Application, the name the template has had since v8, so that
/// the app starts the way Studio's default Dockerfile starts it. The Dockerfile and the VS Code launch configuration
/// name the assembly's file, and C# code can look the assembly up by name, so they follow.
/// </summary>
/// <remarks>
/// The project file changes last. An upgrade stopped before it renames the rest again when it runs again, and once the
/// assembly has its new name, the step leaves the app alone.
/// </remarks>
internal static partial class AssemblyNameMigration
{
    internal const string OldName = "Altinn.App";
    internal const string NewName = "Altinn.Application";

    [GeneratedRegex(@"(?<=[""/\\])Altinn\.App\.dll(?="")", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OldFile();

    // The two forms in C# that always name the assembly, and never the namespace, which keeps its name: the end of an
    // assembly-qualified type name, such as "Altinn.App.Models.Model,Altinn.App" or ",Altinn.App" added to one, and
    // Assembly.Load("Altinn.App").
    [GeneratedRegex(
        @"(?<=,[ \t]*|Assembly\.Load\(\s*"")Altinn\.App(?="")",
        RegexOptions.None,
        matchTimeoutMilliseconds: 1000
    )]
    private static partial Regex OldAssemblyInCode();

    // The files outside the project file that name the assembly's file, relative to the app's root.
    private static readonly string[] _files =
    [
        "Dockerfile",
        Path.Combine("App", "Dockerfile"),
        Path.Combine(".vscode", "launch.json"),
        Path.Combine("App", ".vscode", "launch.json"),
    ];

    /// <param name="projectFolder">The app's root.</param>
    /// <param name="projectFile">The app's project file.</param>
    /// <param name="scanner">
    /// The C# files the upgrade's later steps rewrite. They write a file from what the scanner has of it, so a change
    /// to one of its files goes through it.
    /// </param>
    /// <returns>0, or 3 when a file is left to change by hand.</returns>
    internal static async Task<int> Migrate(string projectFolder, string projectFile, CSharpSourceScanner scanner)
    {
        var project = new ProjectFile.ProjectFileRewriter(projectFile);
        if (!project.NamesAssembly(OldName))
        {
            UpgradeConsole.Skip($"The assembly is not named {OldName}");
            return 0;
        }

        var result = Math.Max(await RenameInFiles(projectFolder), await RenameInCode(projectFolder, scanner));
        await project.RenameAssembly(OldName, NewName);
        UpgradeConsole.Ok($"Assembly renamed from {OldName} to {NewName}, as in the template");
        return result;
    }

    private static async Task<int> RenameInFiles(string projectFolder)
    {
        var result = 0;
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
                    UpgradeConsole.Todo($"{file} is not UTF-8. Replace {OldName}.dll in it with {NewName}.dll by hand");
                    result = 3;
                }
                continue;
            }
            var renamed = OldFile().Replace(text, NewName + ".dll");
            if (renamed == text)
                continue;
            await Utf8TextFile.Write(path, renamed, hadBom);
            UpgradeConsole.Ok($"{file} starts {NewName}.dll");
        }
        return result;
    }

    // The app's C# files, its tests' too, outside build output.
    private static async Task<int> RenameInCode(string projectFolder, CSharpSourceScanner scanner)
    {
        var scanned = scanner.Files.ToDictionary(file => Path.GetFullPath(file.Path), StringComparer.Ordinal);
        var files = Directory
            .EnumerateFiles(projectFolder, "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(projectFolder, path))
            .Where(file => !BuildOutputPaths.IsBuildOutput(file))
            .Order(StringComparer.Ordinal);
        var result = 0;
        foreach (var file in files)
        {
            var path = Path.GetFullPath(Path.Combine(projectFolder, file));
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
                    UpgradeConsole.Todo($"{file} is not UTF-8. Replace the assembly name {OldName} in it by hand");
                    result = 3;
                }
                continue;
            }
            var matches = OldAssemblyInCode().Matches(text);
            if (matches.Count == 0)
                continue;
            var renamed = OldAssemblyInCode().Replace(text, NewName);
            if (scanned.TryGetValue(path, out var scannedFile))
            {
                var tree = scannedFile.Root.SyntaxTree.WithChangedText(SourceText.From(renamed));
                scanner.Update(scannedFile, tree.GetCompilationUnitRoot());
            }
            else
            {
                await Utf8TextFile.Write(path, renamed, hadBom);
            }
            foreach (Match match in matches)
            {
                var line = text.AsSpan(0, match.Index).Count('\n') + 1;
                UpgradeConsole.Ok($"{file}:{line} names the assembly {NewName}");
            }
        }
        return result;
    }
}
