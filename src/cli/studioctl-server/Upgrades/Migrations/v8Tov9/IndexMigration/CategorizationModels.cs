namespace Altinn.Studio.Cli.Upgrade.v8Tov9.IndexMigration;

/// <summary>Frontend files referenced by the template, including local development overrides.</summary>
[Flags]
internal enum FrameworkAssets
{
    None = 0,
    HostedScript = 1,
    LocalScript = 2,
    HostedStylesheet = 4,
    LocalStylesheet = 8,
    Scripts = HostedScript | LocalScript,
    Stylesheets = HostedStylesheet | LocalStylesheet,
}

internal enum IndexRegion
{
    Document,
    Head,
    Body,
}

internal sealed record UnexpectedElement(string TagName, IndexRegion Region);

// Keep the classification independent of both the extracted source and any UI text.
internal enum InlineClassification
{
    Empty,
    NoStatements,
    LoadScriptCall,
    LoadScriptDefinition,
    TemplateStatements,
    UnparsedScript,
    CustomOutsideLoadScript,
    MissingAppIdentity,
    UnknownLoadScriptAssignments,
    CustomLoadScript,
    UnknownWindowAssignments,
    CustomScript,
    NoCssRules,
    TemplateStyle,
    CustomStyle,
}

internal sealed record InlineAnalysis(InlineClassification Classification, string? CleanedContent = null)
{
    public bool IsStandard =>
        Classification
            is InlineClassification.LoadScriptCall
                or InlineClassification.LoadScriptDefinition
                or InlineClassification.TemplateStatements
                or InlineClassification.TemplateStyle;
}

internal sealed record InlineBlock(InlineClassification Classification, string Content);

internal sealed class CategorizationResult
{
    public FrameworkAssets FrameworkAssets { get; set; }
    public List<BrowserScript> Scripts { get; } = [];
    public List<BrowserStylesheet> Stylesheets { get; } = [];
    public List<InlineBlock> InlineScripts { get; } = [];
    public List<InlineBlock> InlineStyles { get; } = [];
    public List<UnexpectedElement> UnexpectedElements { get; } = [];
}
