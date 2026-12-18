namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// A route path in <c>deployment/app.yaml</c> under the path of the apps of the service owner a release is for, which
/// refuses the release.
/// </summary>
/// <param name="Path">Where in the file it is, such as <c>/spec/routes/paths/1</c>.</param>
/// <param name="Value">The path, such as <c>/ttd/other-app/</c>.</param>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed record RoutePathOfApps(string Path, string Value);
