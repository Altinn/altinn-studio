using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration;

/// <summary>
/// One instance per rule phase. Conditional rendering sees original pages under the strict JSON
/// grammar. Calculations see the accepted revisions and allow comments and trailing commas.
/// Share an options file across sets only for the lifetime of that observation.
/// </summary>
internal sealed class RuleLayoutReader : IDisposable
{
    private readonly UpgradeApp _app;
    private readonly NanoJsonReader _json;
    private readonly Action<UpgradeFinding>? _reviewOnFailure;
    private readonly Dictionary<string, OptionFile> _files = new(StringComparer.Ordinal);

    private RuleLayoutReader(UpgradeApp app, NanoJsonReader json, Action<UpgradeFinding>? warn)
    {
        _app = app;
        _json = json;
        _reviewOnFailure = warn;
    }

    internal UpgradeApp App => _app;

    internal static RuleLayoutReader ForConditions(UpgradeApp app, Action<UpgradeFinding> warn) =>
        new(app, new NanoJsonReader(), warn);

    internal static RuleLayoutReader ForCalculations(UpgradeApp app) =>
        new(app, new NanoJsonReader(allowTrailingCommas: true, allowComments: true), null);

    internal ValueList<LayoutBinding>? ReadPage(string text) =>
        _json.TryRead(text, out var page, out _) ? LayoutBinding.ReadAll(page) : null;

    internal LayoutOptionValues? ReadOptions(LayoutOptionSource? source)
    {
        if (source is LayoutOptionSource.Inline inline)
            return inline.Options;
        if (source is not LayoutOptionSource.ById(var id) || !AppPath.IsSingleSegment(id))
            return null;

        if (!_files.TryGetValue(id, out var file))
        {
            file = ReadFile(id);
            _files.Add(id, file);
        }

        // Preserve each reference's diagnostic even when the failed read is shared.
        if (file.Finding is { } finding)
            _reviewOnFailure?.Invoke(finding);
        return file.Values;
    }

    private OptionFile ReadFile(string id)
    {
        if (!_app.InApp("options").TryCombineSegment(id + ".json", out var path))
            return default;
        try
        {
            if (_app.Read(path) is not { } file)
                return default;
            path = file.Path;
            using var reader = new StreamReader(new MemoryStream(file.Bytes.ToArray(), writable: false));
            if (_json.TryRead(reader.ReadToEnd(), out var options, out var error))
                return new OptionFile(LayoutOptionValues.Read(options), null);
            return Failure(error.ToString(), error.Line);
        }
        catch (Exception exception)
            when (_reviewOnFailure is not null && exception is IOException or UnauthorizedAccessException)
        {
            return Failure(exception.Message, 0);
        }

        OptionFile Failure(string diagnostic, int line)
        {
            var evidencePath = _app.EvidencePath(path);
            var displayPath = _app.DisplayPath(path);
            var finding = UpgradeFinding.Warning(
                "layouts.optionsRead",
                $"Could not read optional options file '{displayPath}': {diagnostic}",
                [UpgradeEvidence.File(evidencePath, line)]
            );
            return new OptionFile(null, finding);
        }
    }

    private readonly record struct OptionFile(LayoutOptionValues? Values, UpgradeFinding? Finding);

    public void Dispose() => _json.Dispose();
}
