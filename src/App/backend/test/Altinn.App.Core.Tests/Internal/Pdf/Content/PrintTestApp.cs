using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.DataLists;
using Altinn.App.Core.Features.ExternalApi;
using Altinn.App.Core.Features.Maskinporten;
using Altinn.App.Core.Features.Options;
using Altinn.App.Core.Features.Payment.Services;
using Altinn.App.Core.Features.Signing.Services;
using Altinn.App.Core.Helpers.Serialization;
using Altinn.App.Core.Internal.AltinnCdn;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Internal.Pdf;
using Altinn.App.Core.Internal.Pdf.Content;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Registers;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.App.Tests.Common.Auth;
using Altinn.App.Tests.Common.Fixtures;
using Altinn.Platform.Register.Models;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Moq;
using Group = Altinn.App.Core.Internal.Pdf.Content.Group;

namespace Altinn.App.Core.Tests.Internal.Pdf.Content;

/// <summary>An app with the layouts of a test, whose PDF's content comes out as short lines of text.</summary>
internal sealed class PrintTestApp
{
    public const string TaskId = "Task_1";
    public const string SubformFolder = "Fangst";
    public const string OtherSubformFolder = "Fangst2";

    private static readonly Authenticated _user = TestAuthentication.GetUserAuthentication();
    private static readonly JwtToken _serviceOwnerToken = JwtToken.Parse(TestAuthentication.GetServiceOwnerToken());

    private readonly MockedServiceCollection _services = new();
    private readonly Dictionary<string, Dictionary<string, JsonElement>> _folders = [];
    private readonly Dictionary<string, LayoutSettings> _settings = [];
    private readonly Dictionary<string, AltinnTaskExtension> _tasks = [];
    private readonly Dictionary<string, byte[]> _files = [];
    private readonly List<(string Type, string Name, string[] Tags)> _uploads = [];
    private readonly List<Underskjema> _entries = [];
    private AltinnCdnOrgDetails? _owner;
    private Authenticated _caller = _user;
    private string[] _languages = ["nb"];
    private readonly DataType _dataType;
    private readonly DataType _entryType;

    public PrintTestApp()
    {
        _dataType = _services.AddDataType<Skjema>("skjema", taskId: TaskId);
        _entryType = _services.AddDataType<Underskjema>("underskjema", taskId: TaskId, maxCount: 0);
    }

    /// <summary>The ID that the subform's entries have, in the order they are in the instance.</summary>
    public List<string> EntryIds { get; } = [];

    /// <summary>How many times the subform's entries have been read from Storage.</summary>
    public int EntryReads =>
        _services.Storage.RequestsResponses.Count(exchange =>
            EntryIds.Exists(id => exchange.RequestUrl?.AbsolutePath.EndsWith(id, StringComparison.Ordinal) is true)
        );

    /// <summary>The Custom components that the last PDF leaves out.</summary>
    public IReadOnlyCollection<string> CustomComponents { get; private set; } = [];

    /// <summary>What the app's log warns about.</summary>
    public IEnumerable<string?> Warnings =>
        _services.Logs.Where(log => log.LogLevel >= LogLevel.Warning).Select(log => log.FormattedMessage);

    /// <summary>Gets the token of the service owner, which the app asks for each time it needs it.</summary>
    public Func<JwtToken> GetServiceOwnerToken { get; set; } = () => _serviceOwnerToken;

    public ApplicationMetadata Metadata => _services.AppMetadata;

    /// <summary>What the app's log says about expressions that cannot be evaluated.</summary>
    public IEnumerable<string?> ExpressionWarnings =>
        _services
            .Logs.Where(log => log.CategoryName == typeof(PrintExpressions).FullName)
            .Select(log => log.FormattedMessage ?? log.Body);

    /// <summary>The exceptions in the app's log from expressions that cannot be evaluated.</summary>
    public IEnumerable<string> ExpressionExceptions =>
        _services
            .Logs.Where(log => log.CategoryName == typeof(PrintExpressions).FullName)
            .Select(log => log.Exception?.ToString() ?? "");

    public Mock<T> Mock<T>()
        where T : class => _services.Mock<T>();

    /// <summary>Adds the entries of the subform in the UI folder "Fangst".</summary>
    public PrintTestApp WithEntries(params Underskjema[] entries)
    {
        _entries.AddRange(entries);
        return this;
    }

    public PrintTestApp WithTask(string taskId, AltinnTaskExtension task)
    {
        _tasks.Add(taskId, task);
        return this;
    }

