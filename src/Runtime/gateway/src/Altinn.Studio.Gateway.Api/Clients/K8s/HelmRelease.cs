using System.Text.Json;

namespace Altinn.Studio.Gateway.Api.Clients.K8s;

internal sealed class HelmRelease
{
    private readonly JsonElement _root;

    public HelmRelease(JsonElement root)
    {
        _root = root.Clone();
    }

    public string? GetName()
    {
        if (
            _root.TryGetProperty("metadata", out var metadata)
            && metadata.TryGetProperty("name", out var name)
            && name.ValueKind == JsonValueKind.String
            && name.GetString() is { Length: > 0 } helmReleaseName
        )
        {
            return helmReleaseName;
        }

        return null;
    }

    public string? GetUid() =>
        _root.TryGetProperty("metadata", out var metadata)
        && metadata.TryGetProperty("uid", out var uid)
        && uid.ValueKind == JsonValueKind.String
            ? uid.GetString()
            : null;

    /// <summary>
    /// Whether the HelmRelease is being deleted: Kubernetes has set its deletion timestamp, and Flux's finalizer keeps
    /// it until helm-controller has uninstalled the release.
    /// </summary>
    public bool IsBeingDeleted() =>
        _root.TryGetProperty("metadata", out var metadata)
        && metadata.TryGetProperty("deletionTimestamp", out var deletionTimestamp)
        && deletionTimestamp.ValueKind == JsonValueKind.String;

    /// <summary>
    /// The HelmRelease's <c>spec.install.remediation.retries</c>, or null when it sets none. A negative number retries a
    /// failed install without a limit.
    /// </summary>
    public int? GetInstallRemediationRetries() =>
        _root.TryGetProperty("spec", out var spec)
        && spec.TryGetProperty("install", out var install)
        && install.TryGetProperty("remediation", out var remediation)
        && remediation.TryGetProperty("retries", out var retries)
        && retries.ValueKind == JsonValueKind.Number
        && retries.TryGetInt32(out int value)
            ? value
            : null;

    /// <summary>
    /// Whether the HelmRelease is suspended: helm-controller then leaves it alone, and so does not retry its install.
    /// </summary>
    public bool IsSuspended() =>
        _root.TryGetProperty("spec", out var spec)
        && spec.TryGetProperty("suspend", out var suspend)
        && suspend.ValueKind == JsonValueKind.True;

    public string? GetImageTag()
    {
        if (
            _root.TryGetProperty("spec", out var spec)
            && spec.TryGetProperty("values", out var values)
            && values.TryGetProperty("image", out var image)
            && image.TryGetProperty("tag", out var tag)
            && tag.ValueKind == JsonValueKind.String
            && tag.GetString() is { Length: > 0 } imageTag
        )
        {
            return imageTag;
        }

        return null;
    }

    public IReadOnlyDictionary<string, string> GetLabels() => GetMetadataMap("labels");

    public IReadOnlyDictionary<string, string> GetAnnotations() => GetMetadataMap("annotations");

    private IReadOnlyDictionary<string, string> GetMetadataMap(string fieldName)
    {
        if (
            !_root.TryGetProperty("metadata", out var metadata)
            || !metadata.TryGetProperty(fieldName, out var values)
            || values.ValueKind != JsonValueKind.Object
        )
        {
            return new Dictionary<string, string>();
        }

        var result = new Dictionary<string, string>();
        foreach (var prop in values.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString() is { } value)
                result[prop.Name] = value;
        }

        return result;
    }
}
