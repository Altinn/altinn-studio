using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;

internal enum ProcessorWrite
{
    Created,
    Unchanged,
    Conflict,
}

/// <summary>
/// An earlier run may have asked the developer to finish a rule in this file. A clean Git
/// checkout can contain that work too. Only create a missing file or accept an identical one.
/// </summary>
internal sealed class DataProcessorFile(string appBasePath)
{
    private const string Folder = "ConvertedLegacyRules";
    internal const string GeneratedNamespace = "Altinn.App.Logic." + Folder;

    internal static string FilePath(string root, string className) =>
        Path.Combine(root, AppPaths.App, "logic", Folder, $"{className}.cs");

    public (ProcessorWrite Outcome, string RelativePath, WorkspaceEdit? Creation) Plan(string className, string code)
    {
        var path = FilePath(appBasePath, className);
        var relativePath = UpgradeEvidence.Relative(appBasePath, path);
        var content = Encoding.UTF8.GetBytes(code);
        if (File.Exists(path))
        {
            var existing = File.ReadAllBytes(path);
            var same =
                existing.AsSpan().SequenceEqual(content)
                || (
                    TextContent.TryDecode(existing, out var existingText)
                    && existingText.Equals(TextContent.From(code), TextComparisonOptions.IgnoreBomAndLineEndings)
                );
            return (same ? ProcessorWrite.Unchanged : ProcessorWrite.Conflict, relativePath, null);
        }

        return (ProcessorWrite.Created, relativePath, WorkspaceEdit.Create(path, content));
    }
}