    /// <summary>Has the workflow engine ask for the PDF, as it does when the process makes it, and not a user.</summary>
    public PrintTestApp InWorkflowCallback()
    {
        _caller = TestAuthentication.GetAppAuthentication();
        return this;
    }

    /// <summary>Adds a file in the app's wwwroot folder.</summary>
    public PrintTestApp WithFile(string path, string content)
    {
        _files[path] = Encoding.UTF8.GetBytes(content);
        return this;
    }

    public PrintTestApp WithTelemetry(TelemetrySink sink)
    {
        _services.Services.AddSingleton(sink.Object);
        return this;
    }

    /// <summary>Uses the app's own code for the service instead of a mock.</summary>
    public PrintTestApp WithService<TService, TImplementation>()
        where TService : class
        where TImplementation : class, TService
    {
        _services.Services.AddSingleton<TService, TImplementation>();
        return this;
    }

    /// <summary>Adds a file the user has uploaded, whose content is its name.</summary>
    public PrintTestApp WithUpload(string type, string name, params string[] tags)
    {
        if (!_services.AppMetadata.DataTypes.Exists(dataType => dataType.Id == type))
        {
            _services.AddDataType(new DataType { Id = type, TaskIds = [TaskId] });
        }

        _uploads.Add((type, name, tags));
        return this;
    }

    /// <summary>The ID of an uploaded file, by the order they are added in.</summary>
    public static string GetUploadId(int index) => new Guid(index, 0, 0, new byte[8]).ToString();

    /// <param name="id">The text's key.</param>
    /// <param name="value">The text, with {0} for the variable.</param>
    /// <param name="variable">The field in the form data that the variable is.</param>
    /// <param name="language">The language of the text.</param>
    public PrintTestApp WithText(string id, string value, string? variable = null, string language = "nb")
    {
        _services.AddTextResource(
            language,
            new TextResourceElement
            {
                Id = id,
                Value = value,
                Variables = variable is null
                    ? null
                    : [new TextResourceVariable { Key = variable, DataSource = "dataModel.default" }],
            }
        );
        return this;
    }

    /// <summary>Sets the languages that the app has files with texts in, which is bokmål otherwise.</summary>
    public PrintTestApp WithLanguages(params string[] languages)
    {
        _languages = languages;
        return this;
    }

    /// <summary>Sets the name that Altinn has for the app's owner.</summary>
    public PrintTestApp WithOwner(string name)
    {
        _owner = new AltinnCdnOrgDetails
        {
            Name = new AltinnCdnOrgName
            {
                Nb = name,
                Nn = name,
                En = name,
            },
            Environments = [],
        };
        return this;
    }

    /// <summary>Adds a page's components, given as the elements of its layout array.</summary>
    public PrintTestApp WithPage(
        string name,
        [StringSyntax("json")] string components,
        string folder = TaskId,
        [StringSyntax("json")] string hidden = "false"
    )
    {
        using var layout = JsonDocument.Parse($$"""{"data":{"hidden":{{hidden}},"layout":[{{components}}] } }""");
        _folders.TryAdd(folder, []);
        _folders[folder].Add(name, layout.RootElement.Clone());
        return this;
    }

    /// <summary>Adds the PDF layout, which is not one of the pages users go through.</summary>
    public PrintTestApp WithPdfLayout([StringSyntax("json")] string components)
    {
        GetSettings(TaskId).Pages!.PdfLayoutName = "Pdf";
        return WithPage("Pdf", components);
    }

    public PrintTestApp WithSettings(Action<LayoutSettings> change, string folder = TaskId)
    {
        change(GetSettings(folder));
        return this;
    }

    public PrintTestApp WithOptions(string id, params (string? Value, string Label)[] options)
    {
        _services
            .Mock<IAppOptionsService>()
            .Setup(service => service.GetOptions(id, It.IsAny<string>(), It.IsAny<Dictionary<string, string>>()))
            .ReturnsAsync(
                new AppOptions
                {
                    Options =
                    [
                        .. options.Select(option => new AppOption { Value = option.Value, Label = option.Label }),
                    ],
                }
            );
        return this;
    }

    public async Task<string> Print(
        Skjema data,
        IReadOnlyList<string>? coveredTaskIds = null,
        int? subformEntry = null
    ) => Show((await Build(data, coveredTaskIds, subformEntry)).Blocks);

