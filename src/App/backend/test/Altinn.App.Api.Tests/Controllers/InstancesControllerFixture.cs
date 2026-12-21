using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Altinn.App.Api.Controllers;
using Altinn.App.Api.Helpers;
using Altinn.App.Api.Helpers.Patch;
using Altinn.App.Api.Helpers.RequestHandling;
using Altinn.App.Api.Models;
using Altinn.App.Api.Tests.Mocks;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.Notifications;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.AppModel;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Events;
using Altinn.App.Core.Internal.Files;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Prefill;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Profile;
using Altinn.App.Core.Internal.Registers;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Internal.Validation;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.Common.PEP.Interfaces;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using IProcessEngine = Altinn.App.Core.Internal.Process.IProcessEngine;

namespace Altinn.App.Api.Tests.Controllers;

internal sealed record InstancesControllerFixture(IServiceProvider ServiceProvider) : IDisposable
{
    public Mock<T> Mock<T>()
        where T : class => Moq.Mock.Get(ServiceProvider.GetRequiredService<T>());

    public static async Task<(InstanceResponse Instance, string Response)> CreateInstanceSimplified(
        string org,
        string app,
        int instanceOwnerPartyId,
        HttpClient client,
        string token,
        Dictionary<string, string>? prefill = null,
        string? language = null
    )
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AuthorizationSchemes.Bearer, token);

        prefill ??= new();

        // Create instance data
        var body = $$"""
                {
                    "prefill": {{JsonSerializer.Serialize(prefill)}},
                    "instanceOwner": {
                        "partyId": "{{instanceOwnerPartyId}}"
                    }
                }
            """;
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        // Create instance
        string query = language is null ? "" : $"?language={Uri.EscapeDataString(language)}";
        using var createResponse = await client.PostAsync($"{org}/{app}/instances/create{query}", content);
        var createResponseContent = await createResponse.Content.ReadAsStringAsync();
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created, createResponseContent);

        var createResponseParsed = JsonSerializer.Deserialize<InstanceResponse>(
            createResponseContent,
            ApiTestBase.JsonSerializerOptions
        );
        Assert.NotNull(createResponseParsed);

        // Verify Data id
        var instanceId = createResponseParsed.Id;
        instanceId.Should().NotBeNullOrWhiteSpace();
        return (createResponseParsed, createResponseContent);
    }

    public void VerifyNoOtherCalls(
        bool verifyDataClient = true,
        bool verifyAppModel = true,
        bool verifyInstantiationProcessor = true,
        bool verifyPrefill = true
    )
    {
        Mock<IAltinnPartyClient>().VerifyNoOtherCalls();
        Mock<IInstanceClient>().VerifyNoOtherCalls();
        if (verifyDataClient)
            Mock<IDataClient>().VerifyNoOtherCalls();
        Mock<IAppMetadata>().VerifyNoOtherCalls();
        if (verifyAppModel)
            Mock<IAppModel>().VerifyNoOtherCalls();
        if (verifyInstantiationProcessor)
            Mock<IInstantiationProcessor>().VerifyNoOtherCalls();
        Mock<IInstantiationValidator>().VerifyNoOtherCalls();
        Mock<ICopyInstanceValidator>().VerifyNoOtherCalls();
        Mock<IPDP>().VerifyNoOtherCalls();
        Mock<IEventsClient>().VerifyNoOtherCalls();
        if (verifyPrefill)
            Mock<IPrefill>().VerifyNoOtherCalls();
        Mock<IProfileClient>().VerifyNoOtherCalls();
        Mock<IProcessEngine>().VerifyNoOtherCalls();
        Mock<INotificationService>().VerifyNoOtherCalls();
    }

    public void Dispose() => (ServiceProvider as IDisposable)?.Dispose();

    internal static InstancesControllerFixture Create(Authenticated? auth = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(NullLoggerProvider.Instance));
        services.AddOptions<AppSettings>().Configure(_ => { });
        services.AddAppImplementationFactory();

        var instanceClientMock = new Mock<IInstanceClient>(MockBehavior.Strict);
        var metadataInstanceClientMock = instanceClientMock.As<IInstanceClientWithStorageMetadata>();
        var dataClientMock = new Mock<IDataClient>(MockBehavior.Strict);
        var metadataDataClientMock = dataClientMock.As<IDataClientWithStorageMetadata>();
        var mutationClientMock = dataClientMock.As<IInstanceMutationClient>();

        services.AddSingleton(new Mock<IAltinnPartyClient>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IRegisterClient>(MockBehavior.Strict).Object);
        services.AddSingleton<IInstanceClient>(instanceClientMock.Object);
        services.AddSingleton<IInstanceClientWithStorageMetadata>(metadataInstanceClientMock.Object);
        services.AddSingleton<IDataClient>(dataClientMock.Object);
        services.AddSingleton<IDataClientWithStorageMetadata>(metadataDataClientMock.Object);
        services.AddSingleton<IInstanceMutationClient>(mutationClientMock.Object);
        services.AddSingleton(new Mock<IAppMetadata>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IAppModel>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IInstantiationProcessor>(MockBehavior.Loose).Object);
        services.AddSingleton(new Mock<IInstantiationValidator>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<ICopyInstanceValidator>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IPDP>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IEventsClient>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IPrefill>(MockBehavior.Loose).Object);
        services.AddSingleton(new Mock<IProfileClient>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IProcessEngine>(MockBehavior.Loose).Object);
        services.AddSingleton(new Mock<IOrganizationClient>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IHostEnvironment>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IValidationService>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<ITranslationService>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IDataElementAccessChecker>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IAppResources>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IProcessReader>(MockBehavior.Loose).Object);
        services.AddSingleton(new Mock<IAuthorizationService>(MockBehavior.Loose).Object);
        services.AddSingleton(new Mock<IWorkflowEngineService>(MockBehavior.Loose).Object);
        services.AddTransient<ProcessStateEnricher>();
        services.AddSingleton(new Mock<INotificationService>(MockBehavior.Strict).Object);
        services.AddSingleton(new Mock<IFileService>(MockBehavior.Loose).Object);

        var httpContextMock = new Mock<HttpContext>(MockBehavior.Strict);
        services.AddTransient(_ => httpContextMock.Object);
        // Not registered as the IHttpContextAccessor, which AppImplementationFactory would then read services from.
        services.AddSingleton(sp => new NationalIdentityNumberDisclosure(
            sp.GetRequiredService<IAuthenticationContext>(),
            new HttpContextAccessor { HttpContext = httpContextMock.Object },
            sp.GetRequiredService<IAppMetadata>()
        ));

        services.AddTransient<InternalPatchService>();
        services.AddTransient<ModelSerializationService>();
        services.AddTransient<InstanceDataUnitOfWorkInitializer>();

        Mock<IAuthenticationContext> authenticationContextMock = new();
        services.AddSingleton(authenticationContextMock.Object);
        if (auth is not null)
            authenticationContextMock.Setup(m => m.Current).Returns(auth);

        services.AddTransient(sp =>
        {
            var controller = ActivatorUtilities.CreateInstance<InstancesController>(sp);
            controller.ControllerContext = new() { HttpContext = httpContextMock.Object };
            return controller;
        });

        var serviceProvider = services.BuildStrictServiceProvider();
        return new(serviceProvider);
    }
}
