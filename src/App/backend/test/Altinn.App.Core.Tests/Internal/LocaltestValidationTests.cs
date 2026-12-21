using System.Diagnostics;
using System.Net;
using System.Text;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Internal;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Moq;
using static Altinn.App.Core.Internal.LocaltestValidation;

namespace Altinn.App.Core.Tests.Internal;

public class LocaltestValidationTests
{
    private sealed record Fixture(WebApplication App, HttpMessageHandler Handler) : IAsyncDisposable
    {
        internal const string ApiPath = "/Home/Localtest/Version";

        public Mock<IHttpClientFactory> HttpClientFactoryMock =>
            Mock.Get(App.Services.GetRequiredService<IHttpClientFactory>());

        public FakeLocaltest Localtest => App.Services.GetRequiredService<FakeLocaltest>();

        public FakeTimeProvider TimeProvider => App.Services.GetRequiredService<FakeTimeProvider>();

        public LocaltestValidation Validator =>
            App.Services.GetServices<IHostedService>().OfType<LocaltestValidation>().Single();

        /// <param name="registerCustomAppServices">Registers more services in the app.</param>
        /// <param name="onRequest">Runs for every request the validator sends.</param>
        /// <param name="useNetwork">Sends requests over the network instead of to the fake localtest.</param>
        public static Fixture Create(
            Action<IServiceCollection>? registerCustomAppServices = default,
            Action? onRequest = null,
            bool useNetwork = false
        )
        {
            var localtest = new FakeLocaltest(onRequest);
            HttpMessageHandler handler = useNetwork ? new NetworkHandler(onRequest) : localtest;

            var mockHttpClientFactory = new Mock<IHttpClientFactory>();
            mockHttpClientFactory
                .Setup(f => f.CreateClient(It.IsAny<string>()))
                .Returns(() => new HttpClient(handler, disposeHandler: false));

            var app = AppBuilder.Build(registerCustomAppServices: services =>
            {
                services.AddSingleton(localtest);

                var fakeTimeProvider = new FakeTimeProvider(new DateTimeOffset(2024, 1, 1, 10, 0, 0, TimeSpan.Zero));
                services.AddSingleton<TimeProvider>(fakeTimeProvider);
                services.AddSingleton(fakeTimeProvider);

                services.AddSingleton(mockHttpClientFactory.Object);

                registerCustomAppServices?.Invoke(services);
            });

            return new Fixture(app, handler);
        }

        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            Handler.Dispose();
        }
    }

    /// <summary>Sends requests over the network, and runs <paramref name="onRequest"/> for each.</summary>
    private sealed class NetworkHandler(Action? onRequest) : DelegatingHandler(new SocketsHttpHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            onRequest?.Invoke();
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>
    /// Answers the localtest version endpoint the way a test sets it up, and counts the requests to it.
    /// </summary>
    private sealed class FakeLocaltest(Action? onRequest) : HttpMessageHandler
    {
        private int _versionRequests;

        private Func<CancellationToken, Task<HttpResponseMessage>> _versionResponse = _ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        public int VersionRequests => _versionRequests;

        public void RespondWith(HttpStatusCode status, string? body = null) =>
            _versionResponse = _ =>
                Task.FromResult(
                    new HttpResponseMessage(status)
                    {
                        Content = body is null ? null : new StringContent(body, Encoding.UTF8, "text/plain"),
                    }
                );

        /// <summary>Answers only by failing when the request is cancelled, like a localtest that hangs.</summary>
        public void NeverRespond() =>
            _versionResponse = async cancellationToken =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                throw new UnreachableException();
            };

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            onRequest?.Invoke();
            if (request.Method != HttpMethod.Get || request.RequestUri?.AbsolutePath != Fixture.ApiPath)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            Interlocked.Increment(ref _versionRequests);
            return await _versionResponse(cancellationToken);
        }
    }

    // The version that the LocaltestValidation service expects to see from the API.
    private static readonly int _okExpectedVersion = 6;

    // Old version that the LocaltestValidation service will complain about.
    private static readonly int _oldExpectedVersion = 0;

    [Fact]
    public async Task Test_Init()
    {
        await using var fixture = Fixture.Create();

        var service = fixture.Validator;

        Assert.NotNull(service);
    }

    [Fact]
    public async Task Test_Recent_Version()
    {
        await using var fixture = Fixture.Create();

        var expectedVersion = _okExpectedVersion;

        fixture.Localtest.RespondWith(HttpStatusCode.OK, $"{expectedVersion}");

        var service = fixture.Validator;
        var lifetime = fixture.App.Services.GetRequiredService<IHostApplicationLifetime>();
        await service.StartAsync(lifetime.ApplicationStopping);

        var result = await service.Results.FirstAsync();
        Assert.NotNull(result);
        var ok = Assert.IsType<VersionResult.Ok>(result);
        Assert.Equal(expectedVersion, ok.Version);

        Assert.Equal(1, fixture.Localtest.VersionRequests);

        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task Test_Old_Version()
    {
        await using var fixture = Fixture.Create();

        var expectedVersion = _oldExpectedVersion;

        fixture.Localtest.RespondWith(HttpStatusCode.OK, $"{expectedVersion}");

        var service = fixture.Validator;
        var lifetime = fixture.App.Services.GetRequiredService<IHostApplicationLifetime>();
        await service.StartAsync(lifetime.ApplicationStopping);

        var result = await service.Results.FirstAsync();
        Assert.NotNull(result);
        var ok = Assert.IsType<VersionResult.Ok>(result);
        Assert.Equal(expectedVersion, ok.Version);

        Assert.Equal(1, fixture.Localtest.VersionRequests);

        Assert.True(lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task Test_Api_Not_Found()
    {
        await using var fixture = Fixture.Create();

        fixture.Localtest.RespondWith(HttpStatusCode.NotFound);

        var service = fixture.Validator;
        var lifetime = fixture.App.Services.GetRequiredService<IHostApplicationLifetime>();
        await service.StartAsync(lifetime.ApplicationStopping);

        var result = await service.Results.FirstAsync();
        Assert.NotNull(result);
        Assert.IsType<VersionResult.ApiNotFound>(result);

        Assert.Equal(1, fixture.Localtest.VersionRequests);

        Assert.True(lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task Test_Invalid_Version()
    {
        await using var fixture = Fixture.Create();

        fixture.Localtest.RespondWith(HttpStatusCode.OK, "blah");

        var service = fixture.Validator;
        var lifetime = fixture.App.Services.GetRequiredService<IHostApplicationLifetime>();
        await service.StartAsync(lifetime.ApplicationStopping);

        var result = await service.Results.FirstAsync();
        Assert.NotNull(result);
        Assert.IsType<VersionResult.InvalidVersionResponse>(result);

        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task Test_Timeout()
    {
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = Fixture.Create(onRequest: () => requestStarted.TrySetResult());

        var delay = TimeSpan.FromSeconds(6);

        fixture.Localtest.NeverRespond();

        var service = fixture.Validator;
        var lifetime = fixture.App.Services.GetRequiredService<IHostApplicationLifetime>();
        await service.StartAsync(lifetime.ApplicationStopping);
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.TimeProvider.Advance(delay);

        var result = await service.Results.FirstAsync();
        Assert.NotNull(result);
        Assert.IsType<VersionResult.Timeout>(result);

        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task Test_App_Shutdown()
    {
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = Fixture.Create(onRequest: () => requestStarted.TrySetResult());

        var delay = TimeSpan.FromSeconds(6);

        fixture.Localtest.NeverRespond();

        var service = fixture.Validator;
        var lifetime = fixture.App.Services.GetRequiredService<IHostApplicationLifetime>();
        await service.StartAsync(lifetime.ApplicationStopping);
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.TimeProvider.Advance(delay.Subtract(TimeSpan.FromSeconds(4)));
        lifetime.StopApplication();

        var result = await service.Results.FirstAsync();
        Assert.NotNull(result);
        Assert.IsType<VersionResult.AppShuttingDown>(result);

        Assert.True(lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task Test_Dns_Failure()
    {
        await using var fixture = Fixture.Create(
            registerCustomAppServices: services =>
                services.PostConfigure<PlatformSettings>(settings =>
                    settings.ApiStorageEndpoint = ReplaceHost(
                        settings.ApiStorageEndpoint,
                        "provoke-dns-fail.local.not-altinn-at-all.cloud"
                    )
                ),
            useNetwork: true
        );

        var service = fixture.Validator;
        var lifetime = fixture.App.Services.GetRequiredService<IHostApplicationLifetime>();
        await service.StartAsync(lifetime.ApplicationStopping);

        var result = await service.Results.FirstAsync();
        Assert.NotNull(result);
        var notAvailable = Assert.IsType<VersionResult.ApiNotAvailable>(result);
        Assert.Equal(HttpRequestError.NameResolutionError, notAvailable.Error);

        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task Test_Unhandled_Status()
    {
        await using var fixture = Fixture.Create();

        fixture.Localtest.RespondWith(HttpStatusCode.Created);

        var service = fixture.Validator;
        var lifetime = fixture.App.Services.GetRequiredService<IHostApplicationLifetime>();
        await service.StartAsync(lifetime.ApplicationStopping);

        var result = await service.Results.FirstAsync();
        Assert.NotNull(result);
        var status = Assert.IsType<VersionResult.UnhandledStatusCode>(result);
        Assert.Equal(HttpStatusCode.Created, status.StatusCode);

        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task Test_Unhandled_Error()
    {
        var errorMessage = "Unhandled error";
        await using var fixture = Fixture.Create(onRequest: () =>
        {
            throw new Exception(errorMessage);
        });

        fixture.Localtest.RespondWith(HttpStatusCode.OK, $"1");

        var service = fixture.Validator;
        var lifetime = fixture.App.Services.GetRequiredService<IHostApplicationLifetime>();
        await service.StartAsync(lifetime.ApplicationStopping);

        var result = await service.Results.FirstAsync();
        Assert.NotNull(result);
        var error = Assert.IsType<VersionResult.UnknownError>(result);
        Assert.Equal(errorMessage, error.Exception.Message);

        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
    }

    [Fact]
    public async Task Test_Unhandled_Error_But_Continue_To_Try()
    {
        var errorMessage = "Unhandled error";
        var failCount = 0;
        var expectedVersion = _okExpectedVersion;
        await using var fixture = Fixture.Create(onRequest: () =>
        {
            if (failCount++ < 3)
                throw new Exception(errorMessage);
        });

        fixture.Localtest.RespondWith(HttpStatusCode.OK, $"{expectedVersion}");

        var service = fixture.Validator;
        var lifetime = fixture.App.Services.GetRequiredService<IHostApplicationLifetime>();
        await service.StartAsync(lifetime.ApplicationStopping);

        List<VersionResult> results = [];
        await foreach (var result in service.Results)
        {
            fixture.TimeProvider.Advance(TimeSpan.FromSeconds(5));
            results.Add(result);
        }

        Assert.Equal(4, results.Count);
        Assert.All(
            results.Take(3),
            result =>
            {
                Assert.NotNull(result);
                var error = Assert.IsType<VersionResult.UnknownError>(result);
                Assert.Equal(errorMessage, error.Exception.Message);

                Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
            }
        );

        var ok = Assert.IsType<VersionResult.Ok>(results.Last());
        Assert.Equal(expectedVersion, ok.Version);
        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
    }

    private static string ReplaceHost(string original, string newHostName)
    {
        var builder = new UriBuilder(original);
        builder.Host = newHostName;
        return builder.Uri.ToString();
    }
}
