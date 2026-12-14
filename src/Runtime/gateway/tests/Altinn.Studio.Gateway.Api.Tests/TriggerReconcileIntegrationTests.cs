using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Altinn.Studio.Gateway.Contracts.Deploy;
using k8s;
using k8s.Models;

namespace Altinn.Studio.Gateway.Api.Tests;

[Trait("Category", "Kubernetes")]
public sealed class TriggerReconcileIntegrationTests : IAsyncLifetime
{
    private const string TestNamespace = "default";
    private const string TestAppName = "test-app";
    private const string SyncrootOciRepoName = "apps-syncroot-repo";
    private const string SyncrootKustomizationName = "syncroot-apps-kustomization";
    private const string ReconcileAnnotation = "reconcile.fluxcd.io/requestedAt";
    private static readonly TimeSpan ResourceStateTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ResourcePollInterval = TimeSpan.FromMilliseconds(200);

    private readonly IKubernetes _k8sClient;
    private readonly HttpClient _httpClient;

    public TriggerReconcileIntegrationTests()
    {
        _k8sClient = KindKubernetesClient.Create();
        _httpClient = new HttpClient { BaseAddress = new Uri("http://localhost:8020") };
    }

    private JsonObject? TestAppOciRepo = null;
    private JsonObject? TestAppKustomization = null;

    public async ValueTask InitializeAsync()
    {
        var testAppOciRepoObj = await _k8sClient.CustomObjects.GetNamespacedCustomObjectAsync(
            group: FluxApi.OciRepoGroup,
            version: FluxApi.V1,
            namespaceParameter: TestNamespace,
            plural: FluxApi.OciRepoPlural,
            name: TestAppName
        );
        var testAppKustomizationObj = await _k8sClient.CustomObjects.GetNamespacedCustomObjectAsync(
            group: FluxApi.KustomizationGroup,
            version: FluxApi.V1,
            namespaceParameter: TestNamespace,
            plural: FluxApi.KustomizationPlural,
            name: TestAppName
        );
        TestAppOciRepo = CleanCustomObj(testAppOciRepoObj);
        TestAppKustomization = CleanCustomObj(testAppKustomizationObj);
    }

    private JsonObject CleanCustomObj(object customObject)
    {
        if (customObject is not JsonElement element)
        {
            throw new InvalidOperationException();
        }
        var node = JsonNode.Parse(element.GetRawText());
        if (node is not JsonObject obj)
        {
            throw new InvalidOperationException();
        }
        if (obj.TryGetPropertyValue("metadata", out var metadataNode) && metadataNode is JsonObject metadataObj)
        {
            metadataObj.Remove("resourceVersion");
            metadataObj.Remove("uid");
            metadataObj.Remove("selfLink");
        }

        return obj;
    }

    private async Task DeleteTestApp(CancellationToken ct)
    {
        await DeleteCustomObjectIfExistsAsync(FluxApi.OciRepoGroup, FluxApi.OciRepoPlural, TestAppName, ct);
        await DeleteCustomObjectIfExistsAsync(FluxApi.KustomizationGroup, FluxApi.KustomizationPlural, TestAppName, ct);

        // Deletion is asynchronous in Kubernetes; wait until resources are actually gone before reconcile calls.
        await WaitForCustomObjectDeletedAsync(FluxApi.OciRepoGroup, FluxApi.OciRepoPlural, TestAppName, ct);
        await WaitForCustomObjectDeletedAsync(FluxApi.KustomizationGroup, FluxApi.KustomizationPlural, TestAppName, ct);
    }

    // Suspends the syncroot's Kustomization, and waits out a reconciliation that started before the suspension, since
    // that one still applies the app.
    private async Task SuspendSyncrootAsync(CancellationToken ct)
    {
        await SetSyncrootSuspendedAsync(true, ct);

        var deadline = TimeProvider.System.GetUtcNow() + ResourceStateTimeout;
        var idlePolls = 0;
        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            var syncroot = await _k8sClient.CustomObjects.GetNamespacedCustomObjectAsync(
                group: FluxApi.KustomizationGroup,
                version: FluxApi.V1,
                namespaceParameter: TestNamespace,
                plural: FluxApi.KustomizationPlural,
                name: SyncrootKustomizationName,
                cancellationToken: ct
            );
            idlePolls = IsReconciling(syncroot) ? 0 : idlePolls + 1;
            if (idlePolls == 3)
            {
                return;
            }

            await Task.Delay(ResourcePollInterval, ct);
        }

