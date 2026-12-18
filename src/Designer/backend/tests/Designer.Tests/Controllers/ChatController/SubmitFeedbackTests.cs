using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Repository.ORMImplementation.Models;
using Altinn.Studio.Designer.Services.Interfaces.Assistant;
using Designer.Tests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Designer.Tests.Controllers.ChatController;

public class SubmitFeedbackTests : ChatControllerTestsBase<SubmitFeedbackTests>
{
    private readonly string _traceId = $"trace-{Guid.NewGuid()}";
    private string FeedbackUrl => $"designer/api/{Org}/{App}/chat/feedback/{_traceId}";

    private readonly Mock<IAssistantServiceClient> _assistantClientMock = new();

    public SubmitFeedbackTests(WebApplicationFactory<Program> factory, DesignerDbFixture designerDbFixture)
        : base(factory, designerDbFixture) { }

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        base.ConfigureTestServices(services);
        services.AddSingleton(_assistantClientMock.Object);
    }

    [Fact]
    public async Task SubmitFeedback_WithValidThumbsUp_ForwardsToAgentAndReturnsNoContent()
    {
        await SeedAssistantMessageAsync();

        var request = new ChatFeedbackRequest(true, null);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Put, FeedbackUrl)
        {
            Content = CreateJsonContent(request),
        };

        using var response = await HttpClient.SendAsync(httpRequest);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        _assistantClientMock.Verify(
            client => client.SendFeedback(_traceId, true, null, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task SubmitFeedback_WithThumbsDownAndComment_ForwardsCommentToAgent()
    {
        await SeedAssistantMessageAsync();

        var request = new ChatFeedbackRequest(false, "Svaret traff ikke helt.");
        using var httpRequest = new HttpRequestMessage(HttpMethod.Put, FeedbackUrl)
        {
            Content = CreateJsonContent(request),
        };

        using var response = await HttpClient.SendAsync(httpRequest);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        _assistantClientMock.Verify(
            client => client.SendFeedback(_traceId, false, "Svaret traff ikke helt.", It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task SubmitFeedback_WithTheSameVoteAgain_ForwardsToAgent()
    {
        await SeedAssistantMessageAsync(thumbsUp: true);

        var request = new ChatFeedbackRequest(true, null);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Put, FeedbackUrl)
        {
            Content = CreateJsonContent(request),
        };

        using var response = await HttpClient.SendAsync(httpRequest);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        _assistantClientMock.Verify(
            client => client.SendFeedback(_traceId, true, null, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task ClearFeedback_WithoutAStoredVote_ForwardsToAgentAndReturnsNoContent()
    {
        await SeedAssistantMessageAsync();

        using var httpRequest = new HttpRequestMessage(HttpMethod.Delete, FeedbackUrl);

        using var response = await HttpClient.SendAsync(httpRequest);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        _assistantClientMock.Verify(
            client => client.ClearFeedback(_traceId, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task SubmitFeedback_StoresTheVoteOnTheMessageWithThatTraceId()
    {
        var message = await SeedAssistantMessageAsync();

        var request = new ChatFeedbackRequest(true, null);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Put, FeedbackUrl)
        {
            Content = CreateJsonContent(request),
        };
        using var response = await HttpClient.SendAsync(httpRequest);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        DesignerDbFixture.DbContext.ChangeTracker.Clear();
        var stored = await DesignerDbFixture.DbContext.ChatMessages.FindAsync(message.Id);
        Assert.True(stored!.FeedbackThumbsUp);
    }

    [Fact]
    public async Task ClearFeedback_NullsTheStoredVote()
    {
        var message = await SeedAssistantMessageAsync(thumbsUp: false);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Delete, FeedbackUrl);
        using var response = await HttpClient.SendAsync(httpRequest);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        DesignerDbFixture.DbContext.ChangeTracker.Clear();
        var stored = await DesignerDbFixture.DbContext.ChatMessages.FindAsync(message.Id);
        Assert.Null(stored!.FeedbackThumbsUp);
    }

    [Fact]
    public async Task SubmitFeedback_OnAnotherDevelopersTrace_ReturnsNotFoundAndDoesNotForward()
    {
        await SeedAssistantMessageAsync(createdBy: OtherDeveloper);

        var request = new ChatFeedbackRequest(true, null);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Put, FeedbackUrl)
        {
            Content = CreateJsonContent(request),
        };
        using var response = await HttpClient.SendAsync(httpRequest);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        _assistantClientMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ClearFeedback_OnAnotherDevelopersTrace_ReturnsNotFoundAndDoesNotForward()
    {
        await SeedAssistantMessageAsync(createdBy: OtherDeveloper);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Delete, FeedbackUrl);
        using var response = await HttpClient.SendAsync(httpRequest);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        _assistantClientMock.VerifyNoOtherCalls();
    }

    private async Task<ChatMessageDbModel> SeedAssistantMessageAsync(
        string createdBy = Developer,
        bool? thumbsUp = null
    )
    {
        var thread = await SeedThreadAsync(createdBy: createdBy);
        var message = new ChatMessageDbModel
        {
            Id = Guid.CreateVersion7(),
            ThreadId = thread.Id,
            CreatedAt = DateTime.UtcNow,
            Role = Role.Assistant,
            Content = "Svar",
            TraceId = _traceId,
            FeedbackThumbsUp = thumbsUp,
        };
        await DesignerDbFixture.DbContext.ChatMessages.AddAsync(message);
        await DesignerDbFixture.DbContext.SaveChangesAsync();
        DesignerDbFixture.DbContext.ChangeTracker.Clear();
        return message;
    }
}
