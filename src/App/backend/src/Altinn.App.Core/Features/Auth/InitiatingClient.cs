using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Models;
using Altinn.Platform.Profile.Models;

namespace Altinn.App.Core.Features.Auth;

/// <summary>
/// The client a workflow engine callback acts for: the one whose request started the work.
/// </summary>
public abstract class InitiatingClient
{
    /// <summary>
    /// The authentication level the client had when it started the work.
    /// </summary>
    public int AuthenticationLevel { get; }

    private InitiatingClient(int authenticationLevel)
    {
        AuthenticationLevel = authenticationLevel;
    }

    /// <summary>
    /// A user, such as one logged in through the Altinn portal or ID-porten.
    /// </summary>
    public sealed class User : InitiatingClient
    {
        /// <summary>
        /// User ID
        /// </summary>
        public int UserId { get; }

        private readonly Func<int, Task<UserProfile?>> _getUserProfile;
        private UserProfile? _profile;

        internal User(int userId, int authenticationLevel, Func<int, Task<UserProfile?>> getUserProfile)
            : base(authenticationLevel)
        {
            UserId = userId;
            _getUserProfile = getUserProfile;
        }

        /// <summary>
        /// Lookup the user profile for the user.
        /// </summary>
        /// <exception cref="InvalidOperationException">If the profile couldn't be found</exception>
        public async Task<UserProfile> LookupProfile() =>
            _profile ??=
                await _getUserProfile(UserId)
                ?? throw new InvalidOperationException($"Could not get user profile for user: {UserId}");
    }

    /// <summary>
    /// A system user, acting for the organization that owns it.
    /// </summary>
    public sealed class SystemUser : InitiatingClient
    {
        /// <summary>
        /// System user ID
        /// </summary>
        public Guid SystemUserId { get; }

        /// <summary>
        /// Organization number of the system user
        /// </summary>
        public OrganizationNumber SystemUserOrgNr { get; }

        internal SystemUser(Guid systemUserId, OrganizationNumber systemUserOrgNr, int authenticationLevel)
            : base(authenticationLevel)
        {
            SystemUserId = systemUserId;
            SystemUserOrgNr = systemUserOrgNr;
        }
    }

    /// <summary>
    /// An Altinn service owner.
    /// </summary>
    public sealed class ServiceOwner : InitiatingClient
    {
        /// <summary>
        /// Organization/service owner name
        /// </summary>
        public string Name { get; }

        internal ServiceOwner(string name, int authenticationLevel)
            : base(authenticationLevel)
        {
            Name = name;
        }
    }

    /// <summary>
    /// The client <paramref name="actor"/> names. The app only builds actors that name one.
    /// </summary>
    internal static InitiatingClient From(Actor actor, Func<int, Task<UserProfile?>> getUserProfile)
    {
        int authenticationLevel =
            actor.AuthenticationLevel
            ?? throw new ArgumentException("The actor has no authentication level", nameof(actor));

        return actor switch
        {
            { UserId: int userId } => new User(userId, authenticationLevel, getUserProfile),
            { SystemUserId: Guid systemUserId, SystemUserOwnerOrgNo: { } orgNo } => new SystemUser(
                systemUserId,
                OrganizationNumber.Parse(orgNo),
                authenticationLevel
            ),
            { OrgId: { } org } => new ServiceOwner(org, authenticationLevel),
            _ => throw new ArgumentException("The actor names no client", nameof(actor)),
        };
    }
}
