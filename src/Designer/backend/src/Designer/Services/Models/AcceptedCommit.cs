using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Designer.Services.Models;

/// <summary>A release Designer accepted, and the commit it accepted it at, which the build builds.</summary>
/// <param name="Commit">The SHA of the commit.</param>
/// <param name="Release">What was accepted.</param>
public sealed record AcceptedCommit(string Commit, AcceptedRelease Release);
