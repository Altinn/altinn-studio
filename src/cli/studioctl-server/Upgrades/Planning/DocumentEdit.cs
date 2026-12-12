namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// An edit relative to the document the rule actually read. Absence differs from an empty file.
/// A batch describes a single transition, with at most one proposal for each destination.
/// </summary>
internal sealed record DocumentEdit(string Path, byte[]? Expected, byte[]? Proposed)
{
    // After a rule proves its change, later rules may still edit the same file. Register
    // the specific property they must preserve, without freezing unrelated document content.
    internal Func<ReadOnlySpan<byte>, bool>? AcceptsLaterRevision { get; init; }
}
