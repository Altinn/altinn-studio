using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Altinn.App.Clients.Fiks.Exceptions;
using Altinn.App.Clients.Fiks.FiksIO.Models;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Maskinporten;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using KS.Fiks.IO.Client.Configuration;
using KS.Fiks.IO.Client.Models;
using KS.Fiks.IO.Crypto.Configuration;
using KS.Fiks.IO.Send.Client;
using KS.Fiks.IO.Send.Client.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using IExternalFiksIOClient = KS.Fiks.IO.Client.IFiksIOClient;

namespace Altinn.App.Clients.Fiks.FiksIO;

internal sealed class FiksIOClient : IFiksIOClient
{
    private readonly IOptionsMonitor<FiksIOSettings> _fiksIOSettings;
    private readonly IAppMetadata _appMetadata;
    private readonly IHostEnvironment _env;
    private readonly ILogger<FiksIOClient> _logger;
    private volatile ActiveClient? _active;
    private readonly Telemetry? _telemetry;
    private readonly IFiksIOClientFactory _fiksIOClientFactory;
    private volatile Func<FiksIOReceivedMessage, Task>? _messageReceivedHandler;
    private readonly IHttpMessageHandlerFactory _handlers;
    private readonly FiksIOMaskinportenClient _maskinporten;
    private readonly Lazy<X509Certificate2> _certificate = new(GenerateAsiceCertificate);
    private readonly TimeProvider _timeProvider;
    private readonly AsyncLocal<ListenerScope?> _listener = new();
    private readonly SemaphoreSlim _delivery = new(1, 1);
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private volatile FiksIOAmqpWatcher? _watcher;
    private volatile bool _isDisposed;

    private sealed record ActiveClient(IExternalFiksIOClient Client, FiksIOSettings Settings);

    private IExternalFiksIOClient? _clientWithCurrentSettings =>
        _active is { } active && active.Settings == _fiksIOSettings.CurrentValue ? active.Client : null;

    // Child tasks can outlive the listener. Clear the shared reference when it returns.
    private sealed class ListenerScope(FiksIOSettings settings)
    {
        public volatile FiksIOSettings? Settings = settings;
    }

    private string _defaultApiHost => _env.IsProduction() ? ApiConfiguration.ProdHost : ApiConfiguration.TestHost;
    private string _defaultAmqpHost => _env.IsProduction() ? AmqpConfiguration.ProdHost : AmqpConfiguration.TestHost;

    public IFiksIOAccountSettings AccountSettings => _fiksIOSettings.CurrentValue;

    public FiksIOClient(
        IOptionsMonitor<FiksIOSettings> fiksIOSettings,
        IHostEnvironment env,
        IAppMetadata appMetadata,
        ILogger<FiksIOClient> logger,
        IFiksIOClientFactory fiksIOClientFactory,
        IHttpMessageHandlerFactory handlers,
        IMaskinportenClient maskinporten,
        Telemetry? telemetry = null,
        TimeProvider? timeProvider = null
    )
    {
        _fiksIOSettings = fiksIOSettings;
        _appMetadata = appMetadata;
        _env = env;
        _logger = logger;
        _fiksIOClientFactory = fiksIOClientFactory;
        _handlers = handlers;
        _maskinporten = new FiksIOMaskinportenClient(maskinporten);
        _telemetry = telemetry;
        _timeProvider = timeProvider ?? TimeProvider.System;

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
            "Sending Fiks IO message {altinn.fiks.message.type}:{altinn.fiks.message.senders_reference}",
            request.MessageType,
            request.SendersReference
        );

