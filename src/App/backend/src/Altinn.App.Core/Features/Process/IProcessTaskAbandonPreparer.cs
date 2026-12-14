using Altinn.App.Core.Models.Validation;

namespace Altinn.App.Core.Features.Process;

/// <summary>
/// Settles external work after the reject route is known, while the task can still refuse to leave.
/// The caller saves staged changes even when the task returns a validation issue.
/// </summary>
internal interface IProcessTaskAbandonPreparer
{
    Task<ValidationIssue?> PrepareAbandon(IInstanceDataMutator dataMutator, CancellationToken cancellationToken);
}
