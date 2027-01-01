using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// What is said of components: they are a PDF layout's own, or in a summary of answers that are given elsewhere.
/// </summary>
internal sealed record SummaryOptions
{
    /// <summary>For the components a PDF layout has itself.</summary>
    public static readonly SummaryOptions NotASummary = new();

    /// <summary>For the automatic PDF, which summarizes every page.</summary>
    public static readonly SummaryOptions Automatic = new() { IsSummary = true, IsAutomatic = true };

    public bool IsSummary { get; private init; }

    public bool IsAutomatic { get; private init; }

    /// <summary>The kind of the group that the summary is.</summary>
    public GroupKind Kind { get; private init; }

    /// <summary>The id of the component that the summary is of, or of the page.</summary>
    public string? Target { get; private init; }

    /// <summary>Whether each answer is on one line with its label, or null when the layout does not say.</summary>
    public bool? IsCompact { get; private init; }

    /// <summary>Whether it is the older Summary component.</summary>
    public bool IsLegacy { get; private init; }

    /// <summary>Whether the older Summary has a group as it is in the form, instead of only its answers in boxes.</summary>
    public bool IsLargeGroup { get; private init; }

    public bool HidesEmptyFields { get; private init; }

    public IReadOnlyList<SummaryOverride> Overrides { get; private init; } = [];

    public static SummaryOptions From(SummarySettings settings) =>
        new()
        {
            IsSummary = true,
            Kind = settings.IsCompact is true ? GroupKind.CompactSummary : GroupKind.Plain,
            Target = settings.Target?.Id,
            IsCompact = settings.IsCompact,
            HidesEmptyFields = settings.HideEmptyFields,
            Overrides = settings.Overrides,
        };

    /// <summary>The options of the older Summary component.</summary>
    public static SummaryOptions From(LegacySummarySettings settings) =>
        new()
        {
            IsSummary = true,
            Kind = settings.Display?.HideBottomBorder is true ? GroupKind.OldSummaryWithoutLines : GroupKind.OldSummary,
            Target = settings.ComponentRef,
            IsLegacy = true,
            IsLargeGroup = settings.LargeGroup,
            Overrides =
            [
                .. settings.ExcludedChildren.Select(id => new SummaryOverride { ComponentId = id, Hidden = true }),
            ],
        };

    /// <summary>The options for what is in one of the boxes of the older Summary.</summary>
    public SummaryOptions InBox() => this with { IsCompact = true };

    /// <summary>The options for what is in a row of a large group in the older Summary, where only that group is large.</summary>
    public SummaryOptions InRow() => this with { IsLargeGroup = false };

    /// <summary>The options for what is in a card or a tab, where the older Summary has every group large.</summary>
    public SummaryOptions InPart() => this with { IsLargeGroup = true };

    /// <summary>The overrides for a component. What is set for the component itself wins over its type's.</summary>
    public SummaryOverride For(BaseComponent component)
    {
        SummaryOverride? own = Overrides.FirstOrDefault(o => o.ComponentId == component.Id);
        SummaryOverride? ofType = Overrides.FirstOrDefault(o => o.ComponentType == component.Type);
        return new SummaryOverride
        {
            Hidden = own?.Hidden ?? ofType?.Hidden,
            EmptyFieldText = own?.EmptyFieldText ?? ofType?.EmptyFieldText,
            Display = own?.Display ?? ofType?.Display,
            DisplayType = own?.DisplayType ?? ofType?.DisplayType,
            HideEmptyRows = own?.HideEmptyRows ?? ofType?.HideEmptyRows,
        };
    }

    public bool HidesPage(string pageId) => Overrides.Any(o => o.PageId == pageId && o.Hidden is true);
}
