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
using KS.Fiks.IO.Crypto.Asic;
using KS.Fiks.IO.Crypto.Configuration;
using KS.Fiks.IO.Send.Client;
using KS.Fiks.IO.Send.Client.Catalog;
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
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly FiksIOMaskinportenClient _maskinporten;

    // Generating and loading the signing key costs far more CPU than signing with it, so all sends share them.
    private static readonly Lazy<X509Certificate2> _certificate = new(GenerateAsiceCertificate);
    private static readonly Lazy<AsicEncrypter> _encryptor = new(() =>
        new AsicEncrypter(
            new AsiceBuilderFactory(),
            new EncryptionServiceFactory(),
            AsicSigningCertificateHolderFactory.Create(new AsiceSigningConfiguration(AsiceCertificate))
        )
    );
    private readonly TimeProvider _timeProvider;
    private readonly AsyncLocal<ListenerScope?> _listener = new();
    private readonly SemaphoreSlim _delivery = new(1, 1);
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private volatile FiksIOAmqpWatcher? _watcher;
    private volatile bool _isDisposed;

    private sealed record ActiveClient(IExternalFiksIOClient Client, FiksIOSettings Settings);

    // Child tasks inherit the scope but can outlive the listener.
    private sealed class ListenerScope
    {
        public volatile bool Active = true;
    }

    private bool _inListener => _listener.Value?.Active == true;

    private string _defaultApiHost => _env.IsProduction() ? ApiConfiguration.ProdHost : ApiConfiguration.TestHost;
    private string _defaultAmqpHost => _env.IsProduction() ? AmqpConfiguration.ProdHost : AmqpConfiguration.TestHost;

    internal static X509Certificate2 AsiceCertificate => _certificate.Value;

    public IFiksIOAccountSettings AccountSettings => _fiksIOSettings.CurrentValue;

    public FiksIOClient(
        IOptionsMonitor<FiksIOSettings> fiksIOSettings,
        IHostEnvironment env,
        IAppMetadata appMetadata,
        ILogger<FiksIOClient> logger,
        IFiksIOClientFactory fiksIOClientFactory,
        IHttpClientFactory httpClientFactory,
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
        _httpClientFactory = httpClientFactory;
        _maskinporten = new FiksIOMaskinportenClient(maskinporten);
        _telemetry = telemetry;
        _timeProvider = timeProvider ?? TimeProvider.System;

        if (fiksIOSettings.CurrentValue is null)
            throw new FiksIOConfigurationException("Fiks IO has not been configured");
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
            ObjectDisposedException.ThrowIf(_isDisposed && !_inListener, this);
            var settings = _fiksIOSettings.CurrentValue;
            var api = GetApiConfiguration(settings);
            var integration = new IntegrasjonConfiguration(settings.IntegrationId, settings.IntegrationPassword);
            var configuration = new FiksIOSenderConfiguration(
                scheme: api.Scheme,
                host: api.Host,
                port: api.Port,
                integrasjonConfiguration: integration
            );
            using var http = _httpClientFactory.CreateClient(nameof(FiksIOSender));
            var sender = new FiksIOSender(configuration, _maskinporten, http);
            var catalog = new CatalogHandler(
                new KatalogConfiguration(host: api.Host),
                integration,
                _maskinporten,
                http
            );
            var sent = await sender.Send(
                request.ToMeldingRequest(settings.AccountId).ToApiModel(),
                await CreatePackage(request, catalog),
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

    // FiksIOSender can encrypt too, but loads the signing key again for every sender.
    private static async Task<Stream?> CreatePackage(FiksIOMessageRequest request, CatalogHandler catalog)
    {
        var payload = request.ToPayload();
        if (payload.Count == 0)
            return null;

        var recipientKey = await catalog.GetPublicKey(request.Recipient);
        Stream package = _encryptor.Value.Encrypt(recipientKey, payload);
        package.Position = 0;
        return package;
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

            if (!alreadySubscribed)
                await ReplaceClient();
        }
        catch
        {
            _messageReceivedHandler = null;
            throw;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task<bool> IsHealthy() =>
        _watcher is { NeedsReconnect: false }
        && _active is { } active
        && active.Settings == _fiksIOSettings.CurrentValue
        && await active.Client.IsOpenAsync();

    public Task Reconnect()
    {
        ThrowIfInListener();
        return Reconnect(onlyIfUnhealthy: false);
    }

    // Replacing or disposing the connection waits for the running listener to finish.
    private void ThrowIfInListener()
    {
        if (_inListener)
            throw new InvalidOperationException("Cannot change the Fiks IO subscription from its own listener.");
    }

    internal async Task Reconnect(bool onlyIfUnhealthy)
    {
        await _lifecycle.WaitAsync();
        try
        {
            // A manual reconnect may have restored the subscription since the monitor checked it.
            if (!onlyIfUnhealthy || !await IsHealthy())
                await ReplaceClient();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private ApiConfiguration GetApiConfiguration(FiksIOSettings settings) =>
        new(Uri.UriSchemeHttps, GetUri(settings.ApiHost)?.Host ?? _defaultApiHost, 443);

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
            asiceSigningConfiguration: new AsiceSigningConfiguration(AsiceCertificate),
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
        var watcher = new FiksIOAmqpWatcher(_logger);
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
                await replacement.NewSubscriptionAsync(args =>
                {
                    // RabbitMQ queues shutdown callbacks behind this callback. KS has copied the body,
                    // so we can release the dispatcher and serialize handlers ourselves.
                    _ = MessageReceivedHandler(replacement, args, watcher);
                    return Task.CompletedTask;
                });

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
                !ReferenceEquals(client, _active?.Client)
                || deliveryLost.IsCancellationRequested
                || _messageReceivedHandler is not { } handler
            )
                return;

            var message = new FiksIOReceivedMessage(eventArgs, () => watcher.SettlementFailed(deliveryLost))
            {
                DeliveryLost = deliveryLost,
                ClientRetiring = watcher.Retiring,
            };
            var scope = new ListenerScope();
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
                scope.Active = false;
            }

            if (!message.Responder.SettlementAttempted)
                await RequeueAfterListenerFailure(message.Responder, watcher, deliveryLost);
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
        }
        finally
        {
            _lifecycle.Release();
        }
    }
}
