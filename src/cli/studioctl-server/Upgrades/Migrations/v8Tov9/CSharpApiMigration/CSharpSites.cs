using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>A site in the working revision and its origin in the app checkout.</summary>
internal readonly record struct CSharpLocation(string RelativePath, int Line, int OriginalLine)
{
    internal UpgradeEvidence Evidence(string symbol = "") => UpgradeEvidence.InApp(RelativePath, OriginalLine, symbol);
}

/// <summary>A reference or edit. Only its original location and API name are kept in source evidence.</summary>
internal record CSharpSite(CSharpLocation Location, string Symbol = "");

internal sealed record RenamedSymbol(CSharpLocation Location, string Symbol, string Replacement)
    : CSharpSite(Location, Symbol);

internal sealed record RemovedDataWrite(CSharpLocation Location, bool WroteType)
    : CSharpSite(Location, "ProcessDataRead");

/// <summary>Keep all occurrences of the same action together, in rule order.</summary>
internal sealed record CSharpSites(ValueList<CSharpSite> Items) : UpgradeDetail
{
    internal CSharpSites MapLocations(Func<CSharpLocation, CSharpLocation> map) =>
        new([.. Items.Select(site => site with { Location = map(site.Location) })]);

    internal static UpgradeFinding Review(string code, params IReadOnlyList<CSharpSite> sites) =>
        UpgradeFinding.Review(code, new CSharpSites([.. sites]), evidence: Evidence(sites));

    internal static UpgradeFinding Manual(string code, params IReadOnlyList<CSharpSite> sites) =>
        UpgradeFinding.Manual(code, new CSharpSites([.. sites]), evidence: Evidence(sites));

    internal static UpgradeFinding ReviewChange(string code, params IReadOnlyList<CSharpSite> sites) =>
        UpgradeFinding.ReviewChange(code, new CSharpSites([.. sites]), evidence: Evidence(sites));

    internal static UpgradeFinding Changed(string code, params IReadOnlyList<CSharpSite> sites) =>
        UpgradeFinding.Changed(code, new CSharpSites([.. sites]), evidence: Evidence(sites));

    private static UpgradeEvidence[] Evidence(IReadOnlyList<CSharpSite> sites) =>
        [.. sites.Select(static s => s.Location.Evidence(s.Symbol)).Distinct()];
}
