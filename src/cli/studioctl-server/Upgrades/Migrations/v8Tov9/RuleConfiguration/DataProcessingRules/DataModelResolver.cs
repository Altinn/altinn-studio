using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.RuleConfiguration.DataProcessingRules;

/// <summary>Resolves the v8 model a layout's rules operate on, before the UI moves to task folders.</summary>
internal sealed class DataModelResolver(V8LayoutSets? layouts, FormsApplicationMetadata? metadata)
{
    private readonly DataTypeDeclarations? _declarations = metadata is null ? null : new DataTypeDeclarations(metadata);

    internal DataModelInfo? GetDataModelInfo(string layoutSetName)
    {
        if (
            layouts?.FirstWithId(layoutSetName)?.DataType is not { Length: > 0 } dataType
            || metadata is not { HasDuplicateDataTypes: false }
            || _declarations is null
            || !_declarations.TryFindFirstIndex(dataType, out var index)
            || metadata.DataTypes[index]
                is not { HasDuplicateId: false, AppLogic: { IsInvalid: false, ClassRef: { Length: > 0 } classRef } }
        )
            return null;

        var separator = classRef.LastIndexOf('.');
        return new DataModelInfo
        {
            DataType = dataType,
            FullClassRef = classRef,
            ClassName = classRef[(separator + 1)..],
            Namespace = separator > 0 ? classRef[..separator] : null,
        };
    }
}

/// <summary>
/// Complete information about a data model
/// </summary>
internal sealed class DataModelInfo
{
    public required string DataType { get; init; }
    public required string FullClassRef { get; init; }
    public string? ClassName { get; init; }
    public string? Namespace { get; init; }
}