    /// <param name="data">The form data.</param>
    /// <param name="coveredTaskIds">The tasks an automatic PDF covers.</param>
    /// <param name="subformEntry">Which entry in the subform to print, instead of the task.</param>
    /// <param name="isServiceOwner">Whether the PDF is made with the service owner's rights.</param>
    /// <param name="language">The language that is asked for.</param>
    public async Task<PdfDocument> Build(
        Skjema data,
        IReadOnlyList<string>? coveredTaskIds = null,
        int? subformEntry = null,
        bool isServiceOwner = false,
        string language = "nb"
    )
    {
        await using WrappedServiceProvider provider = BuildProvider();
        return await Build(provider, data, coveredTaskIds, subformEntry, isServiceOwner, language);
    }

    /// <summary>Starts the app, to make several PDFs without starting it again.</summary>
    public RunningApp Start() => new(this, BuildProvider());

    public sealed class RunningApp(PrintTestApp app, WrappedServiceProvider provider) : IAsyncDisposable
    {
        public async Task<string> Print(Skjema data, string language = "nb") =>
            Show((await app.Build(provider, data, language: language)).Blocks);

        /// <summary>The layouts that the app keeps.</summary>
        public FolderLayouts GetLayouts() => provider.GetRequiredService<PrintLayouts>().Get(TaskId);

        /// <summary>Changes the PDF layout's file, as a developer does while the app runs.</summary>
        public void ChangePdfLayout([StringSyntax("json")] string components)
        {
            app._folders[TaskId].Remove("Pdf");
            app.WithPage("Pdf", components);
            app._services.ReloadAppFiles();
        }

        public ValueTask DisposeAsync() => provider.DisposeAsync();
    }

    private async Task<PdfDocument> Build(
        WrappedServiceProvider provider,
        Skjema data,
        IReadOnlyList<string>? coveredTaskIds = null,
        int? subformEntry = null,
        bool isServiceOwner = false,
        string language = "nb"
    )
    {
        Instance instance = await CreateInstance(provider, data);
        (PdfDocument document, CustomComponents) = await provider
            .GetRequiredService<PdfDocumentBuilder>()
            .Build(
                instance,
                TaskId,
                coveredTaskIds,
                subformEntry is { } index ? new SubformPdfContext(SubformFolder, EntryIds[index]) : null,
                language,
                isPreview: false,
                isServiceOwner ? StorageAuthenticationMethod.ServiceOwner() : null
            );
        return document;
    }

    /// <summary>Makes a PDF with a PDF service that gives the answer.</summary>
    public async Task<byte[]> MakePdf(Skjema data, HttpStatusCode status, string answer)
    {
        _services
            .Services.AddHttpClient(nameof(TypstPdfService))
            .ConfigurePrimaryHttpMessageHandler(() => new PdfServiceAnswer(status, answer));
        _services.Services.AddTransient<TypstPdfService>();
        await using WrappedServiceProvider provider = BuildProvider();
        Instance instance = await CreateInstance(provider, data);
        return await provider.GetRequiredService<TypstPdfService>().GeneratePdf(instance, TaskId, language: "nb");
    }

    /// <summary>What a PDF service with the answer gets when a PDF is made before and after the change.</summary>
    public async Task<IReadOnlyList<string>> SendTwice(Skjema data, HttpStatusCode status, Action change)
    {
        List<string> documents = [];
        _services
            .Services.AddHttpClient(nameof(TypstPdfService))
            .ConfigurePrimaryHttpMessageHandler(() => new PdfServiceAnswer(status, "{}", documents));
        _services.Services.AddTransient<TypstPdfService>();
        await using WrappedServiceProvider provider = BuildProvider();
        Instance instance = await CreateInstance(provider, data);
        TypstPdfService service = provider.GetRequiredService<TypstPdfService>();
        await Record.ExceptionAsync(() => service.GeneratePdf(instance, TaskId, language: "nb"));
        change();
        await Record.ExceptionAsync(() => service.GeneratePdf(instance, TaskId, language: "nb"));
        return documents;
    }

    private WrappedServiceProvider BuildProvider()
    {
        AddLayouts();
        AddServices();
        return _services.BuildServiceProvider();
    }

    private async Task<Instance> CreateInstance(WrappedServiceProvider provider, Skjema data)
    {
        Instance instance = (await provider.CreateInstanceDataUnitOfWork(data, _dataType, language: null)).Instance;
        instance.Org = MockedServiceCollection.Org;
        instance.LastChanged = new DateTime(2026, 6, 5, 12, 0, 0, DateTimeKind.Utc);
        AddDataElements(instance, provider.GetRequiredService<ModelSerializationService>());
        return instance;
    }

