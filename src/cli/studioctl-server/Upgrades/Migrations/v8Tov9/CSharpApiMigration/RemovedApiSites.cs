using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>Occurrences in the scanned revision. Local arguments may contain private app data.</summary>
internal sealed record RemovedApiSites(ApiAction Action, ValueList<CSharpApiMatch> Matches) : UpgradeDetail;

/// <summary>Additional facts about a usage, separate from the symbol recorded in source evidence.</summary>
internal abstract record ApiUsage
{
    public sealed record Invocation(int ArgumentCount) : ApiUsage;

    public sealed record ArgumentReference(string Name) : ApiUsage;

    public sealed record Declaration(int ParameterCount) : ApiUsage;

    public sealed record InjectedService(string Interface) : ApiUsage;

    public sealed record Cast : ApiUsage;

    public sealed record Lambda : ApiUsage;

    public sealed record ConstructorArgument(string Expression) : ApiUsage;

    public sealed record ConfigurationSection(string Name) : ApiUsage;
}
