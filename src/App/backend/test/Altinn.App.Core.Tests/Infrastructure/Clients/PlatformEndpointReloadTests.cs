using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Infrastructure.Clients.Register;
using Altinn.App.Core.Infrastructure.Clients.Storage;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Registers;
using Altinn.App.Core.Internal.Runtime;
using Altinn.App.Core.Models;
using Altinn.Common.AccessTokenClient.Services;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Moq;
using Newtonsoft.Json;

namespace Altinn.App.Core.Tests.Infrastructure.Clients;

/// <summary>
/// The platform's addresses apply while the app runs: a client resolved after the runtime file changes calls the new
/// address, and the pages of one query stay on the address the query started on.
/// </summary>
public sealed class PlatformEndpointReloadTests : IDisposable
{
    private const string ProxyA = "http://proxy-a.test";
    private const string ProxyB = "http://proxy-b.test";

    private readonly string _runtimeDirectory = RuntimeDirectoryTestEnvironment.Create(
        Directory.CreateTempSubdirectory("altinn-app-runtime-").FullName
    );
    private readonly RecordingHandler _handler = new();

    [Fact]
    public async Task A_New_Storage_Client_Calls_The_Reloaded_Endpoint_And_A_Query_Keeps_Its_Endpoint()
    {
        WriteEndpoints(ProxyA, KubernetesProjectedVolume.InitialVersionLastWriteTimeUtc);
        using ConfigurationRoot configuration = BuildConfiguration();
        await using ServiceProvider services = BuildServices(configuration);
        // The endpoint changes while the first page of the query is in flight.
        _handler.OnFirstRequest = () =>
            ChangeEndpoints(services.GetRequiredService<IOptionsMonitor<PlatformSettings>>(), ProxyB);

        List<Instance> instances = await services
            .GetRequiredService<IInstanceClient>()
            .GetInstances(new Dictionary<string, StringValues> { ["appId"] = "ttd/app" });

        Assert.Equal(2, instances.Count);
        Assert.Equal(
            [
                $"{ProxyA}/storage/api/v1/instances?appId=ttd%2Fapp",
                $"{ProxyA}/storage/api/v1/instances?appId=ttd%2Fapp&continuationtoken=next",
            ],
            _handler.Requests
        );

        _handler.Requests.Clear();
        await services
            .GetRequiredService<IInstanceClient>()
            .GetInstances(new Dictionary<string, StringValues> { ["appId"] = "ttd/app" });

        Assert.All(_handler.Requests, request => Assert.StartsWith($"{ProxyB}/storage/api/v1/", request));
    }

    [Fact]
    public async Task A_New_Register_Client_Calls_The_Reloaded_Endpoint()
    {
        WriteEndpoints(ProxyA, KubernetesProjectedVolume.InitialVersionLastWriteTimeUtc);
        using ConfigurationRoot configuration = BuildConfiguration();
        await using ServiceProvider services = BuildServices(configuration);

        await services.GetRequiredService<IOrganizationClient>().GetOrganization("123456789");
        await ChangeEndpoints(services.GetRequiredService<IOptionsMonitor<PlatformSettings>>(), ProxyB);
        await services.GetRequiredService<IOrganizationClient>().GetOrganization("123456789");

        Assert.Equal(
            [$"{ProxyA}/register/api/v1/organizations/123456789", $"{ProxyB}/register/api/v1/organizations/123456789"],
            _handler.Requests
        );
    }

    public void Dispose() => Directory.Delete(_runtimeDirectory, recursive: true);

    private async Task ChangeEndpoints(IOptionsMonitor<PlatformSettings> monitor, string proxy)
    {
        WriteEndpoints(proxy, KubernetesProjectedVolume.UpdatedVersionLastWriteTimeUtc);
        await Wait.Until(
            () => monitor.CurrentValue.ApiStorageEndpoint.StartsWith(proxy, StringComparison.Ordinal),
            TimeSpan.FromSeconds(30)
        );
    }

    private void WriteEndpoints(string proxy, DateTime lastWriteTimeUtc)
    {
        string file = Path.Join(new RuntimeDirectory(_runtimeDirectory).RuntimeConfiguration, "20-environment.json");
        File.WriteAllText(
            file,
            System.Text.Json.JsonSerializer.Serialize(
                new
                {
                    PlatformSettings = new
                    {
                        ApiStorageEndpoint = $"{proxy}/storage/api/v1/",
                        ApiRegisterEndpoint = $"{proxy}/register/api/v1/",
                    },
                }
            )
        );
        // The polling watcher sees a change by the file's time.
        File.SetLastWriteTimeUtc(file, lastWriteTimeUtc);
    }

    private ConfigurationRoot BuildConfiguration() =>
        (ConfigurationRoot)
            new ConfigurationBuilder()
                .Add(
                    new RuntimeFilesConfigurationSource(
                        new RuntimeDirectory(_runtimeDirectory).RuntimeConfiguration,
                        RuntimeLayer.RuntimeConfiguration
                    )
                )
                .Build();

    private ServiceProvider BuildServices(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        // The same registrations as AddPlatformServices.
        services.Configure<PlatformSettings>(configuration.GetSection("PlatformSettings"));
        services.AddHttpClient<IInstanceClient, InstanceClient>();
        services.AddHttpClient<IOrganizationClient, RegisterERClient>();
        services.ConfigureHttpClientDefaults(builder => builder.ConfigurePrimaryHttpMessageHandler(() => _handler));

        var tokenResolver = new Mock<IAuthenticationTokenResolver>();
        tokenResolver
            .Setup(r => r.GetAccessToken(It.IsAny<AuthenticationMethod>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(JwtToken.Parse(TestAuthentication.GetServiceOwnerToken(org: "ttd")));
        services.AddSingleton(tokenResolver.Object);
        services.AddSingleton(Mock.Of<IAppMetadata>(m => m.ApplicationMetadata == new ApplicationMetadata("ttd/app")));
        services.AddSingleton(
            Mock.Of<IAccessTokenGenerator>(g =>
                g.GenerateAccessToken(It.IsAny<string>(), It.IsAny<string>()) == "token"
            )
        );
        return services.BuildServiceProvider();
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private Func<Task>? _onFirstRequest;

        public ConcurrentQueue<string> Requests { get; } = new();

        public Func<Task>? OnFirstRequest
        {
            set => _onFirstRequest = value;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            string uri = request.RequestUri!.ToString();
            Requests.Enqueue(uri);
            if (Interlocked.Exchange(ref _onFirstRequest, null) is { } onFirstRequest)
            {
                await onFirstRequest();
            }

            string body;
            if (uri.Contains("/storage/", StringComparison.Ordinal))
            {
                bool firstPage = !uri.Contains("continuationtoken", StringComparison.Ordinal);
                body = JsonConvert.SerializeObject(
                    new QueryResponse<Instance>
                    {
                        Count = 1,
                        Instances = [new Instance { Id = $"1337/{Guid.NewGuid()}" }],
                        // Storage answers with the next page's address on its own host.
                        Next = firstPage
                            ? "https://platform.altinn.no/storage/api/v1/instances?appId=ttd%2Fapp&continuationtoken=next"
                            : null,
                    }
                );
            }
            else
            {
                body = """{ "orgNumber": "123456789" }""";
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }
}
