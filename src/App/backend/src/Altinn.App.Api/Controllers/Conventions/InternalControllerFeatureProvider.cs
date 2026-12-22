using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Altinn.App.Api.Controllers.Conventions;

/// <summary>
/// Finds the controllers of this library, which are internal, where ASP.NET Core only looks for public ones. It reads
/// the application parts like the provider of ASP.NET Core does, so an app that removes the part of this library
/// serves none of its controllers.
/// </summary>
internal sealed class InternalControllerFeatureProvider : ControllerFeatureProvider
{
    protected override bool IsController(TypeInfo typeInfo) =>
        typeInfo.Assembly == typeof(InternalControllerFeatureProvider).Assembly
        && typeInfo is { IsClass: true, IsAbstract: false }
        && typeInfo.IsAssignableTo(typeof(ControllerBase));
}
