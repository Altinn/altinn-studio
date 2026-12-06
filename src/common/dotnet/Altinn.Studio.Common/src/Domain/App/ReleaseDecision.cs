namespace Altinn.Studio.Common.Domain.App;

/// <summary>Whether the control plane accepts a release of an app, and what an accepted release is.</summary>
public abstract record ReleaseDecision
{
    private ReleaseDecision() { }

    /// <summary>
    /// Accepts a release from its files, or refuses it. It refuses a <c>deployment/app.yaml</c> with problems first,
    /// then a release whose runtime version is unclear.
    /// </summary>
    /// <param name="files">The release's files.</param>
    /// <param name="contract">The contract, with the runtime versions this build knows.</param>
    public static ReleaseDecision Accept(ReleaseFiles files, AppContract contract)
    {
        AppSpec? spec = null;
        switch (files.Spec)
        {
            case AppSpecDecision.Refused refused:
                return new RefusedSpec(refused.Problems);
            case AppSpecDecision.Accepted accepted:
                spec = accepted.Spec;
                break;
        }

        AppDescription app = files.Description();
        SemanticVersion? library = LibraryVersion(app);
        return RuntimeVersionDecision.Decide(app, spec, contract) switch
        {
            RuntimeVersionDecision.Stopped stopped => new RefusedRuntimeVersion(stopped.Reason, stopped.Message),
            RuntimeVersionDecision.Decided decided => new Accepted(
                new AcceptedRelease(decided.Version, library, spec ?? AppSpec.Default)
            ),
            _ => new Accepted(new AcceptedRelease(null, library, null)),
        };
    }

    // A floating version says nothing about what the image holds.
    private static SemanticVersion? LibraryVersion(AppDescription app) =>
        app switch
        {
            AppDescription.FormsApp.V8OrEarlier { Library.SemanticVersion: { } version } => version,
            AppDescription.FormsApp.V9OrLater { Library.SemanticVersion: { } version } => version,
            AppDescription.FormsApp.Inconsistent { Library.SemanticVersion: { } version } => version,
            _ => null,
        };

    /// <summary>The release is accepted.</summary>
    /// <param name="Release">What was accepted.</param>
    public sealed record Accepted(AcceptedRelease Release) : ReleaseDecision;

    /// <summary>The release is refused, since its <c>deployment/app.yaml</c> is not valid.</summary>
    /// <param name="Problems">Each problem, in the order of the file.</param>
    public sealed record RefusedSpec(ValueList<AppSpecProblem> Problems) : ReleaseDecision;

    /// <summary>The release is refused, since its runtime version is not clear.</summary>
    /// <param name="Reason">Why.</param>
    /// <param name="Message">What is wrong, and what the app developer can do.</param>
    public sealed record RefusedRuntimeVersion(RuntimeVersionStopReason Reason, string Message) : ReleaseDecision;
}

/// <summary>A release the control plane accepted.</summary>
public sealed record AcceptedRelease
{
    internal AcceptedRelease(RuntimeVersion? runtimeVersion, SemanticVersion? libraryVersion, AppSpec? spec)
    {
        RuntimeVersion = runtimeVersion;
        LibraryVersion = libraryVersion;
        Spec = spec;
    }

    /// <summary>The runtime version, or <c>null</c> for a legacy release.</summary>
    public RuntimeVersion? RuntimeVersion { get; }

    /// <summary>The exact version of the forms app library, for a forms app that references one.</summary>
    public SemanticVersion? LibraryVersion { get; }

    /// <summary>The app spec, which a release has exactly when it has a runtime version.</summary>
    public AppSpec? Spec { get; }
}
