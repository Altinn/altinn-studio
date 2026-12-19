using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Altinn.App.Clients.Fiks.Exceptions;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using KS.Fiks.IO.Client.Configuration;
using KS.Fiks.IO.Client.Models;
using KS.Fiks.IO.Crypto.Configuration;
using KS.Fiks.IO.Send.Client.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FiksResult = Altinn.App.Core.Features.Telemetry.Fiks.FiksResult;
using IExternalFiksIOClient = KS.Fiks.IO.Client.IFiksIOClient;

namespace Altinn.App.Clients.Fiks.FiksIO;

internal sealed class FiksIOClient : IFiksIOClient
{
    private readonly IOptionsMonitor<FiksIOSettings> _fiksIOSettings;
    private readonly IAppMetadata _appMetadata;
    private readonly IHostEnvironment _env;
    private readonly ILogger<FiksIOClient> _logger;
    private volatile IExternalFiksIOClient? _fiksIoClient;
    private readonly Telemetry? _telemetry;
    private readonly IFiksIOClientFactory _fiksIOClientFactory;
    private volatile Func<FiksIOReceivedMessage, Task>? _messageReceivedHandler;
    private readonly SemaphoreSlim _delivery = new(1, 1);
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private volatile FiksIOAmqpWatcher? _watcher;
    private bool _isDisposed;

    private string _defaultApiHost => _env.IsProduction() ? ApiConfiguration.ProdHost : ApiConfiguration.TestHost;
    private string _defaultAmqpHost => _env.IsProduction() ? AmqpConfiguration.ProdHost : AmqpConfiguration.TestHost;

    public IFiksIOAccountSettings AccountSettings => _fiksIOSettings.CurrentValue;

    public FiksIOClient(
        IOptionsMonitor<FiksIOSettings> fiksIOSettings,
        IHostEnvironment env,
        IAppMetadata appMetadata,
        ILogger<FiksIOClient> logger,
        IFiksIOClientFactory fiksIOClientFactory,
        Telemetry? telemetry = null
    )
    {
        _fiksIOSettings = fiksIOSettings;
        _appMetadata = appMetadata;
        _env = env;
        _logger = logger;
        _fiksIOClientFactory = fiksIOClientFactory;
        _telemetry = telemetry;

        if (fiksIOSettings.CurrentValue is null)
            throw new FiksIOConfigurationException("Fiks IO has not been configured");

        // Subscribe to settings changes
        fiksIOSettings.OnChange(settings => _ = Reinitialize());
    }

    public async Task<FiksIOMessageResponse> SendMessage(
        FiksIOMessageRequest request,
        CancellationToken cancellationToken = default
    )
    {
        using Activity? activity = _telemetry?.StartSendFiksActivity(
            request.Recipient,
            request.MessageType,
            request.SendersReference,
            request.InReplyToMessage,
            request.CorrelationId
        );

        _logger.LogInformation(
            "Sending Fiks IO message {MessageType}:{ClientMessageId}",
            request.MessageType,
            request.SendersReference
        );

        // One attempt per call, bounded by the caller's token: retries belong to the caller — the workflow
        // engine's step ladder for the Fiks Arkiv task, or whatever policy a standalone consumer wraps
        // this client in.
        try
        {
            var client = _fiksIoClient;
            if (client is null || await client.IsOpenAsync().WaitAsync(cancellationToken) is false)
                client = await InitializeFiksIOClient(cancellationToken);

            var externalResult = await client.Send(
                request.ToMeldingRequest(AccountSettings.AccountId),
                request.ToPayload(),
                cancellationToken
            );
            var result = new FiksIOMessageResponse(externalResult);
            _logger.LogInformation("FiksIO message sent successfully: {MessageDetails}", result);

            activity?.AddTag(Telemetry.Labels.FiksMessageId, result.MessageId);
            _telemetry?.RecordFiksMessageSent(FiksResult.Success);

            return result;
        }
        catch (Exception e)
        {
            _logger.LogError(
                e,
                "Failed to send message {MessageType}:{ClientMessageId}: {Exception}",
                request.MessageType,
                request.SendersReference,
                e.Message
            );
            _telemetry?.RecordFiksMessageSent(FiksResult.Error);
            activity?.Errored(e);
            throw;
        }
    }

