using System.Text;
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
internal sealed class DataProcessorFile(UpgradeApp app)
{
    private const string Folder = "ConvertedLegacyRules";
    internal const string GeneratedNamespace = "Altinn.App.Logic." + Folder;

    internal static AppPath FilePath(UpgradeApp app, string className) =>
        app.InApp("logic").Combine(Folder).Combine($"{className}.cs");

    public (ProcessorWrite Outcome, AppPath RelativePath, WorkspaceEdit? Creation) Plan(string className, string code)
    {
        var path = FilePath(app, className);
        var content = Encoding.UTF8.GetBytes(code);
        if (app.Read(path) is { } existing)
        {
            var same =
                existing.Bytes.Span.SequenceEqual(content)
                || (
                    existing.TryDecodeUtf8(out var existingText)
                    && existingText.Text.ReplaceLineEndings("\n") == code.ReplaceLineEndings("\n")
                );
            return (same ? ProcessorWrite.Unchanged : ProcessorWrite.Conflict, app.EvidencePath(existing.Path), null);
        }

        return (ProcessorWrite.Created, app.EvidencePath(path), app.Create(path, content));
    }
}
