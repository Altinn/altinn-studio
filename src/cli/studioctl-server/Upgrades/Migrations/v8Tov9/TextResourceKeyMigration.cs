using System.Collections.Frozen;
using System.Text;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>
/// Rewrites built-in text-resource keys that v9 renamed. Apps may override these texts in their own
/// <c>resource.*.json</c>; an override left under the old key would silently stop applying after the
/// upgrade — the lookup misses and the built-in default text is shown instead.
/// </summary>
internal static class TextResourceKeyMigration
{
    /// <summary>The renamed keys, from the v8 key to the v9 key.</summary>
    public static readonly IReadOnlyList<(string Old, string New)> KeyRenames =
    [
        // The app frontend corrected the spelling of the datepicker validation keys.
        ("date_picker.min_date_exeeded", "date_picker.min_date_exceeded"),
        ("date_picker.max_date_exeeded", "date_picker.max_date_exceeded"),
        // Built-in backend validation issues used their issue code as the message, so the code was the
        // text key an app could override. They now set a text key of their own.
        ("MissingContentType", "validation_errors.missing_content_type"),
        ("DataElementTooLarge", "validation_errors.file_too_large"),
        ("DataElementFileInfected", "validation_errors.file_infected"),
        ("DataElementFileScanPending", "validation_errors.file_scan_pending"),
        ("TooManyDataElementsOfType", "validation_errors.too_many_data_elements"),
        ("TooFewDataElementsOfType", "validation_errors.too_few_data_elements"),
        // The built-in validation texts moved to validation_errors.*, next to the frontend's validation texts,
        // and the built-in PDF texts to pdf.*.
        ("backend.validation_errors.required", "validation_errors.required"),
        ("backend.xsd_validation", "validation_errors.xsd"),
        ("altinn.standard_validation.file_content_type_not_allowed", "validation_errors.file_content_type_not_allowed"),
        ("backend.pdf_default_file_name", "pdf.default_file_name"),
        ("pdfPreviewText", "pdf.preview_text"),
    ];

    private static readonly FrozenSet<string> _keys = KeyRenames
        .Select(pair => pair.Old)
        .Concat(KeyRenames.Select(pair => pair.New))
        .ToFrozenSet(StringComparer.Ordinal);

    public static async Task<MigrationResult> Plan(string projectFolder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var texts = AppTextResources.ResolveTextsDirectory(projectFolder);
        if (texts is null)
            return new MigrationResult(
                findings: [UpgradeFinding.Skip("texts.noDirectory", "No texts directory found")]
            );

        var findings = new List<UpgradeFinding>();
        var edits = new List<DocumentEdit>();
        foreach (var file in Directory.EnumerateFiles(texts, AppPaths.TextResourceFilePattern))
        {
            token.ThrowIfCancellationRequested();
            var input = await AppTextResources.Read(projectFolder, file, token);
            if (input is TextResourceFile.Unreadable blocked)
            {
                findings.Add(blocked.Problem);
                continue;
            }

            var result = PlanFile(projectFolder, file, (TextResourceFile.Readable)input);
            if (result.Status == MigrationStatus.Failed)
                return result;
            findings.AddRange(result.Findings);
            edits.AddRange(result.Edits);
        }
        if (findings.Count == 0)
            findings.Add(UpgradeFinding.Skip("texts.noOverrides", "No overrides of the renamed text keys"));
        return new MigrationResult(findings: findings, edits: edits);
    }

    // Conflicts are scoped to one language. Other keys in the same file can still be changed.
    private static MigrationResult PlanFile(string projectFolder, string file, TextResourceFile.Readable input)
    {
        var (path, source, document) = input;
        var matches = BuiltInIds(document);
        if (!KeyRenames.Any(rename => matches.Contains(rename.Old)))
            return new MigrationResult();

        var displayFile = Path.Join(projectFolder, path.Replace('/', Path.DirectorySeparatorChar));
        var findings = new List<UpgradeFinding>();
        var replacements = new string?[document.Ids.Count];
        var changes = new List<(string Old, string New, int Count)>();
        var evidence = new List<UpgradeEvidence>();
        UpgradeEvidence Site(TextResourceId id) => UpgradeEvidence.File(path, id.Line, id.Value);
        foreach (var (oldKey, newKey) in KeyRenames)
        {
            if (!matches.Contains(oldKey))
                continue;

            var overrides = matches[oldKey];
            if (matches.Contains(newKey))
            {
                findings.Add(
                    UpgradeFinding.Manual(
                        "texts.conflict",
                        $"{displayFile} has texts for both '{oldKey}' and '{newKey}'. Only '{newKey}' is used in v9; remove '{oldKey}' when you have checked its text",
                        [.. overrides.Concat(matches[newKey]).Select(entry => Site(entry.Id))]
                    )
                );
                continue;
            }

            changes.Add((oldKey, newKey, overrides.Count()));
            foreach (var (id, index) in overrides)
            {
                replacements[index] = newKey;
                evidence.Add(Site(id));
            }
        }
        if (changes.Count == 0)
            return new MigrationResult(findings: findings);

        var text = document.RenameIds(replacements);
        if (text is null)
            return new MigrationResult(
                findings:
                [
                    UpgradeFinding.Failed(
                        "texts.verificationFailed",
                        $"Could not verify the renamed text keys in {displayFile}.",
                        evidence
                    ),
                ]
            );

        var renamed = changes.ToArray();
        var edit = Utf8TextFile.ReplaceSource(file, source, text) with
        {
            AcceptsLaterRevision = bytes => PreservesRenames(bytes, renamed),
        };
        findings.Add(
            UpgradeFinding.Changed("texts.renamed", $"Renamed {evidence.Count} text key(s) in {displayFile}", evidence)
        );
        return new MigrationResult(findings: findings, edits: [edit]);
    }

    private static ILookup<string, (TextResourceId Id, int Index)> BuiltInIds(FormsTextResources document) =>
        document
            .Ids.Select((id, index) => (Id: id, Index: index))
            .Where(entry => _keys.Contains(entry.Id.Value))
            .ToLookup(entry => entry.Id.Value, StringComparer.Ordinal);

    // Later migrations may legitimately remove unrelated entries, such as the required-label override.
    private static bool PreservesRenames(
        ReadOnlySpan<byte> source,
        IReadOnlyList<(string Old, string New, int Count)> renamed
    )
    {
        try
        {
            var document = FormsTextResources.Parse(Utf8TextFile.Decode(source).Text, out _);
            if (document is null)
                return false;
            var matches = BuiltInIds(document);
            return renamed.All(change => !matches.Contains(change.Old) && matches[change.New].Count() == change.Count);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
