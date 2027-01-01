using Altinn.App.Core.Features;
using Altinn.App.Core.Features.DataLists;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Registers;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Where a PDF gets what is neither in the layouts nor in the form data.</summary>
internal sealed class PrintSources
{
    private readonly IServiceProvider _services;
    private readonly IAppResources _resources;

    /// <param name="services">The app's services.</param>
    /// <param name="instance">The instance to print.</param>
    /// <param name="language">The language of the texts.</param>
    /// <param name="authenticationMethod">How to read the data, or null for the current user's rights.</param>
    public PrintSources(
        IServiceProvider services,
        Instance instance,
        string language,
        StorageAuthenticationMethod? authenticationMethod
    )
    {
        _services = services;
        _resources = services.GetRequiredService<IAppResources>();
        var metadata = services.GetRequiredService<IAppMetadata>();
        App = metadata.ApplicationMetadata;
        Expressions = Create<PrintExpressions>();
        Texts = Create<PrintTexts>(Expressions, App.AppIdentifier, language);
        Images = services.GetRequiredService<PrintImages>();
        Maps = new MapPrinter(Images);
        Options = Create<OptionLabels>(Expressions, Texts);
        Lists = services.GetRequiredService<IDataListsService>();
        Owner = Create<AppOwner>(Texts, Images);
        Instance = new InstanceFacts(
            instance,
            Owner,
            services.GetRequiredService<IAltinnPartyClient>(),
            authenticationMethod,
            Texts
        );
        Payments = Create<PaymentPrinter>(instance, Texts);
        Signing = Create<SigningPrinter>(Texts);
        ExternalApis = Create<ExternalApiAnswers>(instance);
        Rights = new ReaderRights(
            instance,
            metadata,
            services.GetRequiredService<IProcessReader>(),
            services.GetRequiredService<IAuthorizationService>(),
            services.GetRequiredService<IAuthenticationTokenResolver>(),
            authenticationMethod
        );
    }

    public ApplicationMetadata App { get; }

    public PrintExpressions Expressions { get; }

    public PrintTexts Texts { get; }

    public PrintImages Images { get; }

    public MapPrinter Maps { get; }

    public OptionLabels Options { get; }

    public IDataListsService Lists { get; }

    public AppOwner Owner { get; }

    public InstanceFacts Instance { get; }

    public PaymentPrinter Payments { get; }

    public SigningPrinter Signing { get; }

    public ExternalApiAnswers ExternalApis { get; }

    public ReaderRights Rights { get; }

    /// <summary>The data type of the form in a UI folder.</summary>
    public string? GetDataType(string uiFolder) => _resources.GetLayoutSettingsForFolder(uiFolder)?.DefaultDataType;

    /// <summary>Makes something that also needs services of the app's.</summary>
    private T Create<T>(params object[] parameters) => ActivatorUtilities.CreateInstance<T>(_services, parameters);
}
