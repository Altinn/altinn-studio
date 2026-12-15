using System.Text.Json;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.EFormidlingServiceTaskMigration;

/// <summary>
/// Reads the deprecated top-level <c>eFormidling</c> block from applicationmetadata.json and removes
/// it once the configuration has been migrated to a BPMN eFormidling service task.
///
/// Legacy semantics (app-lib-dotnet v8): at the end of the task matching <c>sendAfterTaskId</c>, an
/// eFormidling shipment was sent - if <c>AppSettings:EnableEFormidling</c> was true in appsettings
/// (see <see cref="AppSettingsEFormidlingRewriter"/>) and the app had registered the eFormidling
/// services. All other properties described the shipment itself and map 1:1 to the v9
/// <c>&lt;altinn:eFormidlingConfig&gt;</c> elements, except <c>serviceId</c> which has no v9
/// counterpart.
/// </summary>
internal sealed class ApplicationMetadataEFormidlingRewriter
{
    private readonly AppPath _metadataFile;
    private readonly byte[] _source;

    public bool HasDuplicateBlocks { get; private set; }
    private readonly List<UpgradeFinding> _findings;

    private static readonly string[] _knownProperties =
    [
        "serviceId",
        "dpfShipmentType",
        "receiver",
        "sendAfterTaskId",
        "process",
        "standard",
        "typeVersion",
        "type",
        "securityLevel",
        "dataTypes",
    ];

    public ApplicationMetadataEFormidlingRewriter(AppFile metadataFile, List<UpgradeFinding> findings)
    {
        _findings = findings;
        _metadataFile = metadataFile.Path;
        _source = metadataFile.Bytes.ToArray();
    }

    /// <summary>
    /// Returns the legacy eFormidling configuration, or null when applicationmetadata.json has no
    /// <c>eFormidling</c> property at all (nothing to migrate).
    /// </summary>
    public LegacyEFormidlingConfiguration? ReadLegacyConfiguration()
    {
        using var doc = JsonDocument.Parse(StripUtf8Bom(_source), AppJsonOptions.Document);
        if (
            doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("eFormidling", out var block)
        )
        {
            return null;
        }

        // TryGetProperty reads the last declaration. Never migrate one block and delete another.
        if (doc.RootElement.EnumerateObject().Count(property => property.NameEquals("eFormidling")) > 1)
        {
            HasDuplicateBlocks = true;
            return null;
        }

        if (block.ValueKind != JsonValueKind.Object)
        {
            // A null (or otherwise non-object) block was ignored by the legacy backend.
            return new LegacyEFormidlingConfiguration(null, null, null, null, null, null, null, null, null, []);
        }

        var unknownProperties = new List<string>();
        foreach (var property in block.EnumerateObject())
        {
            if (Array.IndexOf(_knownProperties, property.Name) < 0)
                unknownProperties.Add(property.Name);
        }

        if (unknownProperties.Count > 0)
        {
            _findings.Add(
                UpgradeFinding.Warning(
                    "eformidling.unknownMetadataFields",
                    $"The eFormidling block contains unrecognized property{(unknownProperties.Count == 1 ? "y" : "ies")} "
                        + $"[{string.Join(", ", unknownProperties)}] that will not be migrated.",
                    [.. unknownProperties.Select(MetadataEvidence)]
                )
            );
        }

        return new LegacyEFormidlingConfiguration(
            GetString(block, "serviceId"),
            GetString(block, "dpfShipmentType"),
            GetString(block, "receiver"),
            GetString(block, "sendAfterTaskId"),
            GetString(block, "process"),
            GetString(block, "standard"),
            GetString(block, "typeVersion"),
            GetString(block, "type"),
            GetSecurityLevel(block),
            GetDataTypes(block)
        );
    }