        // The caller owns retries and logs the failure once.
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            // A listener finishes on the account that received its message, even during a settings reload.
            var settings = _listener.Value?.Settings;
            ObjectDisposedException.ThrowIf(_isDisposed && settings is null, this);
            settings ??= _fiksIOSettings.CurrentValue;
            var api = GetApiConfiguration(settings);
            var configuration = new FiksIOSenderConfiguration(
                scheme: api.Scheme,
                host: api.Host,
                port: api.Port,
                asiceSigningConfiguration: new AsiceSigningConfiguration(_certificate.Value),
                integrasjonConfiguration: new IntegrasjonConfiguration(
                    settings.IntegrationId,
                    settings.IntegrationPassword
                )
            );
            using var http = new HttpClient(new CatalogHandler(api, _handlers.CreateHandler(nameof(FiksIOSender))));
            var sender = new FiksIOSender(configuration, _maskinporten, http);
            var sent = await sender.SendWithEncryptedData(
                request.ToMeldingRequest(settings.AccountId).ToApiModel(),
                request.ToPayload(),
                cancellationToken
            );
            var result = new FiksIOMessageResponse(SendtMelding.FromSentMessageApiModel(sent));
            _logger.LogInformation(
                "Sent Fiks IO message {altinn.fiks.message.type}:{altinn.fiks.message.senders_reference} as {messaging.message.id}",
                result.MessageType,
                result.SendersReference,
                result.MessageId
            );

            Telemetry.SetFiksMessageId(activity, result.MessageId);
            _telemetry?.RecordFiksMessageSent(errorType: null);

