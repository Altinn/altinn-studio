using System.Security.Claims;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Microsoft.AspNetCore.Http;

namespace Altinn.App.Core.Tests.Internal.Auth;

public class RequestTokenTests
{
    private const string CookieName = "AltinnStudioRuntime";

    private static DefaultHttpContext Request(string? cookie = null, string? bearer = null)
    {
        var context = new DefaultHttpContext();
        if (cookie is not null)
            context.Request.Headers.Cookie = $"{CookieName}={cookie}";
        if (bearer is not null)
            context.Request.Headers.Authorization = $"Bearer {bearer}";
        return context;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Caller_IsTheValidatedToken(bool isLocaltest)
    {
        DefaultHttpContext context = Request(cookie: "cookie-token", bearer: "bearer-token");
        RequestToken.SetValidated(context, "bearer-token");

        Assert.Equal("bearer-token", RequestToken.Caller(context, CookieName, isLocaltest));
    }

    [Fact]
    public void Caller_WithoutAValidatedToken_IsEmpty()
    {
        DefaultHttpContext context = Request(cookie: "cookie-token", bearer: "bearer-token");

        Assert.Equal("", RequestToken.Caller(context, CookieName, isLocaltest: false));
    }

    [Fact]
    public void Caller_InLocaltestWithoutAValidatedToken_ReadsTheRequest()
    {
        DefaultHttpContext context = Request(cookie: "cookie-token", bearer: "bearer-token");

        Assert.Equal("cookie-token", RequestToken.Caller(context, CookieName, isLocaltest: true));
    }

    [Fact]
    public void Caller_OfAWorkflowCallback_ReadsTheRequest()
    {
        DefaultHttpContext context = Request(bearer: "callback-token");
        context.User = new ClaimsPrincipal(new ClaimsIdentity([], WorkflowCallbackAuthentication.Scheme));

        Assert.Equal("callback-token", RequestToken.Caller(context, CookieName, isLocaltest: false));
    }
}
