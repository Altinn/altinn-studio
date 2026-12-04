using Microsoft.AspNetCore.Authorization;

namespace Altinn.Studio.Designer.Infrastructure.Authorization;

/// <summary>
/// The requirement of seeing the platform-wide admin pages, which show every service owner.
/// </summary>
public sealed class StudioPlatformAccessRequirement : IAuthorizationRequirement { }