            return result;
        }
        catch (Exception e)
        {
            _telemetry?.RecordFiksMessageSent(Telemetry.Fiks.ErrorType(e));
            activity?.Errored(e);
            throw;
        }
    }

    public async Task OnMessageReceived(Func<FiksIOReceivedMessage, Task> listener)
    {
        ThrowIfInListener();
        await _lifecycle.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            bool alreadySubscribed = _messageReceivedHandler is not null;
            _messageReceivedHandler = listener;

            if (alreadySubscribed)
                return;

            if (
                _watcher is not { } watcher
                || _clientWithCurrentSettings is not { } client
                || !await client.IsOpenAsync()
            )
                await ReplaceClient();
            else
                await SubscribeToEvents(watcher);
        }
        catch
        {
            _messageReceivedHandler = null;
            _watcher?.Dispose();
            _watcher = null;
            throw;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task<bool> IsHealthy()
    {
        // Let recovery finish before the health monitor decides whether to reconnect.
        var watcher = _watcher;
        if (watcher?.Recovery is { } recovery)
            return !recovery.IsCompleted;

        return watcher is not null && _clientWithCurrentSettings is { } client && await client.IsOpenAsync();
    }

    public Task Reconnect()
    {
        ThrowIfInListener();
        return Reconnect(onlyIfUnhealthy: false);
    }

    // Replacing or disposing the connection waits for the running listener to finish.
    private void ThrowIfInListener()
    {
        if (_listener.Value?.Settings is not null)
            throw new InvalidOperationException("Cannot change the Fiks IO subscription from its own listener.");
    }

    internal async Task Reconnect(bool onlyIfUnhealthy)
    {
        await _lifecycle.WaitAsync();
        try
        {
            // Recovery may have restored the subscription since the monitor checked it.
            if (!onlyIfUnhealthy || !await IsHealthy())
                await ReplaceClient();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    // KS.Fiks.IO.Send.Client 2.4.1 copies only the host for catalog lookups, defaulting to HTTPS on port 443.
    private sealed class CatalogHandler(ApiConfiguration api, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri is { } uri)
                request.RequestUri = new UriBuilder(uri) { Scheme = api.Scheme, Port = api.Port }.Uri;

            return base.SendAsync(request, token);
        }
    }

    private ApiConfiguration GetApiConfiguration(FiksIOSettings settings)
    {
        var uri = GetUri(settings.ApiHost);
        return new ApiConfiguration(
            uri?.Scheme ?? "https",
            uri?.Host ?? _defaultApiHost,
            uri?.Port > -1 ? uri.Port : 443
        );
    }

    private async Task ReplaceClient()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        var fiksIOSettings = _fiksIOSettings.CurrentValue with { };
        var appMeta = _appMetadata.ApplicationMetadata;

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
            apiConfiguration: GetApiConfiguration(fiksIOSettings),
            asiceSigningConfiguration: new AsiceSigningConfiguration(_certificate.Value),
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
        IExternalFiksIOClient replacement;
        try
        {
            replacement = await _fiksIOClientFactory.CreateClient(fiksConfiguration, watcher);
        }
        catch
        {
            watcher.Dispose();
            throw;
        }

        var retired = _active?.Client;
        _active = new ActiveClient(replacement, fiksIOSettings);
        _watcher?.Dispose();
        try
        {
            if (retired is not null)
                await RetireClient(retired);

            if (_messageReceivedHandler is not null)
                await SubscribeToEvents(watcher);

            _watcher = watcher;
        }
        catch
        {
            // A failed subscription leaves the connection open. Keep it unhealthy so the next check retries.
            watcher.Dispose();
            _watcher = null;
            throw;
        }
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
            _logger.LogWarning(e, "Failed to dispose the previous Fiks IO client");
        }
    }

    private async Task Reinitialize(FiksIOAmqpWatcher? failed = null)
    {
        await _lifecycle.WaitAsync();
        try
        {
            bool replace = failed is null
                ? _active is not null && _clientWithCurrentSettings is null
                : failed == _watcher;
            if (!_isDisposed && replace)
                await ReplaceClient();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to initialize Fiks IO client");
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task SubscribeToEvents(FiksIOAmqpWatcher watcher)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        if (_active?.Client is { } client)
            await client.NewSubscriptionAsync(args =>
            {
                // RabbitMQ queues shutdown callbacks behind this callback. KS has copied the body,
                // so we can release the dispatcher and serialize handlers ourselves.
                _ = MessageReceivedHandler(client, args, watcher);
                return Task.CompletedTask;
            });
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
            var active = _active;
            if (
                active is null
                || client != active.Client
                || deliveryLost.IsCancellationRequested
                || _messageReceivedHandler is not { } handler
            )
                return;

            var message = new FiksIOReceivedMessage(eventArgs, RecoverFailedSettlement)
            {
                DeliveryLost = deliveryLost,
                ClientRetiring = watcher.Retiring,
            };
            var scope = new ListenerScope(active.Settings);
            _listener.Value = scope;
            try
            {
                await handler(message);
                return;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Fiks IO message listener failed.");
            }
            finally
            {
                scope.Settings = null;
            }

            if (!message.Responder.SettlementAttempted)
                await RequeueAfterListenerFailure(message.Responder, watcher, deliveryLost);

            void RecoverFailedSettlement()
            {
                // A failed ack may have reached RabbitMQ. A second answer can close the channel.
                if (!deliveryLost.IsCancellationRequested)
                    watcher.RequestRecovery();
            }
        }
        finally
        {
            _delivery.Release();
        }
    }

    private async Task RequeueAfterListenerFailure(
        FiksIOMessageResponder responder,
        FiksIOAmqpWatcher watcher,
        CancellationToken deliveryLost
    )
    {
        // With prefetch one, an unanswered delivery blocks the queue. A tight requeue loop
        // would exhaust the broker's delivery limit on a brief failure.
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(deliveryLost, watcher.Retiring);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), _timeProvider, cancellation.Token);
            if (!cancellation.IsCancellationRequested && !responder.SettlementAttempted)
                await responder.RejectWithRequeue();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to requeue a Fiks IO message after a listener failure.");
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

    internal IExternalFiksIOClient? GetUnderlyingFiksIOClient() => _active?.Client;

    public async ValueTask DisposeAsync()
    {
        ThrowIfInListener();
        await _lifecycle.WaitAsync();
        try
        {
            if (_isDisposed)
                return;

            _isDisposed = true;

            _messageReceivedHandler = null;
            _watcher?.Dispose();
            if (_active is { } active)
            {
                await WaitForDelivery();
                await active.Client.DisposeAsync();
            }
            if (_certificate.IsValueCreated)
                _certificate.Value.Dispose();
        }
        finally
        {
            _lifecycle.Release();
        }
    }
}
