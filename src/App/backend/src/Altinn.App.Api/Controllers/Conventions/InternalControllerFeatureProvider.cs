using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Altinn.App.Api.Controllers.Conventions;

/// <summary>
/// Finds the controllers of this library, which are internal, where ASP.NET Core only looks for public ones. It reads
/// the application parts like the provider of ASP.NET Core does, so an app that removes the part of this library
/// serves none of its controllers.
/// </summary>
/// <remarks>
/// It is not a <see cref="ControllerFeatureProvider"/>, so an app that replaces that one by its type keeps this.
/// </remarks>
internal sealed class InternalControllerFeatureProvider : IApplicationFeatureProvider<ControllerFeature>
{
    public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
    {
        var controllers = parts
            .OfType<IApplicationPartTypeProvider>()
            .SelectMany(part => part.Types)
            .Where(IsLibraryController);
        foreach (var controller in controllers)
        {
            if (!feature.Controllers.Contains(controller))
                feature.Controllers.Add(controller);
        }
    }

    private static bool IsLibraryController(TypeInfo type) =>
        type.Assembly == typeof(InternalControllerFeatureProvider).Assembly
        && type is { IsClass: true, IsAbstract: false }
        && type.IsAssignableTo(typeof(ControllerBase));
}
