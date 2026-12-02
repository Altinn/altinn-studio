using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Hubs.Assistant;
using Altinn.Studio.Designer.Hubs.EntityUpdate;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Assistant;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Interfaces.Assistant;
using Altinn.Studio.Designer.Telemetry;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.Studio.Designer.Services.Implementation.Assistant;

/// <summary>
/// Manages one persistent WebSocket connection per developer to the Assistant service.
/// The connection outlives individual SignalR connections so that in-flight workflows
/// continue streaming events even after a page refresh or tab switch.
/// Messages are forwarded directly to the developer's SignalR group via IHubContext.
/// <para>
/// The assistant service sends the events of a developer on one connection: the last one that registered a
/// session for the developer. It closes the developer's earlier connection, which can be on another replica.
/// The replica that has the connection saves the answers and forwards the events, and the Redis backplane
/// delivers them to tabs on other replicas. The database keeps one message for each event id, in case two
/// replicas save the same answer during the change.
/// </para>
/// </summary>
public class AssistantWebSocketService : IAssistantWebSocketService, IDisposable
{
    private const int WebSocketBufferSize = 1024 * 1024;
    private const string WebSocketPath = "/ws";
    private const string SecureWebSocketScheme = "wss";
    private const string InsecureWebSocketScheme = "ws";
    private const string SecureHttpScheme = "https";
    private const string AssistantMessageType = "assistant_message";

    // The assistant sends the change set and the branch it worked on. Designer replaces them with the paths of the
    // files that changed, which the browser and the database get.
    private const string ChangesField = "changes";
    private const string BranchField = "branch";
    private const string FilesChangedField = "filesChanged";

    // The command continues without the acknowledgement after this time.
    private static readonly TimeSpan s_registrationTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan s_connectTimeout = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions s_persistSerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly ILogger<AssistantWebSocketService> _logger;
    private readonly AssistantSettings _settings;
    private readonly IHubContext<AssistantProxyHub, IAssistantClient> _hubContext;
    private readonly IHubContext<EntityUpdatedHub, IEntityUpdateClient> _entityUpdatedHubContext;
    private readonly IServiceScopeFactory _scopeFactory;

    private readonly ConcurrentDictionary<string, DeveloperConnection> _connections = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _connectLocks = new();

    public AssistantWebSocketService(
        ILogger<AssistantWebSocketService> logger,
        IOptions<AssistantSettings> settings,
        IHubContext<AssistantProxyHub, IAssistantClient> hubContext,
        IHubContext<EntityUpdatedHub, IEntityUpdateClient> entityUpdatedHubContext,
        IServiceScopeFactory scopeFactory
    )
    {
        _logger = logger;
        _settings = settings.Value;
        _hubContext = hubContext;
        _entityUpdatedHubContext = entityUpdatedHubContext;
        _scopeFactory = scopeFactory;
    }

    public async Task RegisterSessionAsync(string sessionId, string developer, CancellationToken cancellationToken)
    {
        // The assistant service closes the connection when it restarts, or when another replica registers a
        // session for the developer. A frame sent just before this replica sees the close gets no answer, so the
        // second attempt uses a new connection.
        for (int attempt = 1; ; attempt++)
        {
            DeveloperConnection connection = await GetOrConnectAsync(developer, cancellationToken);
            if (await TrySendSessionFrame(connection, sessionId, developer, cancellationToken))
            {
                _logger.LogInformation(
                    "Registered session {SessionId} for developer {Developer}",
                    sessionId,
                    developer
                );
                return;
            }

            if (connection.IsAlive || attempt == 2)
            {
                _logger.LogWarning(
                    "The assistant service did not confirm session {SessionId} for developer {Developer}",
                    sessionId,
                    developer
                );
                return;
            }
        }
    }

