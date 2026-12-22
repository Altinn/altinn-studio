using Altinn.Studio.Cli.Upgrade.Forms;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Altinn.Studio.Cli.Upgrade.Forms.ApiUses;

namespace Altinn.Studio.Cli.Upgrade.V8ToV9;

/// <summary>
/// The services, settings and exceptions of the app library whose API v9 removed or changed in a way that needs a
/// person: what replaces them is asynchronous, takes something else, or is a choice of design.
/// </summary>
internal static class RemovedServiceApis
{
    private const string ResponseMessage = "HttpResponseMessage";

    // The response of ASP.NET, which is not the exception's. Without the compiler the name of the receiver is all there
    // is to tell, and these are the names app code reaches it by.
    private static readonly HashSet<string> _aspNetReceivers = new(StringComparer.OrdinalIgnoreCase)
    {
        "HttpContext",
        "context",
        "ctx",
    };

    /// <summary>
    /// The <c>Response</c> of <c>PlatformHttpException</c> is a copy of the response in v9, not the response. Code that
    /// reads it by reflection as an <c>HttpResponseMessage</c> still compiles, and gets null. A cast to the type is found
    /// in a file that names the exception.
    /// </summary>
    public static readonly RemovedApi ResponseReflection = new(
        "v9.api.replaceResponseReflection",
        "This app reaches PlatformHttpException.Response by reflection and casts it to HttpResponseMessage. "
            + "In v9 Response is a PlatformHttpResponse snapshot, so that cast yields null and the code silently "
            + "takes its fallback path - it still compiles and no test will fail unless it covers this path. "
            + "Replace the reflection with a direct read of ex.StatusCode (or ex.Response.StatusCode). Found at:",
        file => NamesException(file) ? Reflection(file.Root) : []
    );

    /// <summary>
    /// <c>Response.StatusCode</c> reads the same in v9. The rest of the response is of other types, and what code does
    /// with them is for a person to change.
    /// </summary>
    public static readonly RemovedApi ResponseSnapshot = new(
        "v9.api.useResponseSnapshot",
        "PlatformHttpException.Response is a PlatformHttpResponse snapshot in v9, not a live "
            + "HttpResponseMessage. Response.StatusCode is unchanged, but Content is now a string (the body, "
            + "already read and capped at 16 KB) instead of HttpContent, and Headers is now a read-only "
            + "dictionary instead of HttpResponseHeaders. Review these uses:",
        file => NamesException(file) ? ResponseUses(file.Root) : []
    );

    // The interfaces, and the classes that implement them in v8, which a call can be made through as well.
    private static readonly IReadOnlySet<string> _appResources = Names("IAppResources", "AppResourcesSI");
    private static readonly IReadOnlySet<string> _dataClient = Names("IDataClient", "DataClient");

    private static readonly IReadOnlySet<string> _metadataMethods = Names(
        "GetApplication",
        "GetApplicationXACMLPolicy",
        "GetApplicationBPMNProcess"
    );

    /// <summary>
    /// <c>IAppMetadata</c> has what these gave, asynchronously. Without the compiler only <c>GetApplication()</c> is
    /// found: the other two have the names and arguments of the methods of <c>IAppMetadata</c>.
    /// </summary>
    public static readonly RemovedApi MetadataAccess = new(
        "v9.api.replaceMetadataAccess",
        "IAppResources.GetApplication()/GetApplicationXACMLPolicy()/GetApplicationBPMNProcess() are removed "
            + "in v9. Use IAppMetadata.GetApplicationMetadata()/GetApplicationXACMLPolicy()/GetApplicationBPMNProcess() "
            + "instead - inject IAppMetadata alongside (or instead of) IAppResources, and await the call; making the "
            + "enclosing method async is a judgment call the upgrade leaves to you. Call sites found:",
        file =>
            file.Semantics is { } semantics
                ? LibraryCalls(file.Root, semantics, _metadataMethods, test: OfAppResources)
                : Calls(file.Root, "GetApplication", arguments: 0)
    )
    {
        ByMeaning = true,
    };

    private const string UpdateBinaryData = "UpdateBinaryData";
    private static readonly IReadOnlySet<string> _updateBinaryData = Names(UpdateBinaryData);

