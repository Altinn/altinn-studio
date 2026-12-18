using System.Diagnostics;
using System.Diagnostics.Metrics;
using Altinn.App.Api.Controllers;
using Altinn.App.Api.Controllers.Attributes;
using Altinn.App.Api.Controllers.Conventions;
using Altinn.App.Api.Helpers;
using Altinn.App.Api.Helpers.Patch;
using Altinn.App.Api.Infrastructure.Authentication;
using Altinn.App.Api.Infrastructure.Filters;
using Altinn.App.Api.Infrastructure.Health;
using Altinn.App.Api.Infrastructure.Middleware;
using Altinn.App.Api.Infrastructure.RateLimiting;
using Altinn.App.Api.Infrastructure.Telemetry;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Extensions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Bootstrap;
using Altinn.App.Core.Features.Correspondence.Extensions;
using Altinn.App.Core.Features.Maskinporten.Extensions;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Runtime;
using Altinn.App.Core.Models;
using Altinn.Common.PEP.Authorization;
using Altinn.Common.PEP.Clients;
using Altinn.Studio.Common;
using Altinn.Studio.Common.Telemetry;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Swashbuckle.AspNetCore.SwaggerUI;

namespace Altinn.App.Api.Extensions;

/// <summary>
/// Class for registering required services to run an Altinn application.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Add the controllers and views used by an Altinn application
    /// </summary>
    public static void AddAltinnAppControllersWithViews(this IServiceCollection services)
    {
        // Add API controllers from Altinn.App.Api
        IMvcBuilder mvcBuilder = services.AddControllersWithViews(options =>
        {
            options.Filters.Add<InstanceStateConflictExceptionFilter>();
            options.Filters.Add<TelemetryEnrichingResultFilter>();
            options.Conventions.Add(new AltinnControllerConventions());
        });

        services.AddScopeAuthorization();
        services.AddRateLimiter(options =>
            options.AddPolicy<string, PdfPreviewRateLimiterPolicy>(PdfPreviewRateLimiterPolicy.Name)
        );

        mvcBuilder
            .AddApplicationPart(typeof(InstancesController).Assembly)
            .AddXmlSerializerFormatters()
            .AddJsonOptions(
                JsonSettingNames.AltinnApi,
                options =>
                {
                    options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
                }
            )
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
            });
    }

    /// <summary>
    /// Adds all services to run an Altinn application. Loads the app resource files (config, models, options and ui folders)
    /// into memory, so a broken app fails here instead of on the first request.
    /// </summary>
    /// <param name="services">The <see cref="IServiceCollection"/> being built.</param>
    /// <param name="config">A reference to the current <see cref="IConfiguration"/> object.</param>
    /// <param name="env">A reference to the current <see cref="IWebHostEnvironment"/> object.</param>
    public static void AddAltinnAppServices(
        this IServiceCollection services,
        IConfiguration config,
        IWebHostEnvironment env
    )
    {
        // The app's configuration, whichever of this and ConfigureAppWebHost the app calls first, since the services
        // below read it when they are registered, such as whether to export telemetry. The configuration manager of the
        // app's WebApplicationBuilder takes sources at once.
        if (config is IConfigurationBuilder configBuilder)
        {
            AppConfiguration.Add(configBuilder, env);
        }
        services.AddHostedService<AppConfigurationCheck>();
        services.AddHostedService<RuntimeConfigurationCheck>();

        services.AddMemoryCache();
        HealthPaths.Add(services);

        services.AddPlatformServices(config, env);
        services.AddAppServices(config, env);
        services.ConfigureDataProtection();

        AddOpenTelemetry(services, config, env);

        services.AddMaskinportenClient();
        services.AddCorrespondenceClient();

        AddAuthenticationScheme(services, config, env);
        AddAuthorizationPolicies(services);
        AddAntiforgery(services);

        services.AddSingleton<IAuthorizationHandler, AppAccessHandler>();
        services.AddTransient<InternalPatchService>();
        services.AddTransient<FormBootstrapService>();

        services.Configure<KestrelServerOptions>(options =>
        {
            options.AllowSynchronousIO = true;
        });

        ConfigureGracefulShutdown(services, env);

        // HttpClients for platform functionality. Registered as HttpClient so default HttpClientFactory is used
        services.AddHttpClient<AuthorizationApiClient>();

        services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();

        services.AddSwaggerFilter();

        // Add swagger endpoint for end user system api documentation
        var appId = StartupHelper.GetApplicationId(env.ContentRootPath);
        services.Configure<SwaggerUIOptions>(c =>
        {
            c.SwaggerEndpoint($"/{appId}/v1/customOpenapi.json", $"End user app API for {appId}");
        });

        services.AddAppFiles(env);
    }

    /// <summary>
    /// The variable that names the collector. Without it the app exports nothing, rather than the OTLP exporter's
    /// default endpoint on localhost.
    /// </summary>
    internal const string OtlpEndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";

    /// <summary>
    /// The path the runtime's probes call, and every path under it. Probes are not traffic, so they stay out of traces
    /// and request metrics.
    /// </summary>
    internal const string ProbePath = HealthPaths.Health;

    // The libraries' meter for what belongs to the process, not to one host, so that every meter provider in the
    // process, as in tests with several hosts, sees one start time. The runtime's collectors keep an app's metrics only
    // from the libraries' meter, so the gauge is on it.
    private static readonly Meter _processMeter = new(
        Telemetry.LibraryInstrumentationName,
        Altinn.App.Core.Internal.LibraryVersion.Package
    );
    private static readonly ObservableGauge<double> _startTime = Workload.CreateStartTime(_processMeter);

    /// <summary>
    /// <para>Sets up OpenTelemetry, the only way an app exports telemetry: traces, metrics and logs over OTLP.</para>
    /// <para>The deployment configures the exporter with the standard <c>OTEL_*</c> variables, which the libraries
    /// never set: the endpoint, the protocol, <c>OTEL_METRIC_EXPORT_INTERVAL</c> and <c>OTEL_RESOURCE_ATTRIBUTES</c>.
    /// The runtime sets them for a deployed app, and studioctl for a local run. The SDK keeps every trace, whatever
    /// the configuration says, and exports logs from the levels the app's logging configuration lets through; the
    /// collectors sample and filter.</para>
    /// </summary>
    private static void AddOpenTelemetry(IServiceCollection services, IConfiguration config, IWebHostEnvironment env)
    {
        var appIdParts = StartupHelper.GetApplicationId(env.ContentRootPath).Split("/");
        var org = appIdParts[0];
        var appId = appIdParts[1];
        var isTest = config.GetSection("GeneralSettings").GetValue<bool>("IsTest");

        var export = !isTest && !string.IsNullOrWhiteSpace(config[OtlpEndpointVariable]);

        services.AddSingleton(sp => new Telemetry(
            sp.GetRequiredService<AppIdentifier>(),
            sp.GetRequiredService<ILoggerFactory>()
        ));
        services.PostConfigure<LoggerFilterOptions>(ConfigureDiagnosticLogLevels);

        ConfigureRootRequestPropagation(services);

        services
            .AddOpenTelemetry()
            .ConfigureResource(resource => AppTelemetryResource.Configure(resource, org, appId))
            .WithTracing(builder =>
            {
                // Every trace is kept here, whatever OTEL_TRACES_SAMPLER or the app's settings say: the collectors
                // sample, with their own levels per app. An app setting a sampler after AddAltinnAppServices still
                // wins, since the last one set does.
                builder = builder
                    .SetSampler(new AlwaysOnSampler())
                    .AddSource(Telemetry.LibraryInstrumentationName)
                    // The app's own spans, from Telemetry.ActivitySource.
                    .AddSource(appId)
                    .AddSource(
                        "System.Net.Http",
                        "Microsoft.AspNetCore",
                        "Microsoft.AspNetCore.SignalR.Server",
                        "Microsoft.AspNetCore.Components",
                        "Microsoft.AspNetCore.Components.Server.Circuits"
                    )
                    .AddProcessor(new HttpRequestCounter());

                if (export)
                {
                    builder.AddOtlpExporter();
                }
            })
            .WithMetrics(builder =>
            {
                builder = builder
                    .AddMeter(Telemetry.LibraryInstrumentationName)
                    // The app's own metrics, from Telemetry.Meter.
                    .AddMeter(appId)
                    .AddMeter("System.Runtime", "System.Net.Http", "System.Net.NameResolution")
                    .AddMeter(
                        "Microsoft.AspNetCore.Hosting",
                        "Microsoft.AspNetCore.Server.Kestrel",
                        "Microsoft.AspNetCore.Http.Connections",
                        "Microsoft.AspNetCore.Routing",
                        "Microsoft.AspNetCore.Diagnostics",
                        "Microsoft.AspNetCore.RateLimiting",
                        "Microsoft.AspNetCore.Components",
                        "Microsoft.AspNetCore.Components.Server.Circuits",
                        "Microsoft.AspNetCore.Components.Lifecycle",
                        "Microsoft.AspNetCore.Authorization",
                        "Microsoft.AspNetCore.Authentication",
                        "Microsoft.AspNetCore.Identity",
                        "Microsoft.AspNetCore.MemoryPool"
                    );

                if (export)
                {
                    builder.AddOtlpExporter();
                }
            })
            .WithLogging(
                builder =>
                {
                    if (export)
                    {
                        builder.AddOtlpExporter();
                    }
                },
                options => options.IncludeFormattedMessage = true
            );

        // ASP.NET Core's own records, one for each step of every request and probe, repeat what the request's span
        // says, and their messages carry the query string, which telemetry never does. The console still gets them.
        services.AddLogging(logging =>
            logging.AddFilter<OpenTelemetryLoggerProvider>("Microsoft.AspNetCore", LogLevel.Warning)
        );

        // Created once per process; touching it here makes sure the gauge exists before the meter provider is built.
        _ = _startTime;
    }

    private sealed class HttpRequestCounter : BaseProcessor<Activity>
    {
        public override void OnStart(Activity activity)
        {
            if (activity.Kind == ActivityKind.Client && activity.Source.Name == "System.Net.Http")
                RequestSpanSummary.Current?.RecordHttpRequest();
        }
    }

    private static void ConfigureDiagnosticLogLevels(LoggerFilterOptions options)
    {
        var rules = options.Rules;
        rules.Insert(0, new LoggerFilterRule(null, Telemetry.DiagnosticsCategory, LogLevel.Warning, null));

        // .NET prefers any provider rule over a general category rule. Mirror the diagnostics rules for OTLP
        // so a provider's default level can neither opt in all categories nor suppress a selected one.
        // Keep explicit OpenTelemetry category rules last so they win ties.
        var index = 0;
        foreach (var rule in rules.ToArray())
        {
            if (
                rule.ProviderName is null
                && rule.CategoryName is { } category
                && (
                    category.Equals(Telemetry.DiagnosticsCategory, StringComparison.OrdinalIgnoreCase)
                    || category.StartsWith(Telemetry.DiagnosticsCategory + ".", StringComparison.OrdinalIgnoreCase)
                )
            )
            {
                rules.Insert(
                    index++,
                    new LoggerFilterRule(
                        typeof(OpenTelemetryLoggerProvider).FullName,
                        category,
                        rule.LogLevel,
                        rule.Filter
                    )
                );
            }
        }
    }

    internal static bool IsProbe(HttpRequest request) =>
        request.Path.StartsWithSegments(ProbePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// PDF generation works by using a headless browser to render the frontend of an app instance.
    /// To make  debugging PDF generation failures easier, we want requests originating from the PDF generator to be
    /// contained in the root trace (process/next) as children. The frontend will set this header when making requests to the app backend in PDF mode.
    /// </summary>
    /// <param name="headers">Request headers attached to the span</param>
    /// <returns></returns>
    private static bool IsPdfGeneratorRequest(IHeaderDictionary headers) => headers.ContainsKey("X-Altinn-IsPdf");

    // This makes ASP.NET Core request spans start as root spans so callers cannot control app trace size.
    // ASP.NET Core copies DistributedContextPropagator.Current into DI during WebApplication.CreateBuilder,
    // so update both the static default and the already-registered service descriptor.
    // Based on the workaround discussed in https://github.com/open-telemetry/opentelemetry-dotnet-contrib/issues/1773.
    private static void ConfigureRootRequestPropagation(IServiceCollection services)
    {
        _ = Sdk.SuppressInstrumentation; // Triggers Sdk static initialization before reading the default propagator.

        if (Propagators.DefaultTextMapPropagator is not OtelPropagator)
        {
            Sdk.SetDefaultTextMapPropagator(new OtelPropagator(Propagators.DefaultTextMapPropagator));
        }

        if (DistributedContextPropagator.Current is not AspNetCorePropagator)
        {
            DistributedContextPropagator.Current = new AspNetCorePropagator(
                DistributedContextPropagator.Current,
                ownsInner: false
            );
        }

        var existingDescriptor = services.LastOrDefault(service =>
            service.ServiceType == typeof(DistributedContextPropagator)
        );

        services.RemoveAll<DistributedContextPropagator>();
        services.AddSingleton(serviceProvider =>
        {
            var (inner, ownsInner) = ResolveDistributedContextPropagator(serviceProvider, existingDescriptor);
            return inner is AspNetCorePropagator ? inner : new AspNetCorePropagator(inner, ownsInner);
        });
    }

    private static (DistributedContextPropagator Propagator, bool OwnsInstance) ResolveDistributedContextPropagator(
        IServiceProvider serviceProvider,
        ServiceDescriptor? descriptor
    )
    {
        if (descriptor is null)
            return (DistributedContextPropagator.Current, false);

        if (descriptor.ImplementationInstance is DistributedContextPropagator instance)
            return (instance, false);

        if (descriptor.ImplementationFactory is not null)
            return ((DistributedContextPropagator)descriptor.ImplementationFactory(serviceProvider), true);

        if (descriptor.ImplementationType is not null)
        {
            return (
                (DistributedContextPropagator)
                    ActivatorUtilities.CreateInstance(serviceProvider, descriptor.ImplementationType),
                true
            );
        }

        return (DistributedContextPropagator.Current, false);
    }

    internal sealed class OtelPropagator : TextMapPropagator
    {
        private readonly TextMapPropagator _inner;

        public OtelPropagator(TextMapPropagator inner) => _inner = inner;

        public override ISet<string>? Fields => _inner.Fields;

        public override PropagationContext Extract<T>(
            PropagationContext context,
            T carrier,
            Func<T, string, IEnumerable<string>?> getter
        )
        {
            if (carrier is HttpRequest req && !IsPdfGeneratorRequest(req.Headers))
                return default;

            return _inner.Extract(context, carrier, getter);
        }

        public override void Inject<T>(PropagationContext context, T carrier, Action<T, string, string> setter) =>
            _inner.Inject(context, carrier, setter);
    }

    internal sealed class AspNetCorePropagator : DistributedContextPropagator, IDisposable, IAsyncDisposable
    {
        private readonly DistributedContextPropagator _inner;
        private readonly bool _ownsInner;
        private bool _disposed;

        public AspNetCorePropagator(DistributedContextPropagator inner, bool ownsInner)
        {
            _inner = inner;
            _ownsInner = ownsInner;
        }

        public override IReadOnlyCollection<string> Fields => _inner.Fields;

        public override IEnumerable<KeyValuePair<string, string?>>? ExtractBaggage(
            object? carrier,
            PropagatorGetterCallback? getter
        )
        {
            if (carrier is IHeaderDictionary headers && !IsPdfGeneratorRequest(headers))
                return null;

            return _inner.ExtractBaggage(carrier, getter);
        }

        public override void ExtractTraceIdAndState(
            object? carrier,
            PropagatorGetterCallback? getter,
            out string? traceId,
            out string? traceState
        )
        {
            if (carrier is IHeaderDictionary headers && !IsPdfGeneratorRequest(headers))
            {
                traceId = null;
                traceState = null;
                return;
            }

            _inner.ExtractTraceIdAndState(carrier, getter, out traceId, out traceState);
        }

        public override void Inject(Activity? activity, object? carrier, PropagatorSetterCallback? setter)
        {
            // HttpClient's default propagator reads Activity.Baggage. Apps use OpenTelemetry's ambient baggage.
            if (carrier is HttpRequestMessage request && activity is not null && setter is not null)
            {
                Propagators.DefaultTextMapPropagator.Inject(
                    new PropagationContext(activity.Context, Baggage.Current),
                    request,
                    setter.Invoke
                );
                return;
            }

            _inner.Inject(activity, carrier, setter);
        }

        public void Dispose()
        {
            if (!_ownsInner || _disposed)
                return;

            _disposed = true;
            if (_inner is IDisposable disposable)
                disposable.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            if (!_ownsInner || _disposed)
                return;

            _disposed = true;
            if (_inner is IAsyncDisposable asyncDisposable)
                await asyncDisposable.DisposeAsync();
            else if (_inner is IDisposable disposable)
                disposable.Dispose();
        }
    }

    private static void AddAuthorizationPolicies(IServiceCollection services)
    {
        services
            .AddAuthorizationBuilder()
            .AddPolicy(
                AuthzConstants.POLICY_INSTANCE_READ,
                policy => policy.Requirements.Add(new AppAccessRequirement("read"))
            )
            .AddPolicy(
                AuthzConstants.POLICY_INSTANCE_WRITE,
                policy => policy.Requirements.Add(new AppAccessRequirement("write"))
            )
            .AddPolicy(
                AuthzConstants.POLICY_INSTANCE_DELETE,
                policy => policy.Requirements.Add(new AppAccessRequirement("delete"))
            )
            .AddPolicy(
                AuthzConstants.POLICY_INSTANCE_INSTANTIATE,
                policy => policy.Requirements.Add(new AppAccessRequirement("instantiate"))
            )
            .AddPolicy(
                AuthzConstants.POLICY_INSTANCE_COMPLETE,
                policy => policy.Requirements.Add(new AppAccessRequirement("complete"))
            );
    }

    private static void AddAuthenticationScheme(
        IServiceCollection services,
        IConfiguration config,
        IWebHostEnvironment env
    )
    {
        services
            // The default scheme is a selector: it forwards authentication/challenge to the
            // WorkflowEngineCallback scheme for workflow callback requests, and to the runtime
            // scheme for everything else. This lets workflow callbacks use a standard
            // "Authorization: Bearer" header without the runtime handler (which also reads bearer
            // tokens) attempting to validate the app-minted callback token as a platform token during
            // UseAuthentication()'s automatic authentication of the default scheme.
            .AddAuthentication(options => options.DefaultScheme = WorkflowEngineCallbackDefaults.SelectorScheme)
            .AddPolicyScheme(
                WorkflowEngineCallbackDefaults.SelectorScheme,
                WorkflowEngineCallbackDefaults.SelectorScheme,
                options =>
                    options.ForwardDefaultSelector = static context =>
                        WorkflowEngineCallbackAuthenticationHandler.IsCallbackRequest(context.GetEndpoint())
                            ? WorkflowEngineCallbackDefaults.AuthenticationScheme
                            : RuntimeAuthenticationDefaults.AuthenticationScheme
            )
            .AddScheme<RuntimeAuthenticationOptions, RuntimeAuthenticationHandler>(
                RuntimeAuthenticationDefaults.AuthenticationScheme,
                options =>
                {
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuerSigningKey = true,
                        ValidateIssuer = false,
                        ValidateAudience = false,
                        RequireExpirationTime = true,
                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.Zero,
                    };
                    options.CookieName = Altinn.App.Core.Constants.General.RuntimeCookieName;
                    options.ConfigurationManager = OpenIdConfiguration(
                        config["AppSettings:OpenIdWellKnownEndpoint"],
                        requireHttps: !env.IsDevelopment()
                    );
                }
            )
            .AddScheme<AuthenticationSchemeOptions, WorkflowEngineCallbackAuthenticationHandler>(
                WorkflowEngineCallbackDefaults.AuthenticationScheme,
                _ => { }
            );
    }

    // The OpenID configuration of Altinn Authentication, from the address its well-known document is under.
    private static ConfigurationManager<OpenIdConnectConfiguration>? OpenIdConfiguration(
        string? address,
        bool requireHttps
    )
    {
        if (string.IsNullOrEmpty(address))
            return null;

        string document = address.TrimEnd('/') + "/.well-known/openid-configuration";
        return new ConfigurationManager<OpenIdConnectConfiguration>(
            document,
            new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever { RequireHttps = requireHttps }
        );
    }

    private static void AddAntiforgery(IServiceCollection services)
    {
        services.AddAntiforgery(options =>
        {
            // asp .net core expects two types of tokens: One that is attached to the request as header, and the other one as cookie.
            // The values of the tokens are not the same and both need to be present and valid in a "unsafe" request.

            // The frontend's http client (addXsrfToken in @studio/http-client) sends the value of the cookie named XSRF-TOKEN as the header. HomeController sets that cookie.
            // We will therefore have two token cookies. One that contains the .net core cookie token; And one that is the request token and is added as a header in requests.
            // The tokens are based on the logged-in user and must be updated if the user changes.
            // https://docs.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-3.1
            options.Cookie.Name = "AS-XSRF-TOKEN";
            options.HeaderName = "X-XSRF-TOKEN";
        });

        services.TryAddSingleton<ValidateAntiforgeryTokenIfAuthCookieAuthorizationFilter>();
    }

    private static void ConfigureGracefulShutdown(IServiceCollection services, IHostEnvironment env)
    {
        services.AddGracefulShutdown(
            env,
            endpointDrainDelay: TimeSpan.FromSeconds(5),
            applicationShutdownTimeout: TimeSpan.FromSeconds(20)
        );
    }
}