    public async Task OnMessageReceived(Func<FiksIOReceivedMessage, Task> listener)
    {
        await _lifecycle.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            bool alreadySubscribed = _messageReceivedHandler is not null;
            _messageReceivedHandler = listener; // Always update the handler

            if (alreadySubscribed)
                return;

            if (_watcher is not { } watcher || _fiksIoClient is null || !await _fiksIoClient.IsOpenAsync())
                await ReplaceClient();
            else
                await SubscribeToEvents(watcher);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task PauseSubscription()
    {
        // Reconnects only subscribe when a listener is registered. A send can open a new connection on demand
        // without consuming anything until OnMessageReceived registers the listener again. Cleared before the
        // lock, so a replacement that is waiting for a held reply does not subscribe once it gets past it.
        _messageReceivedHandler = null;
        IExternalFiksIOClient? client;
        await _lifecycle.WaitAsync();
        try
        {
            _watcher?.Retire("the subscription is pausing");
            _watcher = null;
            client = _fiksIoClient;
            _fiksIoClient = null;
        }
        finally
        {
            _lifecycle.Release();
        }

        if (client is not null)
            await RetireClient(client);
    }

    public async Task<bool> IsHealthy()
    {
        // A second reconnect would retire the subscription that cancellation recovery just restored.
        if (_watcher is { Cancelled: true } watcher && !watcher.Recovery.IsCompleted)
            return true;

        var client = _fiksIoClient;
        return client is not null && _watcher is { Cancelled: false } && await client.IsOpenAsync();
    }

    public Task Reconnect() => InitializeFiksIOClient();

    // The underlying KS APIs on this path take no CancellationToken, so the token abandons the wait
    // (WaitAsync) rather than cancelling the work: the operation runs on in the background, and the caller
    // — a workflow-engine step whose request-abort is the token — retries against whatever it produced.
    internal async Task<IExternalFiksIOClient> InitializeFiksIOClient(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            return await ReplaceClient(cancellationToken);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task<IExternalFiksIOClient> ReplaceClient(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        var fiksIOSettings = _fiksIOSettings.CurrentValue;
        var appMeta = _appMetadata.ApplicationMetadata;

        var apiHostUri = GetUri(fiksIOSettings.ApiHost);
        var amqpHostUri = GetUri(fiksIOSettings.AmqpHost);

        var fiksConfiguration = new FiksIOConfiguration(
            amqpConfiguration: new AmqpConfiguration(
                amqpHostUri?.Host ?? _defaultAmqpHost,
                amqpHostUri?.Port > -1 ? amqpHostUri.Port : 5671,
                applicationName: GetFiksAmqpApplicationName(appMeta.AppIdentifier),
                // The client hands messages over one at a time anyway. Every message fetched but not settled when
                // the connection closes counts toward Fiks's delivery limit, so fetch no more than the one in hand.
                prefetchCount: 1
            ),
            apiConfiguration: new ApiConfiguration(
                apiHostUri?.Scheme ?? "https",
                apiHostUri?.Host ?? _defaultApiHost,
                apiHostUri?.Port > -1 ? apiHostUri.Port : 443
            ),
            asiceSigningConfiguration: new AsiceSigningConfiguration(GenerateAsiceCertificate()),
            integrasjonConfiguration: new IntegrasjonConfiguration(
                fiksIOSettings.IntegrationId,
                fiksIOSettings.IntegrationPassword
            ),
            kontoConfiguration: new KontoConfiguration(fiksIOSettings.AccountId, fiksIOSettings.AccountPrivateKey)
        );

        // Build the replacement before retiring the incumbent. Creating a client opens an AMQP connection, and
        // acquires a Maskinporten token before it does, so this call fails for reasons outside the app's control —
        // an expired integration secret, a Maskinporten outage. Retiring the incumbent first would leave a disposed
        // client behind on every such failure, throwing away a connection that still works because a replacement
        // could not be built.
        var watcher = new FiksIOAmqpWatcher(_logger, Reinitialize);
        var creation = _fiksIOClientFactory.CreateClient(fiksConfiguration, watcher);
        IExternalFiksIOClient replacement;
        try
        {
            replacement = await creation.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Creation goes on without the caller, and its client would hold an AMQP connection nobody uses.
            watcher.Retire("the caller stopped waiting for the client");
            _ = DisposeWhenCreated(creation);
            throw;
        }
        catch
        {
            watcher.Retire("the client could not be created");
            throw;
        }

        var retired = _fiksIoClient;
        _fiksIoClient = replacement;
        _watcher?.Retire(_watcher.Cancelled ? "the broker cancelled the subscription" : "the client is reconnecting");
        try
        {
            if (retired is not null)
                await RetireClient(retired).WaitAsync(cancellationToken);

            if (_messageReceivedHandler is not null)
                await SubscribeToEvents(watcher, cancellationToken);

            _watcher = watcher;
        }
        catch (Exception e)
        {
            // A failed subscription leaves the connection open. Keep it unhealthy so the next check retries.
            watcher.Retire(
                e is OperationCanceledException && cancellationToken.IsCancellationRequested
                    ? "the caller stopped waiting for the client"
                    : "the subscription failed"
            );
            _watcher = null;
            throw;
        }
        return replacement;
    }

    internal async Task WaitForDelivery()
    {
        // An ack while KS is disposing can silently fail. Let the current handler finish first.
        await _delivery.WaitAsync();
        _delivery.Release();
    }

    private async Task RetireClient(IExternalFiksIOClient client)
    {
        await WaitForDelivery();
        try
        {
            await client.DisposeAsync();
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Failed to dispose the previous Fiks IO client: {ErrorMessage}", e.Message);
        }
    }

    private async Task DisposeWhenCreated(Task<IExternalFiksIOClient> creation)
    {
        try
        {
            await (await creation).DisposeAsync();
        }
        catch (Exception e)
        {
            _logger.LogWarning(
                e,
                "A Fiks IO client created after its caller gave up failed to start or to dispose: {ErrorMessage}",
                e.Message
            );
        }
    }

    private async Task Reinitialize(FiksIOAmqpWatcher? cancelled = null)
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (!_isDisposed && (cancelled is null || cancelled == _watcher))
                await ReplaceClient();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to initialize Fiks IO client: {ErrorMessage}", e.Message);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task SubscribeToEvents(FiksIOAmqpWatcher watcher, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        if (_fiksIoClient is { } client)
            await client
                .NewSubscriptionAsync(args =>
                {
                    // RabbitMQ queues shutdown callbacks behind this callback. KS has copied the body,
                    // so we can release the dispatcher and serialize handlers ourselves.
                    _ = MessageReceivedHandler(client, args, watcher);
                    return Task.CompletedTask;
                })
                .WaitAsync(cancellationToken);
    }

    private async Task MessageReceivedHandler(
        IExternalFiksIOClient client,
        MottattMeldingArgs eventArgs,
        FiksIOAmqpWatcher watcher
    )
    {
        var deliveryLost = watcher.DeliveryLost;
        await _delivery.WaitAsync();
        try
        {
            if (
                client == _fiksIoClient
                && !deliveryLost.IsCancellationRequested
                && _messageReceivedHandler is { } handler
            )
                await handler(new FiksIOReceivedMessage(eventArgs) { DeliveryLost = deliveryLost, Watcher = watcher });
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Fiks IO message listener failed.");
        }
        finally
        {
            _delivery.Release();
        }
    }

    private static string GetFiksAmqpApplicationName(AppIdentifier appIdentifier) =>
        $"altinn-studio-app-{appIdentifier.Org}-{appIdentifier.App}";

    private static Uri? GetUri(string? uriString) => !string.IsNullOrWhiteSpace(uriString) ? new Uri(uriString) : null;

    internal static X509Certificate2 GenerateAsiceCertificate()
    {
        using RSA rsa = RSA.Create(4096);

        var subject = new X500DistinguishedName($"CN={Guid.NewGuid()}");
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-5), // Don't want to get stuck on a clock issue here...
            DateTimeOffset.UtcNow.AddYears(5)
        );

        return certificate;
    }

    internal IExternalFiksIOClient? GetUnderlyingFiksIOClient() => _fiksIoClient;

    public async ValueTask DisposeAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (_isDisposed)
                return;

            _isDisposed = true;

            _messageReceivedHandler = null;
            _watcher?.Dispose();
            if (_fiksIoClient is not null)
            {
                await WaitForDelivery();
                await _fiksIoClient.DisposeAsync();
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }
}
