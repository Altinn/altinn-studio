using System.Text;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9.RuleConfiguration.DataProcessingRules;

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
internal sealed class DataProcessorFileWriter(string appBasePath)
{
    public (ProcessorWrite Outcome, string RelativePath) WriteDataProcessor(
        string className,
        string code,
        CandidateWriter edits = default
    )
    {
        var app = Path.Combine(appBasePath, AppPaths.App);
        var directory = Path.Combine(Directory.Exists(app) ? app : appBasePath, "logic", "ConvertedLegacyRules");
        var path = Path.Combine(directory, $"{className}.cs");
        var relativePath = Path.GetRelativePath(appBasePath, path);
        var content = Encoding.UTF8.GetBytes(code);
        if (File.Exists(path))
        {
            var same = File.ReadAllBytes(path).AsSpan().SequenceEqual(content);
            return (same ? ProcessorWrite.Unchanged : ProcessorWrite.Conflict, relativePath);
        }

        try
        {
            edits.Apply([new DocumentEdit(path, null, content)]);
            return (ProcessorWrite.Created, relativePath);
        }
        catch (IOException) when (File.Exists(path))
        {
            return (ProcessorWrite.Conflict, relativePath);
        }
    }
}
