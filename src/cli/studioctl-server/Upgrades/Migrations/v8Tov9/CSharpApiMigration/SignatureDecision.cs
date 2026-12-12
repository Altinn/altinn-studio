using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>A member on a changing SDK interface. Its declaration may lie outside the app.</summary>
internal sealed record SignatureTarget(CSharpLocation? Location, string Member, string Interface)
{
    public UpgradeFinding Manual(string code, SignatureContext? context = null) =>
        UpgradeFinding.Manual(code, new SignatureDecision(this, context), Member, Evidence(context));

    public UpgradeFinding Changed(string code, SignatureContext context) =>
        UpgradeFinding.Changed(code, new SignatureDecision(this, context), Member, Evidence(context));

    public UpgradeFinding Review(string code, SignatureContext? context = null) =>
        UpgradeFinding.Review(code, new SignatureDecision(this, context), Member, Evidence(context));

    private UpgradeEvidence[] Evidence(SignatureContext? context)
    {
        if (context is not SignatureContext.Uses uses)
            return Location is { } at ? [at.Evidence(Member)] : [];

        var sites = uses.Locations.Select(at => at.Evidence(Member));
        if (Location is { } declaration)
            sites = sites.Prepend(declaration.Evidence(Member));
        return [.. sites.Distinct()];
    }
}

/// <summary>Details that explain a method change or why it needs human review.</summary>
internal sealed record SignatureDecision(SignatureTarget Target, SignatureContext? Context) : UpgradeDetail;

internal abstract record SignatureContext
{
    internal sealed record Uses(ValueList<CSharpLocation> Locations) : SignatureContext;

    internal sealed record Inherited(string Type, string Method) : SignatureContext;

    internal sealed record Lifecycle(
        string Phase,
        string? PrivateName = null,
        string? InheritedBy = null,
        bool PendingPort = false
    ) : SignatureContext;

    internal sealed record RelatedMember(string Name) : SignatureContext;

    internal sealed record NameConflict(string? ConflictingOverride, bool HasOverrides) : SignatureContext;
}
