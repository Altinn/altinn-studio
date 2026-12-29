using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Altinn.App.Core.Models.Immutable.Utils;
using AppModels = Altinn.App.Core.Models;

namespace Altinn.App.Core.Models.Immutable;

/// <summary>
/// An immutable copy of <see cref="AppModels.InstanceSelection"/>, part of <see cref="ApplicationMetadata"/>.
/// </summary>
public sealed class InstanceSelection
{
    /// <summary>
    /// Creates an empty copy, for an object initializer that sets every required property.
    /// </summary>
    public InstanceSelection() { }

    /// <summary>
    /// Creates a copy of <paramref name="original"/> with all its values. An object initializer changes what it sets:
    /// <c>new InstanceSelection(original) { ... }</c>.
    /// </summary>
    /// <param name="original">The copy to start from</param>
    [SetsRequiredMembers]
    public InstanceSelection(InstanceSelection original)
    {
        ArgumentNullException.ThrowIfNull(original);
        RowsPerPageOptions = original.RowsPerPageOptions;
        DefaultRowsPerPage = original.DefaultRowsPerPage;
        _defaultSelectedOption = original._defaultSelectedOption;
        SortDirection = original.SortDirection;
    }

    private readonly int? _defaultSelectedOption;

    /// <inheritdoc cref="AppModels.InstanceSelection.RowsPerPageOptions"/>
    /// <remarks>
    /// Null when the file has none, which makes the frontend use its default options, unlike an empty list. Setting a
    /// default array throws.
    /// </remarks>
    public required ImmutableArray<int>? RowsPerPageOptions
    {
        get;
        init => field = ImmutableCollectionGuard.NotDefault(value);
    }

    /// <inheritdoc cref="AppModels.InstanceSelection.DefaultRowsPerPage"/>
    public required int? DefaultRowsPerPage { get; init; }

    /// <summary>
    /// The default selected option for rows per page, or <see cref="DefaultRowsPerPage"/> when it has none, as
    /// <see cref="AppModels.InstanceSelection.DefaultSelectedOption"/> reads.
    /// </summary>
    public required int? DefaultSelectedOption
    {
        get => _defaultSelectedOption ?? DefaultRowsPerPage;
        init => _defaultSelectedOption = value;
    }

    /// <inheritdoc cref="AppModels.InstanceSelection.SortDirection"/>
    public required string? SortDirection { get; init; }

    /// <summary>
    /// Copies <paramref name="legacy"/>, which can change afterwards without changing the copy, or returns null.
    /// </summary>
    [return: NotNullIfNotNull(nameof(legacy))]
    public static InstanceSelection? From(AppModels.InstanceSelection? legacy) =>
        legacy is null
            ? null
            : new InstanceSelection
            {
                RowsPerPageOptions = legacy.RowsPerPageOptions is { } options ? [.. options] : null,
                DefaultRowsPerPage = legacy.DefaultRowsPerPage,
                // The legacy getter falls back to DefaultRowsPerPage, so only an option that differs is kept as set
                DefaultSelectedOption =
                    legacy.DefaultSelectedOption != legacy.DefaultRowsPerPage ? legacy.DefaultSelectedOption : null,
                SortDirection = legacy.SortDirection,
            };

    /// <summary>
    /// A new legacy object with the values of this copy, on every call, for code that still needs the legacy type.
    /// The caller may change it; that does not change this copy.
    /// </summary>
    public AppModels.InstanceSelection ToLegacy()
    {
        var legacy = new AppModels.InstanceSelection
        {
            RowsPerPageOptions = RowsPerPageOptions is { } options ? [.. options] : null,
            DefaultRowsPerPage = DefaultRowsPerPage,
            SortDirection = SortDirection,
        };
        // Set only when it differs, so a copy of a file without it still follows DefaultRowsPerPage when a caller
        // changes that, like the legacy getter does
        if (DefaultSelectedOption != DefaultRowsPerPage)
        {
            legacy.DefaultSelectedOption = DefaultSelectedOption;
        }

        return legacy;
    }
}
