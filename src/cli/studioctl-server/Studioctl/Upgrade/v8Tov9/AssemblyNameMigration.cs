using System.Text;
using System.Text.RegularExpressions;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Renames the app's assembly from Altinn.App to Altinn.Application, the name the template has had since v8, so that
/// the app starts the way Studio's default Dockerfile starts it. The Dockerfile and the VS Code launch configuration
/// name the assembly's file, and C# code can look the assembly up by name, so they follow.
/// </summary>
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

    internal static async Task<int> Migrate(string projectFolder, string projectFile)
    {
        if (!await new ProjectFile.ProjectFileRewriter(projectFile).RenameAssembly(OldName, NewName))
        {
            UpgradeConsole.Skip($"The assembly is not named {OldName}");
            return 0;
        }
        UpgradeConsole.Ok($"Assembly renamed from {OldName} to {NewName}, as in the template");

        foreach (var file in _files)
        {
            var path = Path.Combine(projectFolder, file);
            if (!File.Exists(path))
                continue;
            string text;
            bool hadBom;
            try
            {
                (text, hadBom) = Utf8TextFile.Decode(await File.ReadAllBytesAsync(path));
            }
            catch (DecoderFallbackException)
            {
                UpgradeConsole.Warning($"{file} is not UTF-8. Replace {OldName}.dll in it with {NewName}.dll by hand");
                continue;
            }
            var renamed = OldFile().Replace(text, NewName + ".dll");
            if (renamed == text)
                continue;
            await Utf8TextFile.Write(path, renamed, hadBom);
            UpgradeConsole.Ok($"{file} starts {NewName}.dll");
        }

        await RenameInCode(projectFolder);
        return 0;
    }

    // The app's C# files, its tests' too, outside build output.
    private static async Task RenameInCode(string projectFolder)
    {
        var files = Directory
            .EnumerateFiles(projectFolder, "*.cs", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(projectFolder, path))
            .Where(file => !BuildOutputPaths.IsBuildOutput(file))
            .Order(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var path = Path.Combine(projectFolder, file);
            string text;
            bool hadBom;
            try
            {
                (text, hadBom) = Utf8TextFile.Decode(await File.ReadAllBytesAsync(path));
            }
            catch (DecoderFallbackException)
            {
                if (OldAssemblyInCode().IsMatch(Encoding.Latin1.GetString(await File.ReadAllBytesAsync(path))))
                    UpgradeConsole.Warning($"{file} is not UTF-8. Replace the assembly name {OldName} in it by hand");
                continue;
            }
            var matches = OldAssemblyInCode().Matches(text);
            if (matches.Count == 0)
                continue;
            await Utf8TextFile.Write(path, OldAssemblyInCode().Replace(text, NewName), hadBom);
            foreach (Match match in matches)
            {
                var line = text.AsSpan(0, match.Index).Count('\n') + 1;
                UpgradeConsole.Ok($"{file}:{line} names the assembly {NewName}");
            }
        }
    }
}
