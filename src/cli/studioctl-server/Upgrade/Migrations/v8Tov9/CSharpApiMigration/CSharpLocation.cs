namespace Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;

/// <summary>A site in the working revision and its origin in the app checkout.</summary>
internal readonly record struct CSharpLocation(string RelativePath, int Line, int OriginalLine)
{
    internal UpgradeEvidence Evidence(string symbol = "") => UpgradeEvidence.InApp(RelativePath, OriginalLine, symbol);

    internal string Format() => Line == 0 ? RelativePath : $"{RelativePath}:{Line}";

    internal static void AddGroup(
        List<UpgradeFinding> findings,
        string code,
        string summary,
        IReadOnlyList<(CSharpLocation Location, string Symbol, string Message)> sites,
        bool manual = false
    )
    {
        if (sites.Count == 0)
            return;

        var evidence = sites.Select(static site => site.Location.Evidence(site.Symbol)).Distinct().ToArray();
        findings.Add(
            manual ? UpgradeFinding.Manual(code, summary, evidence) : UpgradeFinding.Warning(code, summary, evidence)
        );
        foreach (var site in sites)
        {
            findings.Add(UpgradeFinding.Warning(code, site.Message, [site.Location.Evidence(site.Symbol)]));
        }
    }
}