    /// <summary>
    /// Removes the whole <c>eFormidling</c> property (including a multi-line object value) from the
    /// file, preserving the surrounding formatting byte-for-byte. The property's exact span is
    /// located with <see cref="Utf8JsonReader"/> (so string content elsewhere can never be
    /// mismatched), and is only removed when it occupies whole lines by itself; otherwise the file
    /// is left unchanged with a warning. Verifies the result still parses.
    /// </summary>
    public WorkspaceEdit? PlanBlockRemoval()
    {
        var bytes = _source;

        if (!TryLocateBlock(bytes, out var propertyStart, out var valueEnd, out var previousEnd))
            return null;

        // The property must start its own line (only whitespace before it).
        int lineStart = propertyStart;
        while (lineStart > 0 && bytes[lineStart - 1] != (byte)'\n')
            lineStart--;
        for (int i = lineStart; i < propertyStart; i++)
        {
            if (bytes[i] != (byte)' ' && bytes[i] != (byte)'\t')
            {
                ReportRetainedBlock(propertyStart);
                return null;
            }
        }

        // After the value: optional whitespace, optional trailing comma, then end of line/file.
        int cursor = valueEnd;
        while (cursor < bytes.Length && (bytes[cursor] == (byte)' ' || bytes[cursor] == (byte)'\t'))
            cursor++;
        var hadTrailingComma = cursor < bytes.Length && bytes[cursor] == (byte)',';
        if (hadTrailingComma)
            cursor++;
        while (
            cursor < bytes.Length
            && (bytes[cursor] == (byte)' ' || bytes[cursor] == (byte)'\t' || bytes[cursor] == (byte)'\r')
        )
        {
            cursor++;
        }

        int removeEnd;
        if (cursor >= bytes.Length)
        {
            removeEnd = bytes.Length;
        }
        else if (bytes[cursor] == (byte)'\n')
        {
            removeEnd = cursor + 1;
        }
        else
        {
            ReportRetainedBlock(propertyStart);
            return null;
        }

        // Start at the previous token, since the last comma on the preceding line
        // could be part of a comment. When a comment comes first the remaining separator
        // is a legal trailing comma. Keep it and the complete comment together.
        while (previousEnd < lineStart && bytes[previousEnd] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            previousEnd++;
        int comma = !hadTrailingComma && previousEnd < lineStart && bytes[previousEnd] == (byte)',' ? previousEnd : -1;
        var resultBytes = RemoveSpan(bytes, lineStart, removeEnd, comma);
        try
        {
            using var _ = JsonDocument.Parse(StripUtf8Bom(resultBytes), AppJsonOptions.Document);
        }
        catch (JsonException ex)
        {
            _findings.Add(
                UpgradeFinding.Warning(
                    "eformidling.invalidMetadataRewrite",
                    $"Removing the eFormidling block from {_metadataFile.FileName} would produce invalid "
                        + $"JSON ({ex.Message}). Left the file unchanged - please remove the block manually.",
                    [MetadataEvidence()]
                )
            );
            return null;
        }

        return WorkspaceEdit.Replace(_metadataFile, bytes, resultBytes);
    }

    private static UpgradeEvidence MetadataEvidence(string? property = null) =>
        UpgradeEvidence.File(AppPaths.Metadata, 0, property is null ? "eFormidling" : $"eFormidling.{property}");

    /// <summary>
    /// Locates the exact byte span of the top-level <c>eFormidling</c> property: from the opening
    /// quote of the property name through the end of its value.
    /// </summary>
    private static bool TryLocateBlock(byte[] bytes, out int propertyStart, out int valueEnd, out int previousEnd)
    {
        propertyStart = 0;
        valueEnd = 0;

        var memory = StripUtf8Bom(bytes);
        var bomLength = bytes.Length - memory.Length;
        var reader = new Utf8JsonReader(memory.Span, AppJsonOptions.Reader);
        previousEnd = bomLength;
        while (reader.Read())
        {
            if (
                reader.CurrentDepth == 1
                && reader.TokenType == JsonTokenType.PropertyName
                && reader.ValueTextEquals("eFormidling")
            )
            {
                propertyStart = bomLength + (int)reader.TokenStartIndex;
                reader.Read();
                reader.Skip();
                valueEnd = bomLength + (int)reader.BytesConsumed;
                return true;
            }
            previousEnd = bomLength + (int)reader.BytesConsumed;
        }

        return false;
    }

    /// <summary>Removes [removeStart, removeEnd) and, when given, the single dangling comma byte before it.</summary>
    private static byte[] RemoveSpan(byte[] bytes, int removeStart, int removeEnd, int danglingCommaIndex)
    {
        var commaBytes = danglingCommaIndex >= 0 ? 1 : 0;
        var result = new byte[bytes.Length - (removeEnd - removeStart) - commaBytes];
        var position = 0;

        if (danglingCommaIndex >= 0)
        {
            Array.Copy(bytes, 0, result, 0, danglingCommaIndex);
            position = danglingCommaIndex;
            Array.Copy(bytes, danglingCommaIndex + 1, result, position, removeStart - danglingCommaIndex - 1);
            position += removeStart - danglingCommaIndex - 1;
        }
        else
        {
            Array.Copy(bytes, 0, result, 0, removeStart);
            position = removeStart;
        }

        Array.Copy(bytes, removeEnd, result, position, bytes.Length - removeEnd);
        return result;
    }

    private static ReadOnlyMemory<byte> StripUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF
            ? bytes.AsMemory(3)
            : bytes.AsMemory();

    private void ReportRetainedBlock(int propertyStart)
    {
        _findings.Add(
            UpgradeFinding.Warning(
                "eformidling.retainedMetadataBlock",
                $"Found the eFormidling block on a line with unexpected formatting in "
                    + $"{_metadataFile.FileName}; left it in place - please remove the block manually.",
                [
                    UpgradeEvidence.File(
                        AppPaths.Metadata,
                        1 + _source.AsSpan(0, propertyStart).Count((byte)'\n'),
                        "eFormidling"
                    ),
                ]
            )
        );
    }

    private static string? GetString(JsonElement block, string propertyName)
    {
        if (
            !block.TryGetProperty(propertyName, out var value)
            || value.ValueKind != JsonValueKind.String
            || value.GetString() is not { } text
            || string.IsNullOrWhiteSpace(text)
        )
        {
            return null;
        }

        return text;
    }

    private string? GetSecurityLevel(JsonElement block)
    {
        if (!block.TryGetProperty("securityLevel", out var value))
            return null;

        switch (value.ValueKind)
        {
            case JsonValueKind.Number:
                return value.GetRawText();
            case JsonValueKind.String when !string.IsNullOrWhiteSpace(value.GetString()):
                return value.GetString();
            case JsonValueKind.Null:
                return null;
            default:
                _findings.Add(
                    UpgradeFinding.Warning(
                        "eformidling.invalidSecurityLevel",
                        $"The eFormidling securityLevel value ({value.GetRawText()}) is not a number and was not migrated.",
                        [MetadataEvidence("securityLevel")]
                    )
                );
                return null;
        }
    }

    private IReadOnlyList<string> GetDataTypes(JsonElement block)
    {
        if (!block.TryGetProperty("dataTypes", out var dataTypes))
            return [];

        if (dataTypes.ValueKind != JsonValueKind.Array)
        {
            if (dataTypes.ValueKind != JsonValueKind.Null)
            {
                _findings.Add(
                    UpgradeFinding.Warning(
                        "eformidling.invalidDataTypes",
                        "The eFormidling dataTypes value is not an array and was not migrated.",
                        [MetadataEvidence("dataTypes")]
                    )
                );
            }
            return [];
        }

        var result = new List<string>();
        var index = 0;
        foreach (var dataType in dataTypes.EnumerateArray())
        {
            if (
                dataType.ValueKind == JsonValueKind.String
                && dataType.GetString() is { } id
                && !string.IsNullOrWhiteSpace(id)
            )
            {
                result.Add(id);
            }
            else
            {
                _findings.Add(
                    UpgradeFinding.Warning(
                        "eformidling.invalidDataType",
                        $"An eFormidling dataTypes entry ({dataType.GetRawText()}) is not a string; skipped.",
                        [MetadataEvidence($"dataTypes[{index}]")]
                    )
                );
            }
            index++;
        }

        return result;
    }
}
