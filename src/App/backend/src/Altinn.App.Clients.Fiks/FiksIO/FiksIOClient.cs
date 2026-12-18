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
using RabbitMQ.Client.Events;
using FiksResult = Altinn.App.Core.Features.Telemetry.Fiks.FiksResult;
using IExternalFiksIOClient = KS.Fiks.IO.Client.IFiksIOClient;

namespace Altinn.App.Clients.Fiks.FiksIO;

internal sealed class FiksIOClient : IFiksIOClient
{
    private readonly IOptionsMonitor<FiksIOSettings> _fiksIOSettings;
    private readonly IAppMetadata _appMetadata;
    private readonly IHostEnvironment _env;
    private readonly ILogger<FiksIOClient> _logger;
    private IExternalFiksIOClient? _fiksIoClient;
    private readonly Telemetry? _telemetry;
    private readonly IFiksIOClientFactory _fiksIOClientFactory;
    private event Func<FiksIOReceivedMessage, Task>? _messageReceivedHandler;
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
        fiksIOSettings.OnChange(InitialiseFiksIOClient_NeverThrowsWrapper);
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
            if (_fiksIoClient is null || await _fiksIoClient.IsOpenAsync().WaitAsync(cancellationToken) is false)
                _fiksIoClient = await InitializeFiksIOClient(cancellationToken);

            var externalResult = await _fiksIoClient.Send(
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
        bool alreadySubscribed = _messageReceivedHandler is not null;
        _messageReceivedHandler = listener; // Always update the handler

        if (alreadySubscribed)
            return;

        if (_fiksIoClient is null)
            await InitializeFiksIOClient();
        else
            await SubscribeToEvents();
    }

    public async Task<bool> IsHealthy()
    {
        if (_fiksIoClient is null)
            return false;

        return await _fiksIoClient.IsOpenAsync();
    }

    public Task Reconnect() => InitializeFiksIOClient();

    // The underlying KS APIs on this path take no CancellationToken, so the token abandons the wait
    // (WaitAsync) rather than cancelling the work: the operation runs on in the background, and the caller
    // — a workflow-engine step whose request-abort is the token — retries against whatever it produced.
    internal async Task<IExternalFiksIOClient> InitializeFiksIOClient(CancellationToken cancellationToken = default)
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
        var creation = _fiksIOClientFactory.CreateClient(fiksConfiguration);
        IExternalFiksIOClient replacement;
        try
        {
            replacement = await creation.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Creation goes on without the caller, and its client would hold an AMQP connection nobody uses.
            _ = DisposeWhenCreated(creation);
            throw;
        }

        var retired = _fiksIoClient;
        _fiksIoClient = replacement;

        if (retired is not null)
            await RetireClient(retired, cancellationToken);

        if (_messageReceivedHandler is not null)
            await SubscribeToEvents(cancellationToken);

        return replacement;
    }

    // The replacement is already in place by the time the incumbent is retired, so failing to dispose it leaks a
    // connection the broker will reap on its own — worth a log line, but not worth failing an initialization that
    // has otherwise succeeded and left the caller with a working client.
    private async Task RetireClient(IExternalFiksIOClient client, CancellationToken cancellationToken)
    {
        try
        {
            await client.DisposeAsync().AsTask().WaitAsync(cancellationToken);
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

    private async void InitialiseFiksIOClient_NeverThrowsWrapper(object? x = null)
    {
        try
        {
            await InitializeFiksIOClient();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to initialize Fiks IO client: {ErrorMessage}", e.Message);
        }
    }

    private async Task SubscribeToEvents(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        if (_fiksIoClient is null)
            return;

        await _fiksIoClient
            .NewSubscriptionAsync(MessageReceivedHandler, SubscriptionCancelledHandler)
            .WaitAsync(cancellationToken);
    }

    private async Task MessageReceivedHandler(MottattMeldingArgs eventArgs)
    {
        if (_messageReceivedHandler is null)
            return;

        await _messageReceivedHandler.Invoke(new FiksIOReceivedMessage(eventArgs));
    }

    private Task SubscriptionCancelledHandler(ConsumerEventArgs eventArgs)
    {
        InitialiseFiksIOClient_NeverThrowsWrapper();
        return Task.CompletedTask;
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
        if (_isDisposed)
            return;

        _isDisposed = true;

        if (_fiksIoClient is not null)
            await _fiksIoClient.DisposeAsync();
    }
}