    /// <summary>
    /// Sends a session frame and waits for the assistant service to confirm it. The assistant service starts to
    /// send events on a new connection when it has read the frame, so without the wait, the event of a command
    /// sent right after the frame could come before that.
    /// </summary>
    private async Task<bool> TrySendSessionFrame(
        DeveloperConnection connection,
        string sessionId,
        string developer,
        CancellationToken cancellationToken
    )
    {
        var frame = JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                type = "session",
                session_id = sessionId,
                developer,
            }
        );
        Task registered = connection.ExpectRegistration(sessionId);
        try
        {
            await connection.Send(frame, cancellationToken);
            await registered.WaitAsync(s_registrationTimeout, cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            connection.ForgetRegistration(sessionId);
            throw;
        }
        catch (Exception ex)
            when (ex is TimeoutException
                || (
                    !connection.IsAlive
                    && ex
                        is OperationCanceledException
                            or WebSocketException
                            or InvalidOperationException
                            or ObjectDisposedException
                )
            )
        {
            connection.ForgetRegistration(sessionId);
            return false;
        }
    }

    private async Task<DeveloperConnection> GetOrConnectAsync(string developer, CancellationToken cancellationToken)
    {
        if (_connections.TryGetValue(developer, out var existing) && existing.IsAlive)
        {
            _logger.LogInformation("Reusing existing agents WebSocket for developer {Developer}", developer);
            return existing;
        }

        var sem = _connectLocks.GetOrAdd(developer, _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync(cancellationToken);
        try
        {
            if (_connections.TryGetValue(developer, out var existing2) && existing2.IsAlive)
            {
                _logger.LogInformation(
                    "Reusing existing agents WebSocket for developer {Developer} (after lock)",
                    developer
                );
                return existing2;
            }

            var wsUri = BuildWebSocketUri(_settings.AgentUrl);
            var webSocket = new ClientWebSocket();
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(s_connectTimeout);
            try
            {
                await webSocket.ConnectAsync(wsUri, connectCts.Token);
            }
            catch (Exception ex)
            {
                webSocket.Dispose();
                if (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"The assistant service did not accept the WebSocket in {s_connectTimeout.TotalSeconds} seconds.",
                        ex
                    );
                }

                throw;
            }

            _logger.LogInformation("Opened new agents WebSocket for developer {Developer}", developer);

            var connection = new DeveloperConnection(developer, webSocket);
            _connections[developer] = connection;

            // The listener runs for as long as the agent's WebSocket is open, so it starts without the caller's
            // trace. Each message it forwards is a root span of its own.
            _ = Task.Run(() =>
            {
                Activity.Current = null;
                return ListenForMessagesAsync(developer, connection);
            });

            return connection;
        }
        finally
        {
            sem.Release();
        }
    }

    public async Task CloseConnectionAsync(string developer)
    {
        if (_connections.TryRemove(developer, out var connection))
        {
            await CloseWebSocketAsync(connection);
        }
    }

    public bool IsConnected(string developer) =>
        _connections.TryGetValue(developer, out var connection) && connection.IsAlive;

    private async Task ListenForMessagesAsync(string developer, DeveloperConnection connection)
    {
        var buffer = new byte[WebSocketBufferSize];
        var webSocket = connection.WebSocket;
        var cancellationToken = connection.CancellationToken;

        _logger.LogInformation("Started listening for agents messages for developer {Developer}", developer);

        try
        {
            while (webSocket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                using var messageStream = new MemoryStream();
                WebSocketReceiveResult result;

                do
                {
                    result = await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        _logger.LogInformation(
                            "Agents WebSocket closed by remote for developer {Developer}",
                            developer
                        );
                        RemoveConnection(developer, connection);
                        await CloseWebSocketAsync(connection);
                        return;
                    }

                    messageStream.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    continue;
                }

                var json = Encoding.UTF8.GetString(messageStream.GetBuffer(), 0, (int)messageStream.Length);

                if (IsInternalHandshakeMessage(json, out string? registeredSessionId))
                {
                    if (registeredSessionId is not null)
                    {
                        connection.CompleteRegistration(registeredSessionId);
                    }

                    continue;
                }

                _logger.LogInformation(
                    "Received agents message for developer {Developer} ({Length} chars)",
                    developer,
                    json.Length
                );

                using Activity? span = ServiceTelemetry.Source.StartActivity(
                    $"{nameof(AssistantWebSocketService)}.ForwardMessage",
                    ActivityKind.Consumer
                );
                span.SetEndUser(developer);
                try
                {
                    JsonNode? messageNode = JsonNode.Parse(json);
                    if (messageNode is null)
                    {
                        continue;
                    }

                    await TryApplyChangeSet(developer, messageNode);
                    await TryPersistAssistantMessageAsync(developer, messageNode);

                    var message = JsonSerializer.SerializeToElement(messageNode);
                    await _hubContext.Clients.Group(developer).ReceiveAgentMessage(message);
                }
                catch (Exception ex)
                {
                    span?.SetTag(ServiceTelemetry.Attributes.ErrorType, ex.GetType().FullName);
                    span?.SetStatus(ActivityStatusCode.Error);
                    _logger.LogError(
                        ex,
                        "Failed to forward agents message of {MessageLength} characters to group {Developer}",
                        json.Length,
                        developer
                    );
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Agents WebSocket listener cancelled for developer {Developer}", developer);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Agents WebSocket listener error for developer {Developer}", developer);
            RemoveConnection(developer, connection);
            await CloseWebSocketAsync(connection);
        }
    }

    /// <summary>
    /// Removes the developer's connection entry only if it still refers to
    /// <paramref name="connection"/>. A reconnect may already have replaced the entry,
    /// and blindly removing by key would orphan the replacement while its listener keeps
    /// running — every agent event would then be delivered (and persisted) twice.
    /// </summary>
    private void RemoveConnection(string developer, DeveloperConnection connection)
    {
        _connections.TryRemove(new KeyValuePair<string, DeveloperConnection>(developer, connection));
    }

    /// <summary>
    /// Writes the change set of an assistant answer into the developer's working copy of the thread's app. Then it
    /// replaces the change set in the event with the files that changed, so the browser and the database get only
    /// the paths. If Designer writes nothing, the answer ends with a sentence that says why. Any replica can do
    /// this, and a second apply of the same answer finds the files already changed.
    /// </summary>
    internal async Task TryApplyChangeSet(string developer, JsonNode message)
    {
        if (
            message["type"]?.GetValue<string>() != AssistantMessageType
            || message["data"] is not JsonObject data
            || data[ChangesField] is not JsonNode changesNode
        )
        {
            return;
        }

        data.Remove(ChangesField);
        string? branch = ReadOptional(data, BranchField, AsString);
        data.Remove(BranchField);
        data[FilesChangedField] = new JsonArray();
        string? notice;
        try
        {
            List<AssistantFileChange> changes = changesNode.Deserialize<List<AssistantFileChange>>() ?? [];
            notice = await ApplyChangeSet(developer, message, branch, changes);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply the changes of an assistant message for {Developer}", developer);
            notice = "Jeg fikk ikke lagt inn endringene i appen. Prøv igjen om litt.";
        }

        if (notice is not null)
        {
            data["content"] = $"{ReadOptional(data, "content", AsString)}\n\n{notice}".TrimStart();
        }
    }

    /// <summary>
    /// Applies the changes to the app of the message's thread. If Designer writes them, the message lists the files.
    /// </summary>
    /// <returns>The sentence that says why Designer wrote nothing, or null.</returns>
    private async Task<string?> ApplyChangeSet(
        string developer,
        JsonNode message,
        string? branch,
        List<AssistantFileChange> changes
    )
    {
        if (changes.Count == 0 || !Guid.TryParse(message["session_id"]?.GetValue<string>(), out Guid threadId))
        {
            return null;
        }

        using var scope = _scopeFactory.CreateScope();
        var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
        ChatThreadEntity? thread = await chatService.GetDeveloperThread(threadId, developer);
        if (thread is null)
        {
            return null;
        }

        var workingCopy = scope.ServiceProvider.GetRequiredService<IAssistantWorkingCopy>();
        AssistantChangeSetOutcome outcome = await workingCopy.Apply(
            AltinnRepoEditingContext.FromOrgRepoDeveloper(thread.Org, thread.App, developer),
            branch,
            changes
        );
        if (outcome is AssistantChangeSetOutcome.Applied)
        {
            message["data"]![FilesChangedField] = new JsonArray([
                .. changes.Select(change => JsonValue.Create(change.Path)),
            ]);
            await NotifyAppTabs(developer, thread);
        }

        return outcome switch
        {
            AssistantChangeSetOutcome.BranchChanged =>
                "Jeg la ikke inn endringene i appen, fordi du byttet gren mens jeg jobbet.",
            AssistantChangeSetOutcome.Conflict conflict =>
                $"Jeg la ikke inn endringene i appen, fordi du endret {NorwegianList(conflict.Files)} "
                    + "mens jeg jobbet. Be meg om endringene igjen hvis du fortsatt vil ha dem.",
            _ => null,
        };
    }

    /// <summary>
    /// Tells each tab of the developer that has the app open to read the app again, so the editors and the count
    /// of changes to share show the assistant's changes.
    /// </summary>
    private async Task NotifyAppTabs(string developer, ChatThreadEntity thread)
    {
        try
        {
            await _entityUpdatedHubContext
                .Clients.Group(developer)
                .EntityUpdated(new EntityUpdated(EntityConstants.AppFiles, thread.Org, thread.App));
        }
        catch (Exception ex)
        {
            // The changes are in the working copy, so the answer must not say otherwise.
            _logger.LogError(ex, "Failed to tell the tabs of {Developer} that the app changed", developer);
        }
    }

    private static string NorwegianList(IReadOnlyList<string> paths)
    {
        string[] items = [.. paths.Select(path => $"`{path}`")];
        return items.Length < 2 ? string.Concat(items) : $"{string.Join(", ", items[..^1])} og {items[^1]}";
    }

    /// <summary>
    /// Saves an assistant answer in the developer's thread and adds the id of the saved message to the
    /// event. The save needs only the thread id and the developer, so any replica can save the answer.
    /// If the save fails, this method logs the error, and the listener forwards the event without the id.
    /// </summary>
    internal async Task TryPersistAssistantMessageAsync(string developer, JsonNode message)
    {
        try
        {
            if (message["type"]?.GetValue<string>() != AssistantMessageType)
            {
                return;
            }

            string? sessionId = message["session_id"]?.GetValue<string>();
            if (sessionId is null || !Guid.TryParse(sessionId, out Guid threadId))
            {
                return;
            }

            if (message["data"] is not JsonObject data)
            {
                return;
            }

            // The answer is in the first of these fields that is set.
            string? content =
                ReadOptional(data, "response", AsString)
                ?? ReadOptional(data, "message", AsString)
                ?? ReadOptional(data, "content", AsString);
            if (string.IsNullOrWhiteSpace(content))
            {
                return;
            }

            List<string>? filesChanged = ReadOptional(
                data,
                FilesChangedField,
                node => node.Deserialize<List<string>>()
            );
            List<ChatSourceEntity>? sources = ReadOptional(
                data,
                "sources",
                node => node.Deserialize<List<ChatSourceEntity>>(s_persistSerializerOptions)
            );
            string? traceId = ReadOptional(data, "traceId", AsString);
            bool? attachmentInstructionFlagged = ReadOptional<bool?>(
                data,
                "attachmentInstructionFlagged",
                node => node.GetValue<bool>()
            );
            // The assistant service stamps an event id on each answer, so each replica saves it under the same id.
            string? eventId = ReadOptional(data, "eventId", AsString);

            var request = new CreateChatMessageRequest(
                Role.Assistant,
                content,
                AllowAppChanges: null,
                AttachmentFileNames: null,
                FilesChanged: filesChanged,
                Sources: sources,
                AttachmentInstructionFlagged: attachmentInstructionFlagged,
                TraceId: traceId,
                EventId: eventId
            );

            using var scope = _scopeFactory.CreateScope();
            var chatService = scope.ServiceProvider.GetRequiredService<IChatService>();
            ChatMessageEntity? created = await chatService.CreateMessageInDeveloperThreadAsync(
                threadId,
                developer,
                request
            );
            if (created is null)
            {
                _logger.LogWarning(
                    "Did not save the assistant message for session {SessionId}: {Developer} has no thread with this id",
                    sessionId,
                    developer
                );
                return;
            }

            // A browser tab that still runs an older version of Designer saves its own copy of the answer
            // when the event has no persistedMessageId.
            data["persistedMessageId"] = created.Id.ToString();
            _logger.LogInformation(
                "Persisted assistant message {MessageId} for session {SessionId}",
                created.Id,
                sessionId
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save the assistant message; forwarding it without the message id");
        }
    }

    private static string? AsString(JsonNode node) => node.GetValue<string>();

    /// <summary>
    /// Reads a field that the save can do without. A value of an unexpected type costs that field, not the answer.
    /// </summary>
    private T? ReadOptional<T>(JsonObject data, string field, Func<JsonNode, T?> read)
    {
        try
        {
            JsonNode? node = data[field];
            return node is null ? default : read(node);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            _logger.LogWarning(
                ex,
                "Ignored the field {Field} of an assistant message, because its value has an unexpected type",
                field
            );
            return default;
        }
    }

    private static bool IsInternalHandshakeMessage(string json, out string? registeredSessionId)
    {
        registeredSessionId = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("type", out var typeEl))
            {
                return false;
            }

            var type = typeEl.GetString();
            if (
                type == "session"
                && doc.RootElement.TryGetProperty("status", out var statusEl)
                && statusEl.ValueKind == JsonValueKind.String
                && statusEl.GetString() == "registered"
                && doc.RootElement.TryGetProperty("session_id", out var sessionIdEl)
                && sessionIdEl.ValueKind == JsonValueKind.String
            )
            {
                registeredSessionId = sessionIdEl.GetString();
            }

            return type is "connection" or "session";
        }
        catch
        {
            return false;
        }
    }

    private Uri BuildWebSocketUri(string agentUrl)
    {
        var httpUri = new Uri(agentUrl);
        var scheme = httpUri.Scheme == SecureHttpScheme ? SecureWebSocketScheme : InsecureWebSocketScheme;
        return new Uri($"{scheme}://{httpUri.Host}:{httpUri.Port}{WebSocketPath}");
    }

    private async Task CloseWebSocketAsync(DeveloperConnection connection)
    {
        try
        {
            connection.Cancel();
            connection.AbandonRegistrations();

            if (connection.WebSocket.State == WebSocketState.Open)
            {
                await connection.WebSocket.CloseAsync(
                    WebSocketCloseStatus.NormalClosure,
                    "Connection closed",
                    CancellationToken.None
                );
            }

            connection.WebSocket.Dispose();
            _logger.LogInformation("Closed agents WebSocket for developer {Developer}", connection.Developer);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error closing agents WebSocket for developer {Developer}", connection.Developer);
        }
    }

    public void Dispose()
    {
        foreach (var connection in _connections.Values)
        {
            try
            {
                connection.Cancel();
                connection.WebSocket.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Error disposing agents WebSocket for developer {Developer}",
                    connection.Developer
                );
            }
        }

        _connections.Clear();
    }

    private sealed class DeveloperConnection
    {
        private readonly CancellationTokenSource _cts = new();

        // A WebSocket allows one send at a time, and commands for the developer can come at the same time.
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _pendingRegistrations = new();

        public DeveloperConnection(string developer, ClientWebSocket webSocket)
        {
            Developer = developer;
            WebSocket = webSocket;
        }

        public string Developer { get; }
        public ClientWebSocket WebSocket { get; }
        public CancellationToken CancellationToken => _cts.Token;

        public bool IsAlive => WebSocket.State == WebSocketState.Open;

        public void Cancel() => _cts.Cancel();

        // Only the wait for the lock can be cancelled. A cancelled send aborts the WebSocket, which carries the
        // events of all the developer's sessions.
        public async Task Send(byte[] frame, CancellationToken cancellationToken)
        {
            await _sendLock.WaitAsync(cancellationToken);
            try
            {
                await WebSocket.SendAsync(frame, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public Task ExpectRegistration(string sessionId) =>
            _pendingRegistrations
                .GetOrAdd(sessionId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                .Task;

        public void CompleteRegistration(string sessionId)
        {
            if (_pendingRegistrations.TryRemove(sessionId, out TaskCompletionSource? registration))
            {
                registration.TrySetResult();
            }
        }

        public void ForgetRegistration(string sessionId) => _pendingRegistrations.TryRemove(sessionId, out _);

        public void AbandonRegistrations()
        {
            foreach (string sessionId in _pendingRegistrations.Keys)
            {
                if (_pendingRegistrations.TryRemove(sessionId, out TaskCompletionSource? registration))
                {
                    registration.TrySetCanceled();
                }
            }
        }
    }
}
