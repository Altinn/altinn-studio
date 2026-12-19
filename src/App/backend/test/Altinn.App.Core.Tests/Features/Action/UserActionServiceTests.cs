using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Action;
using Altinn.App.Core.Models.UserAction;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Core.Tests.Features.Action;

public class UserActionServiceTests
{
    private sealed record Fixture(IServiceProvider ServiceProvider) : IDisposable
    {
        public UserActionService Factory => ServiceProvider.GetRequiredService<UserActionService>();

        public static Fixture Create(IEnumerable<IUserAction> actions)
        {
            var services = new ServiceCollection();
            services.AddAppImplementationFactory();

            services.AddTransient<UserActionService>();

            foreach (var action in actions)
                services.AddTransient(_ => action);

            return new Fixture(services.BuildStrictServiceProvider());
        }

        public void Dispose() => (ServiceProvider as IDisposable)?.Dispose();
    }

    [Fact]
    public void GetActionHandlerOrDefault_should_return_DummyActionHandler_for_id_dummy()
    {
        using var fixture = Fixture.Create([new DummyUserAction()]);

        var factory = fixture.Factory;
        IUserAction? userAction = factory.GetActionHandler("dummy");

        Assert.NotNull(userAction);
        Assert.IsType<DummyUserAction>(userAction);
        Assert.Equal("dummy", userAction!.Id);
    }

    [Fact]
    public void GetActionHandlerOrDefault_should_return_first_DummyActionHandler_for_id_dummy_if_multiple()
    {
        using var fixture = Fixture.Create([new DummyUserAction(), new DummyUserAction2()]);

        var factory = fixture.Factory;
        IUserAction? userAction = factory.GetActionHandler("dummy");

        Assert.NotNull(userAction);
        Assert.IsType<DummyUserAction>(userAction);
        Assert.Equal("dummy", userAction!.Id);
    }

    [Fact]
    public void GetActionHandlerOrDefault_should_return_null_if_id_not_found_and_default_not_set()
    {
        using var fixture = Fixture.Create([new DummyUserAction()]);

        var factory = fixture.Factory;
        IUserAction? userAction = factory.GetActionHandler("nonexisting");

        Assert.Null(userAction);
    }

    [Fact]
    public void GetActionHandlerOrDefault_should_return_null_if_id_is_null_and_default_not_set()
    {
        using var fixture = Fixture.Create([new DummyUserAction()]);

        var factory = fixture.Factory;
        IUserAction? userAction = factory.GetActionHandler(null);

        Assert.Null(userAction);
    }

    internal class DummyUserAction : IUserAction
    {
        public string Id => "dummy";

        public Task<UserActionResult> HandleAction(UserActionContext context)
        {
            return Task.FromResult(UserActionResult.SuccessResult());
        }
    }

    internal class DummyUserAction2 : IUserAction
    {
        public string Id => "dummy";

        public Task<UserActionResult> HandleAction(UserActionContext context)
        {
            return Task.FromResult(
                UserActionResult.SuccessResult(new List<ClientAction>() { ClientAction.NextPage() })
            );
        }
    }
}
