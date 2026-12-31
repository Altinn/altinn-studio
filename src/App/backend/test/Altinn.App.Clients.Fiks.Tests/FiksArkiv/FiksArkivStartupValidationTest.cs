using System.Runtime.CompilerServices;
using Altinn.App.Clients.Fiks.FiksArkiv;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Models;
using Altinn.App.Tests.Common.Mocks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Moq;

namespace Altinn.App.Clients.Fiks.Tests.FiksArkiv;

public class FiksArkivStartupValidationTest
{
    [Fact]
    public async Task StartupValidation_FiksArkivEnabledWithoutAFiksArkivTask_LogsWarning()
    {
        var logger = new FakeLogger<ProcessTaskConfigurationValidationService>();

        Exception? exception = await StartupValidation(logger, _ => { });

        Assert.Null(exception);
        FakeLogRecord warning = Assert.Single(
            logger.Collector.GetSnapshot(),
            record => record.Level == LogLevel.Warning
        );
        Assert.StartsWith("Service task type 'fiksArkiv' is registered", warning.Message);
    }

    [Fact]
    public async Task StartupValidation_AppTaskWithTheFiksArkivType_Fails()
    {
        Exception? exception = await StartupValidation(
            NullLogger<ProcessTaskConfigurationValidationService>.Instance,
            s => s.AddSingleton<IServiceTask, AppFiksArkivTask>()
        );

        Assert.Contains(
            $"{typeof(AppFiksArkivTask).FullName} has task type 'fiksArkiv', which belongs to the built-in "
                + $"{nameof(FiksArkivServiceTask)}.",
            Assert.IsType<ApplicationConfigException>(exception).Message
        );
    }

    private sealed class AppFiksArkivTask : IServiceTask
    {
        public string Type => "fiksArkiv";

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>
            pipeline.Stage(_ => Task.FromResult(ServiceTaskResult.Completed()));
    }

    /// <summary>
    /// Runs the startup validation for an app with Fiks Arkiv enabled, an empty process and the given registrations.
    /// </summary>
    private static async Task<Exception?> StartupValidation(
        ILogger<ProcessTaskConfigurationValidationService> logger,
        Action<IServiceCollection> register
    )
    {
        var services = new ServiceCollection();
        var reader = new Mock<IProcessReader>();
        reader.Setup(r => r.GetProcessTasks()).Returns([]);
        reader.Setup(r => r.GetExclusiveGateways()).Returns([]);
        services.AddSingleton(reader.Object);
        var metadata = new FakeAppFiles();
        metadata.SetApplicationMetadata(new ApplicationMetadata("ttd/app"));
        services.AddSingleton<IAppFiles>(metadata);
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(e => e.EnvironmentName).Returns("tt02");
        services.AddSingleton(environment.Object);
        // AddFiksArkiv() registers this; its dependencies are irrelevant to startup validation.
        services.AddSingleton<IServiceTask>(
            (FiksArkivServiceTask)RuntimeHelpers.GetUninitializedObject(typeof(FiksArkivServiceTask))
        );
        register(services);
        await using ServiceProvider provider = services.BuildServiceProvider();
        var service = new ProcessTaskConfigurationValidationService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            services,
            logger
        );

        return await Record.ExceptionAsync(() => service.StartAsync(CancellationToken.None));
    }
}
