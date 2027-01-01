using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Texts;
using Altinn.App.Core.Models.Expressions;
using Altinn.App.Core.Models.Layout.Components;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// Works out what a task's PDF contains: the task's own PDF layout, or every page of the tasks it covers.
/// </summary>
internal sealed class PdfDocumentBuilder(
    IAppResources resources,
    InstanceDataUnitOfWorkInitializer unitOfWork,
    IOptions<PdfGeneratorSettings> settings,
    IApplicationLanguage languages,
    IServiceProvider services
)
{
    /// <param name="instance">The instance to print.</param>
    /// <param name="taskId">The task the PDF belongs to, whose PDF layout is used if it has one.</param>
    /// <param name="coveredTaskIds">The tasks an automatic PDF covers, or null for the task itself.</param>
    /// <param name="subformEntry">The subform entry to print instead of the task, or null.</param>
    /// <param name="requestedLanguage">The language to print in, if the app has texts in it.</param>
    /// <param name="isPreview">Whether the PDF says that it is a preview.</param>
    /// <param name="authenticationMethod">How to read the data, or null for the current user's rights.</param>
    /// <returns>The PDF, and the Custom components that it leaves out.</returns>
    public async Task<(PdfDocument Document, IReadOnlyCollection<string> CustomComponents)> Build(
        Instance instance,
        string taskId,
        IReadOnlyList<string>? coveredTaskIds,
        SubformPdfContext? subformEntry,
        string requestedLanguage,
        bool isPreview,
        StorageAuthenticationMethod? authenticationMethod
    )
    {
        string language = await ChooseLanguage(requestedLanguage);
        var sources = new PrintSources(services, instance, language, authenticationMethod);
        var answers = new AnswerReader(sources);
        var scopes = new PrintScopes(
            instance,
            language,
            authenticationMethod,
            unitOfWork,
            resources,
            services.GetRequiredService<PrintLayouts>(),
            services.GetRequiredService<IFormDataReader>(),
            new PrintLookups(sources, answers)
        );
        var printer = new ComponentPrinter(scopes, sources, answers);

        PrintScope? scope = subformEntry is null
            ? await scopes.Get(taskId)
            : await scopes.GetEntry(subformEntry.UiFolder, new(subformEntry.DataElementId), task: null);
        ComponentContext? form = scope?.Form;
        IReadOnlyList<Block> blocks;
        if (scope?.Settings.Pages?.PdfLayoutName is { Length: > 0 } layoutName)
        {
            blocks = await PrintLayout(layoutName, scope, printer);
        }
        else
        {
            List<PrintScope> covered =
                coveredTaskIds is not null ? await OpenTasks(coveredTaskIds, scopes)
                : scope is not null ? [scope]
                : [];
            form ??= covered.FirstOrDefault()?.Form;
            blocks =
            [
                await sources.Instance.Print(elements: null, form),
                .. await PrintTasks(covered, printer, sources.Expressions),
            ];
        }

        // The name can be the key of another text, which can be blank
        string? appName = await sources.Texts.Find("appName", form);
        string name = string.IsNullOrWhiteSpace(appName) ? instance.AppId : appName;
        bool hidesName = scope is not null && await HidesAppName(scope, sources.Expressions);
        var document = new PdfDocument
        {
            Language = language,
            Name = name,
            Heading = hidesName ? null : await GetHeading(name, instance, sources.Texts),
            Owner = await sources.Owner.GetName(form),
            Logo = await sources.Owner.GetLogo(form),
            Footer = await GetFooter(instance, hidesName ? null : name, isPreview, sources.Texts),
            Blocks = blocks,
        };
        return (document, printer.CustomComponents);
    }

    /// <summary>
    /// The language of everything in the PDF. As in the frontend, it is one that the app has texts in, since the built-in
    /// texts would otherwise be in another language than the app's own. What is asked for comes from the callers of the
    /// API and can be anything, such as "nb-NO".
    /// </summary>
    private async Task<string> ChooseLanguage(string requested)
    {
        List<string> available = [.. (await languages.GetApplicationLanguages()).Select(language => language.Language)];
        string[] preferred =
        [
            requested,
            requested.Split('-', '_')[0],
            LanguageConst.Nb,
            LanguageConst.Nn,
            LanguageConst.En,
        ];
        return preferred
                .Select(code =>
                    available.Find(language => string.Equals(language, code, StringComparison.OrdinalIgnoreCase))
                )
                .FirstOrDefault(language => language is not null)
            ?? available.FirstOrDefault()
            ?? LanguageConst.Nb;
    }

    /// <summary>Opens the tasks that have a UI folder.</summary>
    private static async Task<List<PrintScope>> OpenTasks(IEnumerable<string> taskIds, PrintScopes scopes)
    {
        List<PrintScope> tasks = [];
        foreach (string taskId in taskIds)
        {
            if (await scopes.Get(taskId) is { } task)
            {
                tasks.Add(task);
            }
        }

        return tasks;
    }

    private static async Task<List<Block>> PrintLayout(string name, PrintScope scope, ComponentPrinter printer)
    {
        ComponentContext layout =
            scope.FindPage(name)
            ?? throw new ApplicationConfigException(
                scope.Pages.Count > 0
                    ? $"There is no layout with the name in pdfLayoutName, '{name}'."
                    : "There is no form data for the PDF layout."
            );
        return Printed.Blocks(await printer.Print(layout.ChildContexts, scope, SummaryOptions.NotASummary));
    }

    private static async Task<List<Block>> PrintTasks(
        IEnumerable<PrintScope> tasks,
        ComponentPrinter printer,
        PrintExpressions expressions
    )
    {
        List<Block> blocks = [];
        foreach (PrintScope task in tasks)
        {
            blocks.Add(
                new Group(await PrintTask(task, printer, expressions))
                {
                    Kind = GroupKind.OpenPage,
                    BreakBefore = blocks.Count > 0,
                }
            );
        }

        return blocks;
    }

    private static async Task<List<Block>> PrintTask(
        PrintScope scope,
        ComponentPrinter printer,
        PrintExpressions expressions
    )
    {
        IReadOnlyCollection<string> excludedPages = scope.Settings.Pages?.ExcludeFromPdf ?? [];
        List<Block> blocks = [];
        List<ComponentContext> subforms = [];
        foreach (string pageId in scope.PageOrder.Except(excludedPages))
        {
            if (scope.FindPage(pageId) is not { } page || await expressions.IsHidden(page))
            {
                continue;
            }

            List<ComponentContext> components = page.ChildContexts.FindAll(context =>
                context.Component is { } component && !scope.GetSettings<CommonSettings>(component).RenderAsSummary
            );
            subforms.AddRange(components.Where(context => context.Component is SubFormComponent));
            components.RemoveAll(context => context.Component is SubFormComponent);
            blocks.AddRange(Printed.Blocks(await printer.Print(components, scope, SummaryOptions.Automatic)));
        }

        // Each entry is on a page of its own, so they come after everything else
        blocks.AddRange(Printed.Blocks(await printer.Print(subforms, scope, SummaryOptions.Automatic)));
        return blocks;
    }

    private async Task<string> GetHeading(string appName, Instance instance, PrintTexts texts)
    {
        string? taskId = instance.Process?.CurrentTask?.ElementId;
        var process = services.GetRequiredService<IProcessReader>();
        bool isPayment =
            taskId is not null && process.GetAltinnTaskExtension(taskId)?.TaskType == AltinnTaskTypes.Payment;
        return isPayment ? $"{appName} - {await texts.Get(PdfTexts.PaymentReceipt)}" : appName;
    }

    private async Task<bool> HidesAppName(PrintScope scope, PrintExpressions expressions)
    {
        Expression? expression =
            scope.Settings.Pages?.HideAppNameInPdf ?? resources.GetGlobalUiSettings()?.HideAppNameInPdf;
        return scope.Form is { } form && await expressions.IsTrue(expression, form);
    }

    private async Task<Footer?> GetFooter(Instance instance, string? title, bool isPreview, PrintTexts texts)
    {
        if (isPreview)
        {
            return new Footer(await texts.Get(BuiltInTextResources.PdfPreviewText));
        }

        return settings.Value.DisplayFooter
            ? new Footer(
                Notice: null,
                title,
                DisplayFormats.Moment(DateTimeOffset.UtcNow, " ", texts.Language),
                InstanceFacts.GetReference(instance)
            )
            : null;
    }
}
