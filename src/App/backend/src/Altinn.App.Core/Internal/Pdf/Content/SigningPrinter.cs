using Altinn.App.Core.Constants;
using Altinn.App.Core.Features.Signing.Models;
using Altinn.App.Core.Features.Signing.Services;
using Altinn.App.Core.Internal.Language;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Texts;
using Altinn.Platform.Storage.Interface.Models;
using Signee = Altinn.App.Core.Features.Signing.Models.Signee;

namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>Prints who signs in a task, and what they sign.</summary>
internal sealed class SigningPrinter(PrintTexts texts, ISigningService signing, IProcessReader process)
{
    /// <summary>Everyone who is to sign and how far they have come, or null when it is not a signing task.</summary>
    public async Task<Table?> PrintSignees(PrintScope task, string? title, string? description)
    {
        if (await GetSignees(task) is not { } signees)
        {
            return null;
        }

        List<TableRow> rows =
        [
            Cells.Header(
                await texts.Get(PdfTexts.SigneeName),
                await texts.Get(PdfTexts.SigneeOnBehalfOf),
                await texts.Get(PdfTexts.SigneeStatus)
            ),
        ];
        foreach (SigneeContext signee in signees)
        {
            (string? name, string? organization) = GetNames(signee.Signee);
            rows.Add(PrintRow(name, organization, await texts.Get(GetStatus(signee))));
        }

        return await PrintTable(title, description, rows, PdfTexts.NoSignees);
    }

    /// <summary>The signatures given in the task, or null when it is not a signing task.</summary>
    public async Task<Printed?> PrintSignatures(PrintScope task, string? title)
    {
        if (await GetSignees(task) is not { } signees)
        {
            return null;
        }

        List<Block> signatures = [];
        foreach (SigneeContext signee in signees)
        {
            if (signee.SignDocument?.SignedTime is { } signedTime)
            {
                (string? name, string? organization) = GetNames(signee.Signee);
                name ??= await texts.Get(PdfTexts.SigneeUnknownName);
                string signer = organization is null
                    ? name
                    : $"{name}, {await texts.Get(PdfTexts.SigneeInSummaryOnBehalfOf)} {organization}";
                string separator = texts.Language == LanguageConst.En ? " at " : " kl. ";
                string time = DisplayFormats.Moment(ToUtc(signedTime), separator, texts.Language);
                signatures.Add(new Signature(signer, await texts.Get(PdfTexts.SignedTime, time)));
            }
        }

        return signatures.Count > 0
            ? new Printed(PrintTitled(signatures), PrintedContent.Answered)
            : new Printed(PrintTitled([new Text(await texts.Get(PdfTexts.NoSignatures))]), PrintedContent.Empty);

        Group PrintTitled(List<Block> blocks) =>
            new(blocks)
            {
                Title = title,
                TitleLevel = 3,
                Kind = GroupKind.AboutTheInstance,
            };
    }

    /// <summary>
    /// What is signed in the task, or null when it is not a signing task. As in the app, it includes documents that the
    /// reader may not open, since the signatures are for them too.
    /// </summary>
    public async Task<Table?> PrintDocuments(PrintScope task, string? title, string? description)
    {
        if (GetConfiguration(task) is not { } configuration)
        {
            return null;
        }

        List<TableRow> rows =
        [
            Cells.Header(
                await texts.Get(PdfTexts.DocumentName),
                await texts.Get(PdfTexts.DocumentType),
                await texts.Get(PdfTexts.DocumentSize)
            ),
        ];
        foreach (
            DataElement document in task
                .Data.Instance.Data.Where(element => configuration.DataTypesToSign.Contains(element.DataType))
                .OrderBy(element => configuration.DataTypesToSign.IndexOf(element.DataType))
                .ThenBy(element => element.Created)
        )
        {
            List<string> types = [];
            foreach (string tag in document.Tags ?? [])
            {
                types.Add(await texts.Find(tag, task.Form) ?? tag);
            }

            string type =
                document.DataType == PdfService.PdfElementType
                    ? await texts.Get(PdfTexts.DocumentIsForm)
                    : string.Join(", ", types);
            rows.Add(
                PrintRow(
                    DisplayFormats.FileName(document.Filename) ?? document.DataType,
                    type,
                    DisplayFormats.FileSize(document.Size, decimals: 0, texts.Language)
                )
            );
        }

        return await PrintTable(title, description, rows, PdfTexts.EmptyTable);
    }

    private async Task<List<SigneeContext>?> GetSignees(PrintScope task) =>
        GetConfiguration(task) is { SignatureDataType: not null } configuration
            ? await signing.GetSigneeContexts(task.Data, configuration)
            : null;

    private AltinnSignatureConfiguration? GetConfiguration(PrintScope task) =>
        process.GetAltinnTaskExtension(task.Folder) is { TaskType: AltinnTaskTypes.Signing } extension
            ? extension.SignatureConfiguration
            : null;

    private static (string? Name, string? Organization) GetNames(Signee signee) =>
        signee switch
        {
            Signee.PersonSignee person => (person.FullName, null),
            Signee.PersonOnBehalfOfOrgSignee person => (person.FullName, person.OnBehalfOfOrg.OrgName),
            Signee.OrganizationSignee organization => (null, organization.OrgName),
            Signee.SystemUserSignee system => ("System", system.OnBehalfOfOrg.OrgName),
            _ => (null, null),
        };

    private static BackendTextResource GetStatus(SigneeContext signee) =>
        signee switch
        {
            { SignDocument: not null } => PdfTexts.SigneeSigned,
            { SigneeState.IsAccessDelegated: false } => PdfTexts.SigneeDelegationFailed,
            { SigneeState: { HasBeenMessagedForCallToSign: false, CallToSignFailedReason: not null } } =>
                PdfTexts.SigneeNotificationFailed,
            _ => PdfTexts.SigneeWaiting,
        };

    private static TableRow PrintRow(params string?[] values) => new([.. values.Select(Cells.Value)]);

    private async Task<Table> PrintTable(
        string? title,
        string? description,
        List<TableRow> rows,
        BackendTextResource empty
    )
    {
        if (rows is [var header])
        {
            rows.Add(new TableRow([Cells.Text(await texts.Get(empty)) with { ColumnSpan = header.Cells.Count }]));
        }

        return new Table(TableKind.Signing, rows) { Title = title, Description = description };
    }

    private static DateTimeOffset ToUtc(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Utc));
}
