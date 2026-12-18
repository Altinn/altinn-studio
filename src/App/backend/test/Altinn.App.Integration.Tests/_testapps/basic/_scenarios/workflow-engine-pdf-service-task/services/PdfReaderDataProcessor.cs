#nullable enable
using System;
using System.Threading.Tasks;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using TestApp.Shared;

namespace Altinn.App.Integration.Tests.Scenarios.PdfReader;

/// <summary>Logs whom the form data is read for, which a PDF render shows the data as.</summary>
internal sealed class PdfReaderDataProcessor(IAuthenticationContext authenticationContext) : IDataProcessor
{
    public Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language)
    {
        string reader = authenticationContext.Current switch
        {
            Authenticated.User user => $"User {user.UserId}",
            Authenticated.ServiceOwner serviceOwner => $"ServiceOwner {serviceOwner.Name}",
            var other => other.GetType().Name,
        };
        SnapshotLogger.LogInfo($"PdfReader: {reader}");
        return Task.CompletedTask;
    }

    public Task ProcessDataWrite(
        Instance instance,
        Guid? dataId,
        object data,
        object? previousData,
        string? language
    ) => Task.CompletedTask;
}

public static class ServiceRegistration
{
    public static void RegisterServices(IServiceCollection services) =>
        services.AddTransient<IDataProcessor, PdfReaderDataProcessor>();
}
