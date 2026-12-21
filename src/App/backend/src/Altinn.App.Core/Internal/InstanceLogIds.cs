using System.Globalization;

namespace Altinn.App.Core.Internal;

/// <summary>
/// The values a log names an instance with, <c>altinn.instance.owner.party.id</c> and <c>altinn.instance.guid</c>, from
/// an instance ID of the form <c>{instanceOwnerPartyId}/{instanceGuid}</c>. Unlike <see cref="Models.InstanceIdentifier"/>,
/// it never throws, so that writing a log cannot fail: a part that is missing or malformed is <see langword="null"/>.
/// </summary>
internal static class InstanceLogIds
{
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