    /// <summary>
    /// The method of v9 takes a stream, and not the file name the request had, so a person decides what to give it.
    /// Without the compiler a call is found by an argument named <c>Request</c>, which no method of v9 takes, and every
    /// call of the removed ones passes.
    /// </summary>
    public static readonly RemovedApi BinaryData = new(
        "v9.api.updateBinaryData",
        "The IDataClient.UpdateBinaryData overloads taking an HttpRequest and separate org/app strings are "
            + "removed in v9. Use UpdateBinaryData(InstanceIdentifier, contentType, filename, dataGuid, stream) "
            + "instead: pass new InstanceIdentifier(instanceOwnerPartyId, instanceGuid), Request.ContentType, a "
            + "filename (the old overload read one from the request's Content-Disposition header - decide whether "
            + "this call site needs one), and Request.Body as the stream. Call sites found:",
        file => BinaryDataUses(file)
    )
    {
        ByMeaning = true,
    };

    private static IEnumerable<ApiUse> BinaryDataUses(ApiFile file)
    {
        if (file.Semantics is { } semantics)
            return LibraryCalls(
                file.Root,
                semantics,
                _updateBinaryData,
                test: method =>
                    _dataClient.Contains(method.ContainingType.Name)
                    && method.Parameters.Any(parameter => parameter.Type.Name == "HttpRequest")
            );
        if (!CSharpFileIndex.Of(file.Root).HasIdentifier(UpdateBinaryData))
            return [];
        return from call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            let method = call.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Name,
                SimpleNameSyntax simple => simple,
                _ => null,
            }
            where
                method?.Identifier.Text == UpdateBinaryData
                && call.ArgumentList.Arguments.Any(argument =>
                    argument.Expression is SimpleNameSyntax or MemberAccessExpressionSyntax
                    && Trailing(argument.Expression) == "Request"
                )
            select new ApiUse(method, UpdateBinaryData);
    }

    private const string GetCalculationConfiguration = "GetCalculationConfiguration";
    private static readonly IReadOnlySet<string> _getCalculationConfiguration = Names(GetCalculationConfiguration);

    /// <summary>The method of v9 gives the calculations read, and not the text of the file.</summary>
    public static readonly RemovedApi CalculationConfig = new(
        "v9.api.getCalculationConfig",
        "IAppResources.GetCalculationConfiguration(dataTypeId) is removed in v9. Use "
            + "GetCalculationConfig(dataTypeId), which returns a CalculationConfig whose Calculations is the list of "
            + "field and expression items from calculation.json, or null when the data type has no such file. It "
            + "throws when the file is invalid, where the old method returned its text. Call sites found:",
        file =>
            file.Semantics is { } semantics
                ? LibraryCalls(file.Root, semantics, _getCalculationConfiguration, test: OfAppResources)
                : Calls(file.Root, GetCalculationConfiguration, arguments: 1)
    )
    {
        ByMeaning = true,
    };

    private static readonly IReadOnlySet<string> _internalNames = InternalClasses.ByName.Keys.ToHashSet(
        StringComparer.Ordinal
    );
    private static readonly string[] _internalNamespaces =
    [
        .. InternalClasses.ByName.Values.Select(type => type.Namespace).Distinct(StringComparer.Ordinal),
    ];

    /// <summary>
    /// An app reaches these through their interface from the container in v9. The names are common, so without the
    /// compiler a name is found where the file imports the namespace of the class, or writes the name with it. With the
    /// compiler a use is found in the code before the upgrade, and only while the file still names the class: a
    /// migration removes the <c>DefaultEFormidlingReceivers</c> of a registration, and <see cref="ServiceInterfaces"/>
    /// replaces a class the code uses only as its interface.
    /// </summary>
    public static readonly RemovedApi ServiceTypes = new(
        "v9.api.injectServiceInterfaces",
        "These Altinn.App service classes are internal in v9. Inject the interface named next to each usage "
            + "instead; code that constructed the class or declared a field or parameter with it as the type must "
            + "use the interface from the container. A class listed without an interface has no app-facing "
            + "replacement. Usages found:",
        file =>
            (
                file.Semantics is { } semantics
                    ? LibraryTypes(file.Root, semantics, _internalNames).Where(use => StillNamed(file, use.Symbol))
                    : Imported(
                        file,
                        _internalNames,
                        _internalNamespaces,
                        name => InternalClasses.ByName[name].Namespace
                    )
            ).Select(WithInterface)
    )
    {
        ByMeaning = true,
    };

    private static readonly IReadOnlySet<string> _apiNames = InternalApiTypes.Namespaces.Keys.ToHashSet(
        StringComparer.Ordinal
    );
    private static readonly string[] _apiNamespaces =
    [
        .. InternalApiTypes.Namespaces.Values.Distinct(StringComparer.Ordinal),
    ];

    /// <summary>
    /// The endpoints are the same in v9, but only the libraries can name the controllers and what serves them. An app
    /// can have a controller or model of the same name, so without the compiler a name is found as in
    /// <see cref="ServiceTypes"/>.
    /// </summary>
    public static readonly RemovedApi ApiTypes = new(
        "v9.api.replaceInternalApiTypes",
        "The controllers of Altinn.App.Api, their request and response models and the helpers they use are internal "
            + "in v9. The HTTP endpoints stay. Give ILogger<T> the class that logs instead of a controller. Replace "
            + "AddControllersWithViews().AddApplicationPart(typeof(InstancesController).Assembly) and what follows it "
            + "with services.AddAltinnAppControllersWithViews(), which finds the controllers. To leave out a "
            + "controller, compare the full name of its type. Remove a registration of "
            + "ValidateAntiforgeryTokenIfAuthCookieAuthorizationFilter, which AddAltinnAppServices registers. Copy "
            + "another type the app needs into the app. Usages found:",
        file =>
            file.Semantics is { } semantics
                ? LibraryTypes(file.Root, semantics, _apiNames)
                    .Where(use =>
                        StillNamed(file, use.Symbol) || StillNamed(file, InternalApiTypes.RenamedInV9(use.Symbol))
                    )
                : Imported(file, _apiNames, _apiNamespaces, name => InternalApiTypes.Namespaces[name], orAppOwn: true)
    )
    {
        ByMeaning = true,
    };

    private static readonly IReadOnlySet<string> _useSecurityHeaders = Names("UseDefaultSecurityHeaders");
    private static readonly IReadOnlySet<string> _securityHeaders = Names("SecurityHeadersMiddleware");

    /// <summary>The names are rare enough to find without the compiler.</summary>
    public static readonly RemovedApi SecurityHeaders = new(
        "v9.api.removeSecurityHeaders",
        "UseDefaultSecurityHeaders() and SecurityHeadersMiddleware are internal in v9, and "
            + "app.UseAltinnAppCommonConfiguration() sets the headers. Remove the call. Where the app sets up the "
            + "request pipeline itself, call UseAltinnAppCommonConfiguration() instead of UseRouting(), "
            + "UseStaticFiles(..), UseAuthentication(), UseAuthorization(), UseEndpoints(..) and UseHealthChecks(..). "
            + "An app that must keep a pipeline of its own sets X-Frame-Options, X-Content-Type-Options, "
            + "Referrer-Policy and Cache-Control in it. Usages found:",
        file =>
            file.Semantics is { } semantics
                ? LibraryCalls(file.Root, semantics, _useSecurityHeaders)
                    .Concat(LibraryTypes(file.Root, semantics, _securityHeaders))
                    .Where(use => StillNamed(file, use.Symbol))
                : Calls(file.Root, _useSecurityHeaders).Concat(TypeReferences(file.Root, _securityHeaders))
    )
    {
        ByMeaning = true,
    };

    private static readonly IReadOnlySet<string> _featureManagement = Names(
        "IFeatureManager",
        "IFeatureManagerSnapshot",
        "IVariantFeatureManager",
        "FeatureGateAttribute",
        "FeatureGate"
    );

    private static readonly IReadOnlySet<string> _addFeatureManagement = Names("AddFeatureManagement");

    /// <summary>
    /// The libraries of v9 read the feature flags themselves, and do not reference the package or register
    /// <c>IFeatureManager</c>.
    /// </summary>
    public static readonly RemovedApi FeatureManagement = new(
        "v9.api.updateFeatureManagement",
        "The app libraries no longer reference Microsoft.FeatureManagement or register IFeatureManager in v9; the "
            + "flags in the FeatureManagement section of appsettings.json are read by the libraries themselves. Where "
            + "the app only checks a flag, inject IFrontendFeatures and call IsEnabled(name) - it is synchronous. Where "
            + "the app needs the package itself, add Microsoft.FeatureManagement.AspNetCore to the project and call "
            + "services.AddFeatureManagement() in Program.cs. Usages found:",
        file =>
            Usings(file.Root, "Microsoft.FeatureManagement")
                .Concat(TypeReferences(file.Root, _featureManagement))
                .Concat(Calls(file.Root, _addFeatureManagement))
    );

    private static readonly IReadOnlySet<string> _pathSettings = Names(
        "AppBasePath",
        "ConfigurationFolder",
        "OptionsFolder",
        "UiFolder",
        "ModelsFolder",
        "TextFolder",
        "ProcessFolder",
        "AuthorizationFolder",
        "FormLayoutSettingsFileName",
        "FooterFileName",
        "JsonSchemaFileName",
        "ValidationConfigurationFileName",
        "CalculationConfigurationFileName",
        "ApplicationMetadataFileName",
        "ApplicationXACMLPolicyFileName",
        "ProcessFileName",
        "JSON_SCHEMA_FILENAME",
        "VALIDATION_CONFIG_FILENAME",
        "CALCULATION_CONFIG_FILENAME"
    );

    /// <summary>
    /// v9 reads the files of the app from where Altinn Studio puts them, so there is nothing to set. The names are
    /// rare enough to find without the compiler.
    /// </summary>
    public static readonly RemovedApi AppPaths = new(
        "v9.api.replaceAppPaths",
        "AppSettings.AppBasePath, the AppSettings folder and file name settings (ConfigurationFolder, OptionsFolder, "
            + "UiFolder, ModelsFolder, TextFolder, ProcessFolder, AuthorizationFolder and the *FileName settings) and "
            + "the JSON_SCHEMA_FILENAME, VALIDATION_CONFIG_FILENAME and CALCULATION_CONFIG_FILENAME constants are "
            + "removed in v9. The app files are read from the content root of the host in the folder layout Studio "
            + "creates, so code that built paths from these settings should read the files through IAppMetadata and "
            + "IAppResources instead, or use the fixed relative path (config/, models/, options/, ui/). Usages found:",
        file =>
            file.Semantics is { } semantics
                ? LibraryMemberReferences(file.Root, semantics, _pathSettings)
                : MemberReferences(file.Root, _pathSettings)
    )
    {
        ByMeaning = true,
    };

    private const string LanguageService = "ApplicationLanguage";
    private static readonly IReadOnlySet<string> _appTypes = Names("FrontendFeatures", LanguageService);
    private static readonly IReadOnlySet<string> _frontendFeatures = Names("FrontendFeatures");

    /// <summary>
    /// The model <c>Altinn.App.Core.Models.ApplicationLanguage</c>, which apps use, has the name of the service too, so
    /// only the compiler tells the service apart.
    /// </summary>
    public static readonly RemovedApi AppTypes = new(
        "v9.api.injectAppInterfaces",
        "The FrontendFeatures and Altinn.App.Core.Internal.Language.ApplicationLanguage classes are internal in v9. "
            + "Inject IFrontendFeatures or IApplicationLanguage instead; code that wrapped one of the classes to change "
            + "its result can wrap the registered service through the container. Usages found:",
        file =>
            file.Semantics is { } semantics
                ? LibraryTypes(file.Root, semantics, _appTypes)
                    .Where(use =>
                        use.Symbol != LanguageService
                        || semantics.GetSymbolInfo(use.At).Symbol?.ContainingNamespace?.ToDisplayString()
                            == "Altinn.App.Core.Internal.Language"
                    )
                : TypeReferences(file.Root, _frontendFeatures)
    )
    {
        ByMeaning = true,
    };

    private static bool OfAppResources(IMethodSymbol method) => _appResources.Contains(method.ContainingType.Name);

    private static bool NamesException(ApiFile file) =>
        CSharpFileIndex.Of(file.Root).HasIdentifier("PlatformHttpException")
        && file.Root.DescendantNodes()
            .OfType<SimpleNameSyntax>()
            .Any(name => name.Identifier.Text == "PlatformHttpException");

    private static IEnumerable<ApiUse> Reflection(CompilationUnitSyntax root)
    {
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "GetProperty" },
                    ArgumentList.Arguments: [
                        { Expression: LiteralExpressionSyntax { Token.ValueText: "Response" } },
                        ..,
                    ],
                }:
                    yield return new ApiUse(node, "GetProperty(\"Response\")");
                    break;
                case BinaryExpressionSyntax binary
                    when binary.IsKind(SyntaxKind.AsExpression)
                        && Simple(binary.Right as TypeSyntax) == ResponseMessage:
                case CastExpressionSyntax cast when Simple(cast.Type) == ResponseMessage:
                    yield return new ApiUse(node, ResponseMessage);
                    break;
            }
        }
    }

    // X.Response used other than as X.Response.StatusCode.
    private static IEnumerable<ApiUse> ResponseUses(CompilationUnitSyntax root)
    {
        foreach (var access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            if (
                access.Name.Identifier.Text != "Response"
                || Trailing(access.Expression) is { } receiver && _aspNetReceivers.Contains(receiver)
            )
                continue;
            if (access.Parent is MemberAccessExpressionSyntax outer && outer.Expression == access)
            {
                if (outer.Name.Identifier.Text != "StatusCode")
                    yield return new ApiUse(outer.Name, $"Response.{outer.Name.Identifier.Text}");
            }
            else
                yield return new ApiUse(access.Name, "Response");
        }
    }

    // Whether the file as the migrations left it still names the class, when it is still there.
    private static bool StillNamed(ApiFile file, string name) =>
        file.Left is not { } left || CSharpFileIndex.Of(left).HasIdentifier(Class(name));

    private static ApiUse WithInterface(ApiUse use) =>
        InternalClasses.ByName[Class(use.Symbol)] switch
        {
            { InterfaceName: { } contract, Note: { } note } => use with
            {
                Symbol = $"{use.Symbol} (implements {contract}, {note})",
            },
            { InterfaceName: { } contract } => use with { Symbol = $"{use.Symbol} (implements {contract})" },
            _ => use,
        };

    // The uses of the types where the code imports their namespace, and the names written with the namespace.
    // With orAppOwn, a name without the namespace is taken for the app's own when the app declares a type of that name.
    private static IEnumerable<ApiUse> Imported(
        ApiFile file,
        IReadOnlySet<string> names,
        string[] namespaces,
        Func<string, string> namespaceOf,
        bool orAppOwn = false
    )
    {
        if (!CSharpFileIndex.Of(file.Root).HasAnyIdentifier(names))
            return [];

        bool Imports(SyntaxNode at, string @namespace) =>
            file.GlobalUsings.Contains(@namespace) || file.Names.Imports(at, @namespace);

        var bare = Types(file.Root, names)
            .Where(use =>
                Class(use.Symbol) is var name
                && !(orAppOwn && file.Names.Declares(name))
                && Imports(use.At, namespaceOf(name))
            );
        var qualified = namespaces
            .SelectMany(@namespace =>
                Qualified(file.Root, @namespace).Select(use => use with { Symbol = NameIn(@namespace, use.Symbol) })
            )
            .Where(use => names.Contains(use.Symbol));
        return bare.Concat(qualified);
    }

    // The name of the type in a name written with its namespace, which can go on with a member of the type.
    private static string NameIn(string @namespace, string written)
    {
        string name = written[(written.IndexOf(@namespace, StringComparison.Ordinal) + @namespace.Length + 1)..];
        return name.IndexOf('.') is var dot and >= 0 ? name[..dot] : name;
    }

    // The class a use names: the name, or for a declaration Type : Name, the name in the base list.
    private static string Class(string symbol) =>
        symbol.LastIndexOf(" : ", StringComparison.Ordinal) is var colon and >= 0 ? symbol[(colon + 3)..] : symbol;
}
