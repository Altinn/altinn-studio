using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Models.Process;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TestApp.Shared;

namespace Altinn.App.Integration.Tests.Scenarios.GatewayRouting;

/// <summary>What the app's own gateway code was given, and what it read, on one evaluation.</summary>
public sealed record GatewayCall(
    string GatewayId,
    string[] OfferedFlows,
    string? Action,
    string? DataTypeId,
    string CurrentTask,
    decimal Quantity,
    string ChosenFlow
);

internal sealed class GatewayProbe : IEndpointConfigurator
{
    private readonly object _gate = new();
    private readonly List<GatewayCall> _calls = [];

    public void ConfigureEndpoints(WebApplication app)
    {
        app.MapPost(
            "/test/gateway-routing/reset",
            () =>
            {
                lock (_gate)
                    _calls.Clear();
                return Results.Ok();
            }
        );
        app.MapGet(
            "/test/gateway-routing/calls",
            () =>
            {
                lock (_gate)
                    return Results.Ok(_calls.ToArray());
            }
        );
    }

    public void Record(GatewayCall call)
    {
        lock (_gate)
            _calls.Add(call);
    }
}

/// <summary>
/// Routes a review to the large-order task from 10 items up. It reads the quantity through the data accessor the
/// process engine hands it, so a quantity patched just before process/next must already be visible here.
/// </summary>
internal sealed class ReviewSizeGateway(GatewayProbe probe) : IProcessExclusiveGateway
{
    public const decimal LargeOrderQuantity = 10;

    public string GatewayId => "Gateway_Review";

    public async Task<List<SequenceFlow>> Filter(
        List<SequenceFlow> outgoingFlows,
        Instance instance,
        IInstanceDataAccessor dataAccessor,
        ProcessGatewayInformation processGatewayInformation
    )
    {
        DataElement modelElement = instance.Data.Single(dataElement => dataElement.DataType == "model");
        var formData = await dataAccessor.GetFormDataWrapper(modelElement);
        decimal quantity = Convert.ToDecimal(formData.Get("quantity"));

        string chosenFlow = quantity >= LargeOrderQuantity ? "Flow_ReviewHigh" : "Flow_ReviewLow";
        probe.Record(
            new GatewayCall(
                GatewayId,
                outgoingFlows.Select(flow => flow.Id).ToArray(),
                processGatewayInformation.Action,
                processGatewayInformation.DataTypeId,
                instance.Process.CurrentTask.ElementId,
                quantity,
                chosenFlow
            )
        );
        return outgoingFlows.Where(flow => flow.Id == chosenFlow).ToList();
    }
}

public static class ServiceRegistration
{
    public static void RegisterServices(IServiceCollection services)
    {
        services.AddSingleton<GatewayProbe>();
        services.AddSingleton<IEndpointConfigurator>(sp => sp.GetRequiredService<GatewayProbe>());
        services.AddTransient<IProcessExclusiveGateway, ReviewSizeGateway>();
    }
}
