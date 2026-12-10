namespace Altinn.Studio.Common.Domain.App;

/// <summary>A version of an app that runs in an environment.</summary>
/// <param name="App">The app.</param>
/// <param name="Environment">The environment the app runs in.</param>
/// <param name="Version">The version that runs, which is the tag of the release it was deployed from.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record AppDeployment(AppIdentifier App, RuntimeEnvironment Environment, AppVersion Version);
