namespace Altinn.Studio.Designer.Filters.Deployments;

/// <summary>
/// Why Studio did not create a release. The frontend shows <c>api_errors.{code}</c>.
/// </summary>
public static class ReleaseErrorCodes
{
    public const string RuntimeVersionUnclear = nameof(RuntimeVersionUnclear);
    public const string AppSpecInvalid = nameof(AppSpecInvalid);
    public const string DockerfileMissing = nameof(DockerfileMissing);
    public const string AppStatusInvalid = nameof(AppStatusInvalid);
    public const string AppStatusMissing = nameof(AppStatusMissing);
}
