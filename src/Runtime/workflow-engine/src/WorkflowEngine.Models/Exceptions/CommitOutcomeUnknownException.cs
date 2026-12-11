#pragma warning disable CA1032 // Standard exception constructors are intentionally omitted — this exception requires domain-specific parameters

namespace WorkflowEngine.Models.Exceptions;

/// <summary>
/// Thrown when the database's answer to a commit was lost, so the transaction may or may not have taken effect.
/// It is for writes that select their own rows, where a second attempt would act on a new set on top of the
/// first: such a write must not be tried again, and its caller cannot tell whether it happened.
/// </summary>
public sealed class CommitOutcomeUnknownException : EngineException
{
    /// <summary>
    /// Creates a new <see cref="CommitOutcomeUnknownException"/> for the failure the commit ended in.
    /// </summary>
    public CommitOutcomeUnknownException(Exception innerException)
        : base(
            "The answer to the commit was lost, so it is not known whether the change was made. It is not tried again.",
            innerException
        ) { }
}
