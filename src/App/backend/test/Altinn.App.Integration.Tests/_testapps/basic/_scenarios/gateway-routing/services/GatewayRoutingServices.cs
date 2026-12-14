using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Models.Process;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Integration.Tests.Scenarios.GatewayRouting;

/// <summary>
/// Routes a review to the large-order task from 10 items up. It reads the quantity through the data accessor the
/// process engine hands it, so a quantity patched just before process/next must already be visible here.
/// </summary>
internal sealed class ReviewSizeGateway : IProcessExclusiveGateway
{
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
        string chosenFlow = quantity >= 10 ? "Flow_ReviewHigh" : "Flow_ReviewLow";
        return outgoingFlows.Where(flow => flow.Id == chosenFlow).ToList();
    }
}

public static class ServiceRegistration
{
    public static void RegisterServices(IServiceCollection services) =>
        services.AddTransient<IProcessExclusiveGateway, ReviewSizeGateway>();
}
