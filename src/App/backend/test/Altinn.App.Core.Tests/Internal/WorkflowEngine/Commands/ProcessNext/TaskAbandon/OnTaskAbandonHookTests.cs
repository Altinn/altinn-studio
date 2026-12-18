using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskAbandon;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine.Commands.ProcessNext.TaskAbandon;

public class OnTaskAbandonHookTests
{
    private static UnitOfWorkCommandContext CreateContext(Instance instance)
    {
        var mutatorMock = new Mock<IInstanceDataMutator>();
        mutatorMock.Setup(x => x.Instance).Returns(instance);

        return new UnitOfWorkCommandContext
        {
            StateCarry = new(),
            AppId = new AppIdentifier("ttd", "test-app"),
            InstanceId = new InstanceIdentifier(1337, Guid.NewGuid()),
            InstanceDataMutator = mutatorMock.Object,
            CancellationToken = new CancellationToken(canceled: true),
            Actor = new Actor { UserId = 1337 },
            Payload = new AppCallbackPayload
            {
                CommandKey = OnTaskAbandonHook.Key,
                State = "{}",
                WorkflowId = Guid.NewGuid(),
                StepId = Guid.NewGuid(),
                ExecutionReferenceTime = new DateTimeOffset(2025, 3, 14, 9, 26, 53, TimeSpan.Zero),
            },
        };
    }

    private static Instance CreateInstance(string taskId = "Task_1")
    {
        return new Instance
        {
            Org = "ttd",
            AppId = "ttd/test-app",
            Process = new ProcessState { CurrentTask = new ProcessElementInfo { ElementId = taskId } },
        };
    }

    private static OnTaskAbandonHook CreateCommand(params IOnTaskAbandoningHandler[] handlers)
    {
        var services = new ServiceCollection();
        services.AddSingleton<AppImplementationFactory>();
        foreach (var handler in handlers)
        {
            services.AddSingleton(handler);
        }
        var sp = services.BuildServiceProvider();
        return new OnTaskAbandonHook(sp);
    }

    [Fact]
    public async Task Execute_WithNoHandlers_ReturnsSuccess()
    {
        // Arrange
        var command = CreateCommand();
        var context = CreateContext(CreateInstance());

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
    }

