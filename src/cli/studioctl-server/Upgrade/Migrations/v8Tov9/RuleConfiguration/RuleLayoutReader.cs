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
    private readonly string _root;
    private readonly NanoJsonReader _json;
    private readonly Action<UpgradeFinding>? _reviewOnFailure;
    private readonly Dictionary<string, OptionFile> _files = new(StringComparer.Ordinal);

    private RuleLayoutReader(string root, NanoJsonReader json, Action<UpgradeFinding>? warn)
    {
        _root = root;
        _json = json;
        _reviewOnFailure = warn;
    }

    internal static RuleLayoutReader ForConditions(string root, Action<UpgradeFinding> warn) =>
        new(root, new NanoJsonReader(), warn);

    internal static RuleLayoutReader ForCalculations(string root) =>
        new(root, new NanoJsonReader(allowTrailingCommas: true, allowComments: true), null);

    internal ValueList<LayoutBinding>? ReadPage(string text) =>
        _json.TryRead(text, out var page, out _) ? LayoutBinding.ReadAll(page) : null;

    internal LayoutOptionValues? ReadOptions(LayoutOptionSource? source)
    {
        if (source is LayoutOptionSource.Inline inline)
            return inline.Options;
        if (
            source is not LayoutOptionSource.ById(var id)
            || id is "" or "." or ".."
            || id.Contains('/')
            || id.Contains('\\')
        )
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
        var path = Path.Combine(_root, AppPaths.Options, id + ".json");
        if (!File.Exists(path))
            return default;
        try
        {
            if (_json.TryRead(File.ReadAllText(path), out var options, out var error))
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
            var relative = UpgradeEvidence.Relative(_root, path);
            var displayPath = Path.Join(_root, relative.Replace('/', Path.DirectorySeparatorChar));
            var finding = UpgradeFinding.Warning(
                "layouts.optionsRead",
                $"Could not read optional options file '{displayPath}': {diagnostic}",
                [UpgradeEvidence.File(relative, line)]
            );
            return new OptionFile(null, finding);
        }
    }

    private readonly record struct OptionFile(LayoutOptionValues? Values, UpgradeFinding? Finding);

    public void Dispose() => _json.Dispose();
}
