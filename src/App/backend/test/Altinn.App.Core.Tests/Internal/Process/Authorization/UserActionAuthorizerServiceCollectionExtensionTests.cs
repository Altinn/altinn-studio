#nullable disable
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Process.Authorization;
using Altinn.App.Core.Tests.Internal.Process.Action.TestData;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Core.Tests.Internal.Process.Action;

public class UserActionAuthorizerServiceCollectionExtensionTests
{
    [Fact]
    public void AddTransientUserActionAuthorizerForActionInTask_adds_IUserActinAuthorizerProvider_with_task_and_action_set()
    {
        // Arrange
        string taskId = "Task_1";
        string action = "Action_1";
        IServiceCollection services = new ServiceCollection();
        services.AddAppImplementationFactory();

        // Act
        Assert.False(services.IsAdded(typeof(IUserActionAuthorizerProvider)));
        services.AddTransientUserActionAuthorizerForActionInTask<UserActionAuthorizerStub>(taskId, action);

        // Assert
        Assert.True(services.IsAdded(typeof(IUserActionAuthorizerProvider)));
        Assert.True(services.IsAdded(typeof(UserActionAuthorizerStub)));
        var sp = services.BuildStrictServiceProvider();
        var provider = sp.GetService<IUserActionAuthorizerProvider>();
        Assert.NotNull(provider);
        Assert.Equal(taskId, provider.TaskId);
        Assert.Equal(action, provider.Action);
        Assert.IsType<UserActionAuthorizerStub>(provider.Authorizer);
    }

    [Fact]
    public void AddTransientUserActionAuthorizerForActionInTask_adds_only_one_UserActionAuthorizerStub_if_used_multiple_times()
    {
        // Arrange
        string taskId = "Task_1";
        string action = "Action_1";
        string taskId2 = "Task_2";
        IServiceCollection services = new ServiceCollection();
        services.AddAppImplementationFactory();

        // Act
        Assert.False(services.IsAdded(typeof(IUserActionAuthorizerProvider)));
        services.AddUserActionAuthorizerForActionInTask<UserActionAuthorizerStub>(
            taskId,
            action,
            ServiceLifetime.Singleton
        );
        services.AddUserActionAuthorizerForActionInTask<UserActionAuthorizerStub>(
            taskId2,
            action,
            ServiceLifetime.Singleton
        );

        // Assert
        Assert.True(services.IsAdded(typeof(IUserActionAuthorizerProvider)));
        Assert.True(services.IsAdded(typeof(UserActionAuthorizerStub)));
        using var sp = services.BuildStrictServiceProvider();
        var authorizer = sp.GetServices<UserActionAuthorizerStub>();
        Assert.NotNull(authorizer);
        Assert.Single(authorizer);
        var provider = sp.GetServices<IUserActionAuthorizerProvider>();
        Assert.NotNull(provider);
        Assert.Equal(2, provider.Count());
        Assert.Single(provider, p => p.TaskId == taskId && p.Action == action && p.Authorizer == authorizer.First());
        Assert.Single(provider, p => p.TaskId == taskId2 && p.Action == action && p.Authorizer == authorizer.First());
    }

    [Fact]
    public void AddTransientUserActionAuthorizerForActionInAllTasks_adds_IUserActinAuthorizerProvider_with_action_set()
    {
        // Arrange
        string action = "Action_1";
        IServiceCollection services = new ServiceCollection();
        services.AddAppImplementationFactory();

        // Act
        Assert.False(services.IsAdded(typeof(IUserActionAuthorizerProvider)));
        services.AddTransientUserActionAuthorizerForActionInAllTasks<UserActionAuthorizerStub>(action);

        // Assert
        Assert.True(services.IsAdded(typeof(IUserActionAuthorizerProvider)));
        Assert.True(services.IsAdded(typeof(UserActionAuthorizerStub)));
        var sp = services.BuildStrictServiceProvider();
        var provider = sp.GetService<IUserActionAuthorizerProvider>();
        Assert.NotNull(provider);
        Assert.Null(provider.TaskId);
        Assert.Equal(action, provider.Action);
        Assert.IsType<UserActionAuthorizerStub>(provider.Authorizer);
    }

    [Fact]
    public void AddTransientUserActionAuthorizerForAllActionsInTask_adds_IUserActinAuthorizerProvider_with_task_set()
    {
        // Arrange
        string taskId = "Task_1";
        IServiceCollection services = new ServiceCollection();
        services.AddAppImplementationFactory();

        // Act
        Assert.False(services.IsAdded(typeof(IUserActionAuthorizerProvider)));
        services.AddTransientUserActionAuthorizerForAllActionsInTask<UserActionAuthorizerStub>(taskId);

        // Assert
        Assert.True(services.IsAdded(typeof(IUserActionAuthorizerProvider)));
        Assert.True(services.IsAdded(typeof(UserActionAuthorizerStub)));
        var sp = services.BuildStrictServiceProvider();
        var provider = sp.GetService<IUserActionAuthorizerProvider>();
        Assert.NotNull(provider);
        Assert.Equal(taskId, provider.TaskId);
        Assert.Null(provider.Action);
        Assert.IsType<UserActionAuthorizerStub>(provider.Authorizer);
    }

    [Fact]
    public void AddTransientUserActionAuthorizerForAllActionsInAllTasks_adds_IUserActinAuthorizerProvider_without_task_and_action_set()
    {
        // Arrange
        IServiceCollection services = new ServiceCollection();
        services.AddAppImplementationFactory();

        // Act
        Assert.False(services.IsAdded(typeof(IUserActionAuthorizerProvider)));
        services.AddTransientUserActionAuthorizerForAllActionsInAllTasks<UserActionAuthorizerStub>();

        // Assert
        Assert.True(services.IsAdded(typeof(IUserActionAuthorizerProvider)));
        Assert.True(services.IsAdded(typeof(UserActionAuthorizerStub)));
        var sp = services.BuildStrictServiceProvider();
        var provider = sp.GetService<IUserActionAuthorizerProvider>();
        Assert.NotNull(provider);
        Assert.Null(provider.TaskId);
        Assert.Null(provider.Action);
        Assert.IsType<UserActionAuthorizerStub>(provider.Authorizer);
    }
}
