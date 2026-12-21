using System.Globalization;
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

    /// <summary>
    /// Splits an instance ID, <c>{instanceOwnerPartyId}/{instanceGuid}</c>, into a party ID and a GUID for a log. A part
    /// that is missing or malformed is <see langword="null"/>.
    /// </summary>
    internal static (int? InstanceOwnerPartyId, Guid? InstanceGuid) Split(string? instanceId)
    {
        if (string.IsNullOrEmpty(instanceId))
        {
            return (null, null);
        }

        int slash = instanceId.IndexOf('/', StringComparison.Ordinal);
        ReadOnlySpan<char> owner = slash < 0 ? [] : instanceId.AsSpan(0, slash);
        ReadOnlySpan<char> guid = slash < 0 ? instanceId : instanceId.AsSpan(slash + 1);
        return (
            int.TryParse(owner, NumberStyles.None, CultureInfo.InvariantCulture, out int partyId) ? partyId : null,
            Guid.TryParse(guid, out Guid instanceGuid) ? instanceGuid : null
        );
    }
}