    private sealed class PdfServiceAnswer(HttpStatusCode status, string answer, List<string>? documents = null)
        : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            string content = await request.Content!.ReadAsStringAsync(cancellationToken);
            documents?.Add(content);
            using var json = JsonDocument.Parse(content);
            string appUrl = TestRuntimeConfiguration
                .GeneralSettings()
                .FormattedExternalAppBaseUrl(
                    new AppIdentifier(MockedServiceCollection.Org, MockedServiceCollection.App)
                );
            bool isForTheApp =
                request.RequestUri!.ToString() == "http://localhost:5300/pdf"
                && json.RootElement.GetProperty("appUrl").GetString() == appUrl;
            return new HttpResponseMessage(isForTheApp ? status : HttpStatusCode.NotFound)
            {
                Content = new StringContent(answer),
            };
        }
    }

    /// <summary>What expressions can look up in a scope that a test has made itself.</summary>
    public static IPresentationDataSources CreateLookups(PrintScope scope, string language)
    {
        var app = new PrintTestApp();
        app.AddServices();
        IServiceProvider services = app._services.BuildServiceProvider();
        var sources = new PrintSources(services, scope.Data.Instance, language, authenticationMethod: null);
        var lookups = new PrintLookups(sources, new AnswerReader(sources));
        lookups.Add(scope);
        return lookups;
    }

    private void AddLayouts()
    {
        foreach ((string folder, Dictionary<string, JsonElement> layouts) in _folders)
        {
            LayoutSettings settings = GetSettings(folder);
            settings.Pages!.Order ??= [.. layouts.Keys.Where(name => name != settings.Pages.PdfLayoutName)];
            _services.AddLayoutSet(
                settings.DefaultDataType == _entryType.Id ? _entryType : _dataType,
                settings.Pages.Order.Select(page => PageComponent.Parse(layouts[page], page, folder))
            );
            _services
                .Mock<IAppResources>()
                .Setup(resources => resources.GetLayoutsInFolder(folder))
                .Returns(() => JsonSerializer.Serialize(layouts));
        }

        _services
            .Mock<IAppResources>()
            .Setup(resources => resources.GetLayoutSettingsForFolder(It.IsAny<string>()))
            .Returns((string folder) => _settings.GetValueOrDefault(folder));
        _services
            .Mock<IAppResources>()
            .Setup(resources => resources.GetGlobalUiSettings())
            .Returns((GlobalPageSettings?)null);
    }

    private void AddServices()
    {
        _services
            .Mock<IAppOptionsService>()
            .Setup(service => service.IsInstanceAppOptionsProviderRegistered(It.IsAny<string>()))
            .Returns(false);
        _services
            .Mock<IAltinnPartyClient>()
            .Setup(client =>
                client.GetParty(
                    It.IsAny<int>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new Party { Name = "Kari Nordmann" });
        _services
            .Mock<IAltinnCdnClient>()
            .Setup(client => client.GetOrgDetails(It.IsAny<CancellationToken>()))
            .ReturnsAsync(_owner);
        _services
            .Mock<IProcessReader>()
            .Setup(process => process.GetAltinnTaskExtension(It.IsAny<string>()))
            .Returns((string taskId) => _tasks.GetValueOrDefault(taskId));
        _services
            .Mock<IApplicationLanguage>()
            .Setup(languages => languages.GetApplicationLanguages())
            .ReturnsAsync([
                .. _languages.Select(language => new Core.Models.ApplicationLanguage { Language = language }),
            ]);
        _services.Mock<IDataListsService>();
        _services.Mock<IPaymentService>();
        _services.Mock<ISigningService>();
        _services.Mock<IExternalApiService>();
        _services.Mock<IAuthorizationService>();
        _services.Mock<IAuthenticationContext>().Setup(context => context.Current).Returns(() => _caller);
        _services
            .Mock<IMaskinportenClient>()
            .Setup(client =>
                client.GetAltinnExchangedToken(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(() => GetServiceOwnerToken());
        _services.Services.AddSingleton<IAuthenticationTokenResolver, AuthenticationTokenResolver>();
        _services.Mock<IWebHostEnvironment>().Setup(app => app.WebRootFileProvider).Returns(new Files(_files));
        _services.Services.AddHybridCache();
        _services.Services.Configure<PdfGeneratorSettings>(settings => settings.DisplayFooter = true);
        _services
            .Services.AddHttpClient(nameof(PrintImages))
            .ConfigurePrimaryHttpMessageHandler(() => new WebAddresses(_files));
        _services.Services.AddSingleton<AppImplementationFactory>();
        _services.Services.AddTransient<IFormDataReader, FormDataReader>();
        _services.Services.AddSingleton<PrintLayouts>();
        _services.Services.AddTransient<PrintImages>();
        _services.Services.AddTransient<PdfDocumentBuilder>();
    }

    private void AddDataElements(Instance instance, ModelSerializationService serializer)
    {
        foreach (Underskjema entry in _entries)
        {
            DataElement element = Add(Guid.NewGuid().ToString(), _entryType.Id, filename: null, tags: []);
            EntryIds.Add(element.Id);
            _services.Storage.AddDataRaw(
                Guid.Parse(element.Id),
                serializer.SerializeToStorage(entry, _entryType, element).data.ToArray()
            );
        }

        foreach ((int index, (string type, string name, string[] tags)) in _uploads.Index())
        {
            DataElement element = Add(GetUploadId(index), type, name, tags);
            element.Size = 2048;
            _services.Storage.AddDataRaw(Guid.Parse(element.Id), Encoding.UTF8.GetBytes(name));
        }

        _services.Storage.AddInstance(instance);

        DataElement Add(string id, string type, string? filename, string[] tags)
        {
            var element = new DataElement
            {
                Id = id,
                DataType = type,
                ContentType = "application/xml",
                Filename = filename,
                Tags = [.. tags],
            };
            instance.Data.Add(element);
            return element;
        }
    }

    private LayoutSettings GetSettings(string folder)
    {
        if (!_settings.TryGetValue(folder, out LayoutSettings? settings))
        {
            settings = new LayoutSettings
            {
                DefaultDataType = folder is SubformFolder or OtherSubformFolder ? _entryType.Id : _dataType.Id,
                Pages = new Pages(),
                Components = new Components(),
            };
            _settings.Add(folder, settings);
        }

        return settings;
    }

    public static void AssertPrinted(string expected, string actual) =>
        Assert.Equal(expected.ReplaceLineEndings("\n").TrimEnd('\n'), actual.ReplaceLineEndings("\n").TrimEnd('\n'));

    private static string Show(IEnumerable<Block> blocks, string indent = "", GroupKind around = GroupKind.Plain)
    {
        var lines = new StringBuilder();
        foreach (Block block in blocks)
        {
            string width = block.Width is { } columns ? $" ({columns}/12)" : "";
            string pageBreak = (block.BreakBefore ? " <- new page" : "") + (block.BreakAfter ? " -> new page" : "");
            string? line = block switch
            {
                Heading heading => $"{new string('#', heading.Level)} {heading.Content}",
                Text text => text.Content,
                Html html => $"<html>{html.Content}",
                Link link => $"{link.Content} -> {link.Address}",
                Field field => $"{field.Label}{Separator(field)}{Show(field.Answer)}",
                Core.Internal.Pdf.Content.Attachment attachment => attachment.Name,
                Signature signature => $"{signature.Signer} / {signature.Time}",
                Group { Kind: GroupKind.Plain or GroupKind.OpenPage, Title: null } => null,
                Group group => $"[{group.Title}]{(group.Kind is GroupKind.Plain ? "" : $" {group.Kind}")}",
                Rows rows => $"[{rows.Title}] rows",
                Table table => $"[{table.Title}] table",
                Image image => $"image {Show(image.Data)} of {image.Alt}",
                _ => block.GetType().Name,
            };
            bool isShown = line is not null || width.Length + pageBreak.Length > 0;
            if (isShown)
            {
                lines.AppendLine($"{indent}{line ?? "[]"}{width}{pageBreak}");
            }

            string inner = isShown ? indent + "  " : indent;
            lines.Append(
                block switch
                {
                    Group group => Show(
                        group.Blocks,
                        inner,
                        group.Kind is GroupKind.Plain or GroupKind.OpenPage ? around : group.Kind
                    ),
                    Rows rows => string.Join(
                        $"{inner}--{Environment.NewLine}",
                        rows.Items.Select(row => Show(row, inner, around))
                    ),
                    Table table => string.Concat(
                        table.Rows.Select(row => $"{inner}{ShowRow(row)}{Environment.NewLine}")
                    ),
                    _ => "",
                }
            );
        }

        return lines.ToString();

        string Separator(Field field) =>
            field.LabelPlacement switch
            {
                LabelPlacement.SameLine => " = ",
                LabelPlacement.Beside => " | ",
                _ => around is GroupKind.CompactSummary or GroupKind.Box ? " = " : ": ",
            };
    }

    private static string Show(Answer answer) =>
        answer switch
        {
            Value value => value.Content,
            Label label => label.Content,
            NoAnswer none => $"({none.Content})",
            LabelList list => string.Join(" + ", list.Items),
            Choices choices => string.Join(
                " ",
                choices.Items.Select(choice => $"[{(choice.IsChosen ? "x" : " ")}] {choice.Content}")
            )
                + (choices.IsSingle ? " (one)" : "")
                + (choices.IsRow ? " (row)" : ""),
            FileTransfer transfer => $"{transfer.Name} / {transfer.Status} ({transfer.Severity}), {transfer.Id}",
            Picture picture => $"image {Show(picture.Data)} of {picture.Alt}",
            Map map => $"{map.Location} ({map.Tiles.Count} tiles, {map.Attribution})",
            _ => throw new UnreachableException(),
        };

    private static string Show(byte[]? image) => image is null ? "?" : Encoding.UTF8.GetString(image);

    private static string ShowRow(TableRow row)
    {
        IEnumerable<string> cells = row.Cells.Select(cell =>
            Show(cell.Blocks).TrimEnd().TrimStart(':', ' ').ReplaceLineEndings(" ")
            + (cell.Description is { } description ? $" ({description})" : "")
            + (cell.ColumnSpan is { } columns ? $" <{columns} columns>" : "")
        );
        string start = (row.IsHeader ? "=" : "|") + (row.IsTotal ? "!" : "") + (row.IsReadOnly ? "~" : "");
        return $"{start} {string.Join(" | ", cells)}";
    }

    /// <summary>The app's own files.</summary>
    private sealed class Files(IReadOnlyDictionary<string, byte[]> files) : IFileProvider
    {
        public IFileInfo GetFileInfo(string subpath) =>
            files.TryGetValue(subpath, out byte[]? content)
                ? new File(subpath, content)
                : new NotFoundFileInfo(subpath);

        public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

        public IChangeToken Watch(string filter) => NullChangeToken.Singleton;
    }

    private sealed class File(string name, byte[] content) : IFileInfo
    {
        public bool Exists => true;
        public long Length => content.Length;
        public string? PhysicalPath => null;
        public string Name => name;
        public DateTimeOffset LastModified => default;
        public bool IsDirectory => false;

        public Stream CreateReadStream() => new MemoryStream(content);
    }

    /// <summary>
    /// The same files at web addresses, two map servers whose tiles contain their own address, and two servers that are down.
    /// </summary>
    private sealed class WebAddresses(IReadOnlyDictionary<string, byte[]> files) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            string address = request.RequestUri!.ToString();
            switch (request.RequestUri.Host)
            {
                case "avslag.eksempel.no":
                    throw new HttpRequestException("Connection refused");
                case "stille.eksempel.no":
                    throw new TaskCanceledException("Timeout");
                case "omvei.eksempel.no" when !files.ContainsKey(address):
                    // An address that ends with a status is answered with it
                    bool hasStatus = int.TryParse(request.RequestUri.Segments[^1], out int status);
                    var elsewhere = new HttpResponseMessage(
                        hasStatus ? (HttpStatusCode)status : HttpStatusCode.Redirect
                    );
                    elsewhere.Headers.Location = new Uri("http://omvei.eksempel.no/ny.svg");
                    return Task.FromResult(elsewhere);
            }

            bool isMap = IsTile(address) || request.RequestUri.Host == "wms.eksempel.no";
            byte[]? content = isMap ? Encoding.UTF8.GetBytes(address) : files.GetValueOrDefault(address);
            return Task.FromResult(
                new HttpResponseMessage(content is null ? HttpStatusCode.NotFound : HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(content ?? []),
                }
            );
        }

        /// <summary>Whether there is such a place in the world.</summary>
        private static bool IsTile(string address) =>
            Regex.Match(address, @"^https://(\w\.)?kart\.eksempel\.no/(\d+)/(\d+)/(\d+)\.png$")
                is { Success: true } tile
            && Math.Max(Number(tile.Groups[3]), Number(tile.Groups[4])) < 1 << Number(tile.Groups[2]);

        private static int Number(System.Text.RegularExpressions.Group text) =>
            int.Parse(text.Value, CultureInfo.InvariantCulture);
    }
}
