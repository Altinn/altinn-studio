namespace Altinn.Studio.Cli.UpgradeV2.V8ToV9;

/// <summary>The project of the app as it was before the upgrade, which compiles against v8 of the app library.</summary>
internal static class V8Project
{
    public const string Id = "csharp.analysis";

    // Loading the project takes a restore and a build of it, which come with the tools a migration can run. Until
    // then there is no value, and the C# migrations work from syntax.
    public static readonly Derived<CSharpProject> Value = new(
        Id,
        "Semantic analysis",
        _ => Task.FromResult<CSharpProject?>(null)
    );
}
