using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Features;

/// <summary>
/// The parts of an instance's ID that logs name as <c>altinn.instance.owner.party.id</c> and
/// <c>altinn.instance.guid</c>. Unlike <see cref="Models.InstanceIdentifier"/> it never throws, so a log call can't
/// fail on an instance whose ID is missing or malformed.
/// </summary>
internal static class InstanceLogIds
{
    /// <summary>
    /// Splits <paramref name="instance"/>'s ID, <c>{instanceOwnerPartyId}/{instanceGuid}</c>, for a log.
    /// </summary>
    internal static (string? InstanceOwnerPartyId, string? InstanceGuid) Of(Instance? instance) => Of(instance?.Id);

    /// <summary>
    /// Splits an instance ID, <c>{instanceOwnerPartyId}/{instanceGuid}</c>, for a log.
    /// </summary>
    internal static (string? InstanceOwnerPartyId, string? InstanceGuid) Of(string? instanceId)
    {
        if (string.IsNullOrEmpty(instanceId))
            return (null, null);

        int separator = instanceId.IndexOf('/', StringComparison.Ordinal);
        return separator < 0 ? (null, instanceId) : (instanceId[..separator], instanceId[(separator + 1)..]);
    }
}
