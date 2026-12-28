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
    /// Splits <paramref name="instance"/>'s ID, <c>{instanceOwnerPartyId}/{instanceGuid}</c>, for a log. A part that is
    /// missing or malformed is <see langword="null"/>.
    /// </summary>
    internal static (int? InstanceOwnerPartyId, Guid? InstanceGuid) Of(Instance? instance)
    {
        if (instance?.Id is not { Length: > 0 } instanceId)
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