        throw new TimeoutException($"Timed out waiting for {SyncrootKustomizationName} to stop reconciling.");
    }

    private async Task SetSyncrootSuspendedAsync(bool suspended, CancellationToken ct) =>
        await _k8sClient.CustomObjects.PatchNamespacedCustomObjectAsync(
            new V1Patch(
                suspended ? """{"spec":{"suspend":true}}""" : """{"spec":{"suspend":false}}""",
                V1Patch.PatchType.MergePatch
            ),
            group: FluxApi.KustomizationGroup,
            version: FluxApi.V1,
            namespaceParameter: TestNamespace,
            plural: FluxApi.KustomizationPlural,
            name: SyncrootKustomizationName,
            cancellationToken: ct
        );

    private static bool IsReconciling(object kustomization)
    {
        if (
            kustomization is not JsonElement element
            || !element.TryGetProperty("status", out var status)
            || !status.TryGetProperty("conditions", out var conditions)
        )
        {
            return false;
        }

        foreach (var condition in conditions.EnumerateArray())
        {
            if (
                condition.TryGetProperty("type", out var type)
                && type.GetString() == "Reconciling"
                && condition.TryGetProperty("status", out var conditionStatus)
                && conditionStatus.GetString() == "True"
            )
            {
                return true;
            }
        }

        return false;
    }

    private async Task RestoreTestApp(CancellationToken ct = default)
    {
        await CreateOrWaitForCustomObjectActiveAsync(
            TestAppOciRepo,
            FluxApi.OciRepoGroup,
            FluxApi.OciRepoPlural,
            TestAppName,
            ct
        );
        await CreateOrWaitForCustomObjectActiveAsync(
            TestAppKustomization,
            FluxApi.KustomizationGroup,
            FluxApi.KustomizationPlural,
            TestAppName,
            ct
        );
    }

    public async ValueTask DisposeAsync()
    {
        await RestoreTestApp();
        _k8sClient.Dispose();
        _httpClient.Dispose();
    }

    [Fact]
    public async Task TriggerReconcile_ExistingApp_TriggersBothOciRepoAndKustomization()
    {
        var ct = TestContext.Current.CancellationToken;
        var originEnvironment = "local";

        var token = FakeMaskinportenTokenGenerator.GenerateValidToken();
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var initialOciRepoAnnotation = await GetOciRepoAnnotationAsync(TestAppName, ct);
        var initialKustomizationAnnotation = await GetKustomizationAnnotationAsync(TestAppName, ct);

        var request = new TriggerReconcileRequest(IsUndeploy: false);
        var response = await _httpClient.PostAsJsonAsync(
            $"/runtime/gateway/api/v1/deploy/apps/{TestAppName}/{originEnvironment}/reconcile",
            request,
            ct
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var newOciRepoAnnotation = await GetOciRepoAnnotationAsync(TestAppName, ct);
        var newKustomizationAnnotation = await GetKustomizationAnnotationAsync(TestAppName, ct);

        Assert.NotNull(newOciRepoAnnotation);
        Assert.NotEqual(initialOciRepoAnnotation, newOciRepoAnnotation);
        Assert.Matches(FluxApi.TimestampPattern(), newOciRepoAnnotation);

        Assert.NotNull(newKustomizationAnnotation);
        Assert.NotEqual(initialKustomizationAnnotation, newKustomizationAnnotation);
        Assert.Matches(FluxApi.TimestampPattern(), newKustomizationAnnotation);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task TriggerReconcile_NewAppOrUndeploy_TriggersSyncrootReconciliation(bool isNewApp, bool isUndeploy)
    {
        var ct = TestContext.Current.CancellationToken;

        try
        {
            if (isNewApp)
            {
                // The syncroot creates the app again when it reconciles, which the undeploy case asks it to do. It must
                // not reconcile while the app is gone.
                await SuspendSyncrootAsync(ct);
                await DeleteTestApp(ct);
            }

            var originEnvironment = "local";

            var token = FakeMaskinportenTokenGenerator.GenerateValidToken();
            _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var initialOciRepoAnnotation = await GetOciRepoAnnotationAsync(SyncrootOciRepoName, ct);
            var initialKustomizationAnnotation = await GetKustomizationAnnotationAsync(SyncrootKustomizationName, ct);

            // if IsNewApp == true we need to remove ocirepo and kustomization
            var request = new TriggerReconcileRequest(IsUndeploy: isUndeploy);
            var response = await _httpClient.PostAsJsonAsync(
                $"/runtime/gateway/api/v1/deploy/apps/{TestAppName}/{originEnvironment}/reconcile",
                request,
                ct
            );

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var newOciRepoAnnotation = await GetOciRepoAnnotationAsync(SyncrootOciRepoName, ct);
            var newKustomizationAnnotation = await GetKustomizationAnnotationAsync(SyncrootKustomizationName, ct);

            Assert.NotNull(newOciRepoAnnotation);
            Assert.NotEqual(initialOciRepoAnnotation, newOciRepoAnnotation);
            Assert.Matches(FluxApi.TimestampPattern(), newOciRepoAnnotation);

            Assert.NotNull(newKustomizationAnnotation);
            Assert.NotEqual(initialKustomizationAnnotation, newKustomizationAnnotation);
            Assert.Matches(FluxApi.TimestampPattern(), newKustomizationAnnotation);
        }
        finally
        {
            if (isNewApp)
            {
                await SetSyncrootSuspendedAsync(false, CancellationToken.None);
            }
            await RestoreTestApp(ct);
        }
    }

    [Fact]
    public async Task TriggerReconcile_TimestampFormat_IsRfc3339()
    {
        var ct = TestContext.Current.CancellationToken;
        var originEnvironment = "local";

        var token = FakeMaskinportenTokenGenerator.GenerateValidToken();
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var request = new TriggerReconcileRequest(IsUndeploy: false);
        var response = await _httpClient.PostAsJsonAsync(
            $"/runtime/gateway/api/v1/deploy/apps/{TestAppName}/{originEnvironment}/reconcile",
            request,
            ct
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var annotation = await GetOciRepoAnnotationAsync(TestAppName, ct);
        Assert.NotNull(annotation);
        Assert.Matches(FluxApi.TimestampPattern(), annotation);
        Assert.EndsWith("Z", annotation, StringComparison.Ordinal);
    }

    private async Task<string?> GetOciRepoAnnotationAsync(string name, CancellationToken ct) =>
        await GetReconcileAnnotationAsync(FluxApi.OciRepoGroup, FluxApi.OciRepoPlural, name, ct);

    private async Task<string?> GetKustomizationAnnotationAsync(string name, CancellationToken ct) =>
        await GetReconcileAnnotationAsync(FluxApi.KustomizationGroup, FluxApi.KustomizationPlural, name, ct);

    private async Task<string?> GetReconcileAnnotationAsync(
        string group,
        string plural,
        string name,
        CancellationToken ct
    )
    {
        try
        {
            var result = await _k8sClient.CustomObjects.GetNamespacedCustomObjectAsync(
                group: group,
                version: FluxApi.V1,
                namespaceParameter: TestNamespace,
                plural: plural,
                name: name,
                cancellationToken: ct
            );

            if (
                result is JsonElement element
                && element.TryGetProperty("metadata", out var metadata)
                && metadata.TryGetProperty("annotations", out var annotations)
                && annotations.TryGetProperty(ReconcileAnnotation, out var annotation)
            )
            {
                return annotation.GetString();
            }
        }
        catch
        {
            // Resource might not exist
        }

        return null;
    }

    private async Task DeleteCustomObjectIfExistsAsync(string group, string plural, string name, CancellationToken ct)
    {
        try
        {
            await _k8sClient.CustomObjects.DeleteNamespacedCustomObjectAsync(
                group: group,
                version: FluxApi.V1,
                namespaceParameter: TestNamespace,
                plural: plural,
                name: name,
                cancellationToken: ct
            );
        }
        catch (k8s.Autorest.HttpOperationException ex) when (ex.Response.StatusCode == HttpStatusCode.NotFound)
        {
            // Object already gone.
        }
    }

    private async Task WaitForCustomObjectDeletedAsync(string group, string plural, string name, CancellationToken ct)
    {
        var started = TimeProvider.System.GetUtcNow();
        var deadline = started + ResourceStateTimeout;
        string? lastSeen = null;
        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            try
            {
                var current = await _k8sClient.CustomObjects.GetNamespacedCustomObjectAsync(
                    group: group,
                    version: FluxApi.V1,
                    namespaceParameter: TestNamespace,
                    plural: plural,
                    name: name,
                    cancellationToken: ct
                );
                lastSeen = DescribeMetadata(current);
            }
            catch (k8s.Autorest.HttpOperationException ex) when (ex.Response.StatusCode == HttpStatusCode.NotFound)
            {
                return;
            }

            await Task.Delay(ResourcePollInterval, ct);
        }

        // An object created after the wait started was deleted and then created again, as the syncroot does when it
        // reconciles. One with a deletionTimestamp still has a finalizer that its controller has not removed.
        throw new TimeoutException(
            $"Timed out waiting for {group}/{plural}/{name} to be deleted. Waited from {started:O}, last saw {lastSeen}."
        );
    }

    private static string DescribeMetadata(object customObject)
    {
        if (customObject is not JsonElement element || !element.TryGetProperty("metadata", out var metadata))
        {
            return "an object without metadata";
        }

        string Field(string name) => metadata.TryGetProperty(name, out var value) ? value.ToString() : "none";
        return $"uid {Field("uid")}, creationTimestamp {Field("creationTimestamp")}, "
            + $"deletionTimestamp {Field("deletionTimestamp")}, finalizers {Field("finalizers")}";
    }

    private async Task CreateOrWaitForCustomObjectActiveAsync(
        JsonObject? customObject,
        string group,
        string plural,
        string name,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(customObject);

        var deadline = TimeProvider.System.GetUtcNow() + ResourceStateTimeout;
        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            try
            {
                await _k8sClient.CustomObjects.CreateNamespacedCustomObjectAsync(
                    customObject,
                    group: group,
                    version: FluxApi.V1,
                    namespaceParameter: TestNamespace,
                    plural: plural,
                    cancellationToken: ct
                );
            }
            catch (k8s.Autorest.HttpOperationException ex) when (ex.Response.StatusCode == HttpStatusCode.Conflict)
            {
                // Resource may still be terminating after a delete in another test.
            }

            if (await IsCustomObjectActiveAsync(group, plural, name, ct))
            {
                return;
            }

            await Task.Delay(ResourcePollInterval, ct);
        }

        throw new TimeoutException($"Timed out waiting for {group}/{plural}/{name} to become active.");
    }

    private async Task<bool> IsCustomObjectActiveAsync(string group, string plural, string name, CancellationToken ct)
    {
        try
        {
            var result = await _k8sClient.CustomObjects.GetNamespacedCustomObjectAsync(
                group: group,
                version: FluxApi.V1,
                namespaceParameter: TestNamespace,
                plural: plural,
                name: name,
                cancellationToken: ct
            );

            if (
                result is JsonElement element
                && element.TryGetProperty("metadata", out var metadata)
                && metadata.TryGetProperty("deletionTimestamp", out var deletionTimestamp)
                && deletionTimestamp.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined
            )
            {
                return false;
            }

            return true;
        }
        catch (k8s.Autorest.HttpOperationException ex) when (ex.Response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }
}
