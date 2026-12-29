using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using AppModels = Altinn.App.Core.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="AppModels.InstanceSelection"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
internal sealed class InstanceSelection
{
    private readonly bool _rowsPerPageOptionsMissing;

    private InstanceSelection(AppModels.InstanceSelection legacy)
    {
        RowsPerPageOptions = MetadataCopy.ToImmutable(legacy.RowsPerPageOptions, out _rowsPerPageOptionsMissing);
        DefaultRowsPerPage = legacy.DefaultRowsPerPage;
        DefaultSelectedOption = legacy.DefaultSelectedOption;
        SortDirection = legacy.SortDirection;
    }

    /// <inheritdoc cref="AppModels.InstanceSelection.RowsPerPageOptions"/>
    /// <remarks>Empty when the file has none.</remarks>
    public ImmutableArray<int> RowsPerPageOptions { get; }

    /// <inheritdoc cref="AppModels.InstanceSelection.DefaultRowsPerPage"/>
    public int? DefaultRowsPerPage { get; }

    /// <summary>
    /// The default selected option for rows per page, or <see cref="DefaultRowsPerPage"/> when it has none, as
    /// <see cref="AppModels.InstanceSelection.DefaultSelectedOption"/> reads.
    /// </summary>
    public int? DefaultSelectedOption { get; }

    /// <inheritdoc cref="AppModels.InstanceSelection.SortDirection"/>
    public string? SortDirection { get; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can be changed afterwards without changing the copy; null when it is null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    internal static InstanceSelection? From(AppModels.InstanceSelection? legacy) => legacy is null ? null : new(legacy);

    /// <summary>
    /// A new mutable copy, equal to the one this was copied from.
    /// </summary>
    internal AppModels.InstanceSelection ToLegacy()
    {
        var legacy = new AppModels.InstanceSelection
        {
            RowsPerPageOptions = MetadataCopy.ToList(RowsPerPageOptions, _rowsPerPageOptionsMissing),
            DefaultRowsPerPage = DefaultRowsPerPage,
            SortDirection = SortDirection,
        };
        // The legacy getter falls back to DefaultRowsPerPage, so the option is set only when it differs. Then a copy
        // of a file without it still follows DefaultRowsPerPage when a caller changes that.
        if (DefaultSelectedOption != DefaultRowsPerPage)
        {
            legacy.DefaultSelectedOption = DefaultSelectedOption;
        }

        return legacy;
    }
}
