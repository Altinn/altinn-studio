using System.Reflection;
using Altinn.App.Api.Controllers;
using Altinn.App.Api.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Api.Tests.Controllers.Conventions;

public class InternalControllerFeatureProviderTests
{
    private static readonly Assembly _library = typeof(InstancesController).Assembly;

    [Fact]
    public void EveryControllerOfTheLibraryIsServedOnce()
    {
        var expected = _library
            .GetTypes()
            .Where(type => type.Name.EndsWith("Controller", StringComparison.Ordinal))
            .Order(TypeNames)
            .ToList();

        var served = Served(Parts()).Where(type => type.Assembly == _library).Order(TypeNames);

        Assert.NotEmpty(expected);
        Assert.All(expected, type => Assert.True(type.IsAssignableTo(typeof(ControllerBase))));
        Assert.Equal(expected, served);
    }

    [Fact]
    public void AnAppThatRemovesTheLibraryPartServesNoneOfItsControllers()
    {
        var parts = Parts();
        var library = parts.ApplicationParts.OfType<AssemblyPart>().Where(part => part.Assembly == _library).ToList();
        library.ForEach(part => parts.ApplicationParts.Remove(part));

        Assert.NotEmpty(library);
        Assert.DoesNotContain(Served(parts), type => type.Assembly == _library);
    }

    [Fact]
    public void AnAppCanLeaveOutAControllerInAProviderOfItsOwn()
    {
        var parts = Parts();
        parts.FeatureProviders.Add(new WithoutHomeController());

        var served = Served(parts).ToList();

        Assert.DoesNotContain(typeof(HomeController), served);
        Assert.Contains(typeof(InstancesController), served);
    }

    private static readonly Comparer<Type> TypeNames = Comparer<Type>.Create(
        (one, other) => string.CompareOrdinal(one.FullName, other.FullName)
    );

    private static ApplicationPartManager Parts()
    {
        var services = new ServiceCollection();
        services.AddAltinnAppControllersWithViews();
        return services
            .Select(service =>
                service.ServiceType == typeof(ApplicationPartManager) ? service.ImplementationInstance : null
            )
            .OfType<ApplicationPartManager>()
            .Single();
    }

    private static IEnumerable<Type> Served(ApplicationPartManager parts)
    {
        var feature = new ControllerFeature();
        parts.PopulateFeature(feature);
        return feature.Controllers.Select(controller => controller.AsType());
    }

    // The library's controllers are internal, so an app matches one by its name.
    private sealed class WithoutHomeController : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            foreach (
                var controller in feature
                    .Controllers.Where(type => type.FullName == "Altinn.App.Api.Controllers.HomeController")
                    .ToList()
            )
                feature.Controllers.Remove(controller);
        }
    }
}