    [Fact]
    public async Task Execute_WithMatchingHandler_ReturnsSuccess()
    {
        // Arrange
        var handler = new Mock<IOnTaskAbandoningHandler>();
        handler.Setup(x => x.ShouldRunForTask("Task_1")).Returns(true);
        handler.Setup(x => x.Execute(It.IsAny<OnTaskAbandoningContext>())).ReturnsAsync(HandlerResult.Success());
        var command = CreateCommand(handler.Object);
        var context = CreateContext(CreateInstance());

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        handler.Verify(
            x =>
                x.Execute(
                    It.Is<OnTaskAbandoningContext>(c =>
                        c.InstanceDataMutator == context.InstanceDataMutator
                        && c.CancellationToken.Equals(context.CancellationToken)
                        && c.WorkflowId == context.Payload.WorkflowId
                        && c.StepId == context.Payload.StepId
                    )
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task Execute_WithMultipleMatchingHandlers_RunsThemInRegistrationOrder()
    {
        // Arrange
        var executed = new List<(Mock<IOnTaskAbandoningHandler> Handler, OnTaskAbandoningContext Context)>();
        Mock<IOnTaskAbandoningHandler>[] handlers = [new(), new(), new()];
        foreach (var handler in handlers)
        {
            handler
                .Setup(x => x.Execute(It.IsAny<OnTaskAbandoningContext>()))
                .Callback((OnTaskAbandoningContext c) => executed.Add((handler, c)))
                .ReturnsAsync(HandlerResult.Success());
        }
        handlers[0].Setup(x => x.ShouldRunForTask("Task_1")).Returns(true);
        handlers[2].Setup(x => x.ShouldRunForTask("Task_1")).Returns(true);
        var command = CreateCommand(handlers[0].Object, handlers[1].Object, handlers[2].Object);
        var context = CreateContext(CreateInstance());

        // Act
        var result = await command.Execute(context);

        // Assert
        Assert.IsType<SuccessfulWorkflowEngineCommandResult>(result);
        Assert.Equal([handlers[0], handlers[2]], executed.Select(e => e.Handler));
        Assert.All(
            executed,
            e =>
            {
                Assert.Same(context.InstanceDataMutator, e.Context.InstanceDataMutator);
                Assert.Equal(context.Payload.StepId, e.Context.StepId);
            }
        );
    }

    [Fact]
    public async Task Execute_WhenAHandlerFails_NamesItInTheFailureAndDoesNotRunTheHandlersAfterIt()
    {
        // Arrange
        var passing = new Mock<IOnTaskAbandoningHandler>();
        passing.Setup(x => x.ShouldRunForTask("Task_1")).Returns(true);
        passing.Setup(x => x.Execute(It.IsAny<OnTaskAbandoningContext>())).ReturnsAsync(HandlerResult.Success());
        var next = new Mock<IOnTaskAbandoningHandler>();
        next.Setup(x => x.ShouldRunForTask("Task_1")).Returns(true);
        var command = CreateCommand(passing.Object, new FailingHandler(), next.Object);
        var context = CreateContext(CreateInstance());

        // Act
        var result = await command.Execute(context);

        // Assert
        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.Equal("FailingHandler: Second failed", failed.ErrorMessage);
        next.Verify(x => x.Execute(It.IsAny<OnTaskAbandoningContext>()), Times.Never);
    }

    [Fact]
    public async Task Execute_WhenHandlerReturnsPermanentFailure_NamesTheHandlerAndDoesNotRetry()
    {
        // Arrange
        var handler = new Mock<IOnTaskAbandoningHandler>();
        handler.Setup(x => x.ShouldRunForTask("Task_1")).Returns(true);
        handler
            .Setup(x => x.Execute(It.IsAny<OnTaskAbandoningContext>()))
            .ReturnsAsync(HandlerResult.FailedPermanent("Hook failed"));
        var command = CreateCommand(handler.Object);
        var context = CreateContext(CreateInstance());

        // Act
        var result = await command.Execute(context);

        // Assert
        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.Equal($"{handler.Object.GetType().Name}: Hook failed", failed.ErrorMessage);
        Assert.True(failed.NonRetryable);
    }

    [Fact]
    public async Task Execute_WhenHandlerReturnsRetryableFailure_NamesTheHandlerAndAllowsRetry()
    {
        // Arrange
        var handler = new Mock<IOnTaskAbandoningHandler>();
        handler.Setup(x => x.ShouldRunForTask("Task_1")).Returns(true);
        handler
            .Setup(x => x.Execute(It.IsAny<OnTaskAbandoningContext>()))
            .ReturnsAsync(HandlerResult.FailedRetryable("Transient error"));
        var command = CreateCommand(handler.Object);
        var context = CreateContext(CreateInstance());

        // Act
        var result = await command.Execute(context);

        // Assert
        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.Equal($"{handler.Object.GetType().Name}: Transient error", failed.ErrorMessage);
        Assert.False(failed.NonRetryable);
    }

    [Fact]
    public async Task Execute_WhenHandlerThrows_NamesTheHandlerAndPreservesTheException()
    {
        // Arrange
        var exception = new InvalidOperationException("Handler exploded");
        var handler = new Mock<IOnTaskAbandoningHandler>();
        handler.Setup(x => x.ShouldRunForTask("Task_1")).Returns(true);
        handler.Setup(x => x.Execute(It.IsAny<OnTaskAbandoningContext>())).ThrowsAsync(exception);
        var command = CreateCommand(handler.Object);
        var context = CreateContext(CreateInstance());

        // Act
        var result = await command.Execute(context);

        // Assert
        var failed = Assert.IsType<FailedWorkflowEngineCommandResult>(result);
        Assert.Equal($"{handler.Object.GetType().Name}: Handler exploded", failed.ErrorMessage);
        Assert.Equal(nameof(InvalidOperationException), failed.ExceptionType);
        Assert.Same(exception, failed.Exception);
        Assert.False(failed.NonRetryable);
    }

    private sealed class FailingHandler : IOnTaskAbandoningHandler
    {
        public bool ShouldRunForTask(string taskId) => true;

        public Task<HandlerResult> Execute(OnTaskAbandoningContext context) =>
            Task.FromResult(HandlerResult.FailedPermanent("Second failed"));
    }
}
