namespace Altinn.Studio.Designer.TypedHttpClients.RuntimeGateway.Models;

internal sealed record AppDeploymentStatus
{
    public required bool IsDeployed { get; init; }
}
