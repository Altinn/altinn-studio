using System;
using System.Linq;
using System.Net;
using Altinn.Studio.DataModeling.Converter.Csharp;
using Altinn.Studio.DataModeling.Converter.Xml;
using Altinn.Studio.DataModeling.Generation;
using Altinn.Studio.DataModeling.Json.Keywords;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Altinn.Studio.Designer.Filters.DataModeling;

public class DataModelingExceptionFilterAttribute : HandledExceptionFilterAttribute
{
    protected override void HandleException(ExceptionContext context)
    {
        if (context.ActionDescriptor is not ControllerActionDescriptor)
        {
            return;
        }

        DataModelingError? error = DataModelingError.From(context.Exception);
        if (error is null)
        {
            return;
        }

        (HttpStatusCode problemStatus, HttpStatusCode responseStatus) = StatusCodes(context.Exception);
        context.Result = new ObjectResult(
            ProblemDetailsUtils.GenerateProblemDetails(
                context.Exception,
                error.Code,
                problemStatus,
                error.Details?.ToList()
            )
        )
        {
            StatusCode = (int)responseStatus,
        };
    }

    // An invalid XSD has 400 in its problem details but 422 as the response status. Clients may rely on both.
    private static (HttpStatusCode Problem, HttpStatusCode Response) StatusCodes(Exception exception) =>
        exception switch
        {
            CsharpCompilationException or InvalidJsonSchemaException => (
                HttpStatusCode.BadRequest,
                HttpStatusCode.BadRequest
            ),
            InvalidXmlException => (HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity),
            _ => (HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity),
        };
}
