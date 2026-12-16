using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Cli.Upgrade.v8Tov9.CSharpApiMigration;
using Microsoft.CodeAnalysis;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// The call shapes come from the production apps that ordered email and SMS through the old clients in a survey
/// on 2026-12-08: pat (11 apps), staf, digdir, dpa and brg. Every migrated app is compiled against a stub of the
/// v9 notification API, so a rewrite that reads right but does not bind fails here.
/// </summary>
public sealed class NotificationClientMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private string AppFolder => Path.Combine(_app.Root, "App");

    /// <summary>
    /// The v9 surface the migrated code binds to. As in v9, the old clients, their models and their namespaces
    /// are gone, so anything the migration leaves behind fails to compile here.
    /// </summary>
    private static readonly Lazy<MetadataReference> _v9Sdk = new(static () =>
        SemanticScannerFactory.EmitStubAssembly(
            "Altinn.App.Core",
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using Altinn.App.Core.Models.Notifications.Future;

            namespace Altinn.App.Core.Features
            {
                public interface INotificationOrderClient
                {
                    Task<NotificationOrderResponse> Order(NotificationOrderRequest request, CancellationToken cancellationToken);
                }
            }

            namespace Altinn.App.Core.Models.Notifications.Future
            {
                public sealed record NotificationOrderRequest
                {
                    public required string IdempotencyId { get; init; }
                    public required string SendersReference { get; init; }
                    public DateTime RequestedSendTime { get; init; }
                    public required NotificationRecipient Recipient { get; init; }
                }

                public sealed record NotificationRecipient
                {
                    public RecipientEmail? RecipientEmail { get; init; }
                    public RecipientSms? RecipientSms { get; init; }
                }

                public sealed record RecipientEmail
                {
                    public required string EmailAddress { get; init; }
                    public required EmailSendingOptions Settings { get; init; }
                }

                public sealed record RecipientSms
                {
                    public required string PhoneNumber { get; init; }
                    public required SmsSendingOptions Settings { get; init; }
                }

                public sealed record EmailSendingOptions
                {
                    public required string Subject { get; init; }
                    public required string Body { get; init; }
                    public EmailContentType ContentType { get; init; }
                }

                public sealed record SmsSendingOptions
                {
                    public string? Sender { get; init; }
                    public required string Body { get; init; }
                }

                public enum EmailContentType
                {
                    Plain,
                    Html,
                }

                public sealed record NotificationOrderResponse
                {
                    public required Guid OrderChainId { get; init; }
                }

                public sealed class NotificationOrderException : Exception { }
            }
            """
        )
    );

    private static bool IsGroupSummary(UpgradeFinding finding) =>
        finding.Kind == UpgradeFindingKind.Warning
        && finding.Message.StartsWith("These catch blocks now catch", StringComparison.Ordinal);

    private static bool IsChannelCheck(UpgradeFinding finding) =>
        finding.Code == "csharp.rewrite.notifications.checkChannels";

    private (MigrationResult Result, string Migrated) Migrate(string relativePath, string source)
    {
        _app.Write(relativePath, source);
        var result = new CSharpSourceScanner(AppFolder).RunAndApply(scanner =>
            new NotificationClientMigration(scanner).Migrate()
        );
        return (result, _app.Read(relativePath));
    }

    private void AssertCompilesAgainstV9()
    {
        var errors = SemanticScannerFactory.CompileErrors(AppFolder, _v9Sdk.Value);
        Assert.True(errors.Count == 0, "Migrated app does not compile against v9:\n" + string.Join("\n", errors));
    }

    private static IEnumerable<string> Locations(MigrationResult result) =>
        result.Warnings.Where(static w => w.Contains(".cs:", StringComparison.Ordinal));

    /// <summary>
    /// The documentation's example, as brg's signeringsoppgave-sorm uses it, for both channels: each in its own
    /// try block, with the same local names.
    /// </summary>
    [Fact]
    public void Migration_RewritesTheDocumentedExampleForEmailAndSms()
    {
        var (result, migrated) = Migrate(
            "logic/VarslingService.cs",
            """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;
            using Altinn.App.Core.Models.Notifications.Sms;

            public class VarslingService(IEmailNotificationClient emailNotificationClient, ISmsNotificationClient smsNotificationClient)
            {
                public async Task Start(string reference, string epostAdresse, string smsNummer)
                {
                    try
                    {
                        var order = new EmailNotification
                        {
                            Subject = "Klar til signering",
                            Body = "Meldingen er klar til signering.",
                            SendersReference = reference,
                            Recipients = [new(epostAdresse)],
                        };
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        var orderResult = await emailNotificationClient.Order(order, cts.Token);
                        Console.WriteLine($"Email sent to {order.Recipients[0].EmailAddress} - OrderId={orderResult.OrderId}");
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine(e);
                    }

                    try
                    {
                        var order = new SmsNotification
                        {
                            SenderNumber = "Altinn",
                            Body = "Meldingen er klar til signering.",
                            SendersReference = reference,
                            Recipients = [new("0047" + smsNummer)],
                        };
                        var orderResult = await smsNotificationClient.Order(order, default);
                        Console.WriteLine($"SMS sent to {order.Recipients[0].MobileNumber} - OrderId={orderResult.OrderId}");
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine(e);
                    }
                }
            }
            """
        );

        Assert.Empty(result.Todos);
        Assert.Equal(2, Locations(result).Count());
        Assert.Contains(
            "INotificationOrderClient emailNotificationClient, INotificationOrderClient smsNotificationClient",
            migrated
        );
        Assert.Contains("using Altinn.App.Core.Models.Notifications.Future;", migrated);
        Assert.Contains("IdempotencyId = Guid.NewGuid().ToString(),", migrated);
        Assert.Contains("EmailAddress = epostAdresse,", migrated);
        Assert.Contains("PhoneNumber = \"0047\" + smsNummer,", migrated);
        Assert.Contains("Sender = \"Altinn\",", migrated);
        Assert.Contains("order.Recipient.RecipientEmail!.EmailAddress", migrated);
        Assert.Contains("order.Recipient.RecipientSms!.PhoneNumber", migrated);
        Assert.Contains("orderResult.OrderChainId.ToString()", migrated);
        Assert.Contains("emailNotificationClient.Order(order, cts.Token)", migrated);
        Assert.DoesNotContain("Notifications.Email", migrated);
        Assert.DoesNotContain("Notifications.Sms", migrated);
        AssertCompilesAgainstV9();

        // The rewrite lines point at the calls in the rewritten file.
        var lines = migrated.Split('\n');
        foreach (var rewrite in Locations(result).Where(w => w.Contains(".Order -> ")))
        {
            var line = int.Parse(rewrite.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
            Assert.Contains("Client.Order(order", lines[line - 1]);
        }
    }

    /// <summary>
    /// staf: a field set in the constructor, a List initializer, and a catch for the old exception.
    /// </summary>
    [Fact]
    public void Migration_RewritesFieldsListInitializersAndCatches()
    {
        var (result, migrated) = Migrate(
            "logic/InstantiationProcessor.cs",
            """
            using System;
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class InstantiationProcessor
            {
                private readonly IEmailNotificationClient _emailNotificationClient;

                public InstantiationProcessor(IEmailNotificationClient emailNotificationClient)
                {
                    _emailNotificationClient = emailNotificationClient;
                }

                public async Task DataCreation(string instanceId, string recipientEmail)
                {
                    try
                    {
                        var order = new EmailNotification
                        {
                            Subject = "Du har mottatt en melding i Altinn",
                            Body =
                                "Linje en"
                                + Environment.NewLine
                                + "Linje to",
                            // Sporings-ID
                            SendersReference = instanceId,
                            Recipients = new List<EmailRecipient>
                            {
                                new EmailRecipient(recipientEmail)
                            }
                        };

                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        var orderResult = await _emailNotificationClient.Order(order, cts.Token);
                        Console.WriteLine(orderResult.OrderId);
                    }
                    catch (EmailNotificationException e)
                    {
                        Console.WriteLine(e);
                    }
                }
            }
            """
        );

        Assert.Empty(result.Todos);
        Assert.Contains("private readonly INotificationOrderClient _emailNotificationClient;", migrated);
        Assert.Contains("InstantiationProcessor(INotificationOrderClient emailNotificationClient)", migrated);
        Assert.Contains("catch (NotificationOrderException e)", migrated);
        Assert.DoesNotContain("EmailNotificationException", migrated);
        AssertCompilesAgainstV9();
    }

    /// <summary>
    /// digdir: HTML content and a send time of now, in a file without <c>using System;</c>, and the catch in the
    /// method that calls the one that orders.
    /// </summary>
    [Fact]
    public void Migration_TranslatesContentTypeAndSendTime()
    {
        var (result, migrated) = Migrate(
            "logic/EmailOnSend.cs",
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class EmailOnSend(IEmailNotificationClient emailNotificationClient)
            {
                public async Task End(string instanceId, string email, string body)
                {
                    try
                    {
                        await Send(instanceId, email, body);
                    }
                    catch (EmailNotificationException e)
                    {
                        System.Console.WriteLine(e);
                    }
                }

                private async Task Send(string instanceId, string email, string body)
                {
                    var order = new EmailNotification
                    {
                        Subject = "Søknad mottatt",
                        Body = body,
                        SendersReference = instanceId,
                        ContentType = "Html",
                        RequestedSendTime = System.DateTime.Now,
                        Recipients = [new(email)],
                    };
                    await emailNotificationClient.Order(order, default);
                }
            }
            """
        );

        Assert.Empty(result.Todos);
        Assert.Contains("ContentType = EmailContentType.Html,", migrated);
        Assert.Contains("RequestedSendTime = System.DateTime.UtcNow.AddMinutes(1),", migrated);
        Assert.Contains("IdempotencyId = System.Guid.NewGuid().ToString(),", migrated);
        Assert.Contains("catch (NotificationOrderException e)", migrated);
        AssertCompilesAgainstV9();
    }

    /// <summary>
    /// dpa: the catch filters on the message, whose wording changes. Rewritten, but reported.
    /// </summary>
    [Fact]
    public void Migration_ReportsCatchesThatReadTheMessage()
    {
        var (result, migrated) = Migrate(
            "logic/EmailOnEnd.cs",
            """
            using System;
            using System.Net.Http;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class EmailOnEnd
            {
                private readonly IEmailNotificationClient _emailNotificationClient;

                public EmailOnEnd(IEmailNotificationClient emailNotificationClient) =>
                    _emailNotificationClient = emailNotificationClient;

                public async Task End(string emailAddress)
                {
                    try
                    {
                        var order = new EmailNotification
                        {
                            Subject = "Kvittering",
                            Body = "Takk",
                            SendersReference = "<min-skjema-ref>",
                            Recipients = [new(emailAddress)],
                        };
                        var orderResult = await _emailNotificationClient.Order(order, default);
                    }
                    catch (EmailNotificationException e) when (e.InnerException is HttpRequestException)
                    {
                        if (e.Message.Contains("StatusCode=NotFound"))
                        {
                            Console.WriteLine("Not available locally");
                        }
                    }
                }
            }
            """
        );

        Assert.Contains("catch (NotificationOrderException e) when", migrated);
        Assert.Empty(result.Todos);
        Assert.Contains(result.Findings, static f => f.Code == "csharp.rewrite.notifications.checkMessage");
        Assert.Contains(
            result.Warnings,
            w => w.StartsWith("logic", StringComparison.Ordinal) && w.Contains("catch (EmailNotificationException)")
        );
        AssertCompilesAgainstV9();
    }

    /// <summary>
    /// brg/virksomhetsregistrering: the order is built by a helper with a recipient per signee.
    /// </summary>
    [Fact]
    public void Migration_LeavesOrdersBuiltElsewhereAndReportsThem()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Sms;

            public class SigneeNotificationService(ISmsNotificationClient smsNotificationClient)
            {
                public async Task<string> Notify(List<string> phoneNumbers)
                {
                    var smsNotification = Create(phoneNumbers);
                    var response = await smsNotificationClient.Order(smsNotification, CancellationToken.None);
                    return response.OrderId;
                }

                private static SmsNotification Create(List<string> phoneNumbers) =>
                    new()
                    {
                        SenderNumber = "Altinn",
                        Body = "Til signering",
                        SendersReference = "signing",
                        Recipients = phoneNumbers.Select(p => new SmsRecipient(p)).ToList(),
                    };
            }
            """;
        var (result, migrated) = Migrate("logic/SigneeNotificationService.cs", source);

        Assert.Equal(source, migrated);
        Assert.Single(result.Todos);
        Assert.Contains(
            Locations(result),
            w => w.Contains("SigneeNotificationService.cs:13") && w.Contains("object initializer")
        );
    }

    /// <summary>
    /// digdir/tilgangsoknad-svv: two recipients need two orders. The file is left whole.
    /// </summary>
    [Fact]
    public void Migration_LeavesTheWholeFileWhenOneOrderHasSeveralRecipients()
    {
        const string source = """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class EmailOnSend(IEmailNotificationClient emailNotificationClient)
            {
                public async Task Send(string id, string applicant)
                {
                    var order = new EmailNotification
                    {
                        Subject = "Ny søknad",
                        Body = "Ny søknad",
                        SendersReference = id,
                        Recipients = [new EmailRecipient("a@example.com"), new EmailRecipient("b@example.com")],
                    };
                    await emailNotificationClient.Order(order, default);

                    var receipt = new EmailNotification
                    {
                        Subject = "Kvittering",
                        Body = "Kvittering",
                        SendersReference = id,
                        Recipients = [new(applicant)],
                    };
                    await emailNotificationClient.Order(receipt, default);
                }
            }
            """;
        var (result, migrated) = Migrate("logic/EmailOnSend.cs", source);

        Assert.Equal(source, migrated);
        Assert.Equal(2, result.Findings.Count);
        var summary = Assert.Single(result.Findings, f => f.RequiresManualWork);
        Assert.Equal("csharp.rewrite.notifications.portOrders", summary.Code);
        Assert.Equal(UpgradeFindingKind.Manual, summary.Kind);
        Assert.Equal(
            new UpgradeEvidence("App/logic/EmailOnSend.cs", 16, "IEmailNotificationClient.Order"),
            Assert.Single(summary.Evidence)
        );
        var site = Assert.Single(result.Findings, f => !f.RequiresManualWork);
        Assert.Equal("csharp.rewrite.notifications.portOrders", site.Code);
        Assert.Equal(UpgradeFindingKind.Warning, site.Kind);
        Assert.Equal(
            new UpgradeEvidence("App/logic/EmailOnSend.cs", 16, "IEmailNotificationClient.Order"),
            Assert.Single(site.Evidence)
        );
        Assert.Contains(Locations(result), w => w.Contains("EmailOnSend.cs:16") && w.Contains("2 recipients"));
        Assert.DoesNotContain(Locations(result), w => w.Contains("EmailOnSend.cs:25"));
    }

    [Fact]
    public void Migration_LeavesTheFileWhenAClientIsPassedOn()
    {
        const string source = """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Sender(IEmailNotificationClient emailNotificationClient)
            {
                public Helper Create() => new Helper(emailNotificationClient);
            }

            public class Helper(IEmailNotificationClient client) { }
            """;
        var (result, migrated) = Migrate("logic/Sender.cs", source);

        Assert.Equal(source, migrated);
        Assert.Contains(Locations(result), w => w.Contains("Sender.cs:7") && w.Contains("other than to order"));
    }

    /// <summary>
    /// A catch in the caller would stop seeing the failures without a word.
    /// </summary>
    [Fact]
    public void Migration_ReportsReferencesLeftInOtherFiles()
    {
        _app.Write(
            "logic/Caller.cs",
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Caller(Mailer mailer)
            {
                public async Task Run()
                {
                    try
                    {
                        await mailer.Send("a@example.com");
                    }
                    catch (EmailNotificationException)
                    {
                    }
                }
            }
            """
        );
        var (result, _) = Migrate(
            "logic/Mailer.cs",
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer(IEmailNotificationClient client)
            {
                public async Task Send(string to)
                {
                    var order = new EmailNotification
                    {
                        Subject = "Hei",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [new(to)],
                    };
                    await client.Order(order, default);
                }
            }
            """
        );

        Assert.Contains(
            Locations(result),
            w => w.Contains("Caller.cs:2") && w.Contains("using Altinn.App.Core.Models.Notifications.Email")
        );
        Assert.Contains(Locations(result), w => w.Contains("Caller.cs:12") && w.Contains("EmailNotificationException"));

        // The leftovers are the developer's to remove, so they are the only code that does not compile.
        var errors = SemanticScannerFactory.CompileErrors(AppFolder, _v9Sdk.Value);
        Assert.NotEmpty(errors);
        Assert.All(errors, error => Assert.EndsWith("Caller.cs", error.Location.SourceTree?.FilePath));
    }

    [Fact]
    public void Migration_RenamesNamedArguments()
    {
        var (result, migrated) = Migrate(
            "logic/Mailer.cs",
            """
            using System.Threading;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer(IEmailNotificationClient client)
            {
                public async Task Send(string to, CancellationToken token)
                {
                    var order = new EmailNotification
                    {
                        Subject = "Hei",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [new(to)],
                    };
                    await client.Order(ct: token, emailNotification: order);
                }
            }
            """
        );

        Assert.Empty(result.Todos);
        Assert.Contains("client.Order(cancellationToken: token, request: order)", migrated);
        AssertCompilesAgainstV9();
    }

    [Fact]
    public void Migration_ReplacesAQualifiedExceptionWhole()
    {
        var (result, migrated) = Migrate(
            "logic/Mailer.cs",
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer(IEmailNotificationClient client)
            {
                public async Task Send(string to)
                {
                    try
                    {
                        var order = new EmailNotification
                        {
                            Subject = "Hei",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(to)],
                        };
                        await client.Order(order, default);
                    }
                    catch (Altinn.App.Core.Models.Notifications.Email.EmailNotificationException)
                    {
                    }
                }
            }
            """
        );

        Assert.Empty(result.Todos);
        Assert.Contains("catch (Altinn.App.Core.Models.Notifications.Future.NotificationOrderException)", migrated);
        AssertCompilesAgainstV9();
    }

    /// <summary>
    /// The renamed catch would follow one for the new exception, which C# refuses.
    /// </summary>
    [Fact]
    public void Migration_LeavesTheFileWhenTwoCatchesWouldBecomeOne()
    {
        const string source = """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;
            using Altinn.App.Core.Models.Notifications.Future;

            public class Notifier(IEmailNotificationClient email)
            {
                public async Task Send(string address)
                {
                    try
                    {
                        var mail = new EmailNotification
                        {
                            Subject = "Hei",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(address)],
                        };
                        await email.Order(mail, default);
                    }
                    catch (NotificationOrderException)
                    {
                    }
                    catch (EmailNotificationException)
                    {
                    }
                }
            }
            """;
        var (result, migrated) = Migrate("logic/Notifier.cs", source);

        Assert.Contains(Locations(result), w => w.Contains("Notifier.cs:24") && w.Contains("an earlier catch"));
        Assert.Equal(source, migrated);
    }

    [Fact]
    public void Migration_LeavesRecipientListsThatStartFromOtherRecipients()
    {
        const string source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer(IEmailNotificationClient client)
            {
                public async Task Send(List<EmailRecipient> copies, string to)
                {
                    var order = new EmailNotification
                    {
                        Subject = "Hei",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = new List<EmailRecipient>(copies) { new EmailRecipient(to) },
                    };
                    await client.Order(order, default);
                }
            }
            """;
        var (result, migrated) = Migrate("logic/Mailer.cs", source);

        Assert.Contains(Locations(result), w => w.Contains("Mailer.cs:17") && w.Contains("not written out"));
        Assert.Equal(source, migrated);
    }

    /// <summary>
    /// Other code could order through the property, with nothing in this file to show it.
    /// </summary>
    [Fact]
    public void Migration_LeavesTheFileWhenAClientIsVisibleToOtherCode()
    {
        const string source = """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Sender(IEmailNotificationClient client)
            {
                public IEmailNotificationClient Client { get; } = client;
            }
            """;
        var (result, migrated) = Migrate("logic/Sender.cs", source);

        Assert.Contains(
            Locations(result),
            w => w.Contains("Sender.cs:7") && w.Contains("other code can reach the client")
        );
        Assert.Equal(source, migrated);
    }

    /// <summary>
    /// A test double declares no client member, so only the leftover scan can find it.
    /// </summary>
    [Fact]
    public void Migration_ReportsTypesThatImplementTheOldClients()
    {
        var (result, _) = Migrate(
            "logic/FakeEmail.cs",
            """
            using System.Threading;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class FakeEmail : IEmailNotificationClient
            {
                public Task<EmailOrderResponse> Order(EmailNotification notification, CancellationToken ct) =>
                    Task.FromResult(new EmailOrderResponse("1"));
            }
            """
        );

        Assert.Contains(Locations(result), w => w.Contains("FakeEmail.cs:6") && w.Contains("IEmailNotificationClient"));
        Assert.Contains(Locations(result), w => w.Contains("FakeEmail.cs:4") && w.Contains("using"));
    }

    /// <summary>
    /// Each order differs from the documented shape in one way the migration cannot translate without changing
    /// what is sent or what the code does with the result.
    /// </summary>
    [Theory]
    [InlineData(
        "new(to)",
        "RequestedSendTime = DateTime.UtcNow.AddDays(1),",
        "await client.Order(order, default); return \"\";",
        "RequestedSendTime"
    )]
    [InlineData("new(to)", "ContentType = format,", "await client.Order(order, default); return \"\";", "ContentType")]
    [InlineData(
        "new EmailRecipient(to) { EmailAddress = format }",
        "",
        "await client.Order(order, default); return \"\";",
        "new EmailRecipient(address)"
    )]
    [InlineData(
        "new(to)",
        "",
        "await client.Order(order, default); Console.WriteLine(order.Subject); return \"\";",
        "reads order"
    )]
    [InlineData(
        "new(to)",
        "",
        "var result = await client.Order(order, default); return result;",
        "other than its OrderId"
    )]
    [InlineData("new(to)", "", "return await client.Order(order, default);", "the result is used")]
    public void Migration_LeavesOrdersItCannotTranslate(string recipient, string extra, string call, string reason)
    {
        var source = $$"""
            using System;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer(IEmailNotificationClient client)
            {
                public async Task<object> Send(string to, string format)
                {
                    var order = new EmailNotification
                    {
                        Subject = "Hei",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [{{recipient}}],
                        {{extra}}
                    };
                    {{call}}
                }
            }
            """;
        var (result, migrated) = Migrate("logic/Mailer.cs", source);

        Assert.Contains(Locations(result), w => w.Contains("Mailer.cs:") && w.Contains(reason));
        Assert.Equal(source, migrated);
    }

    /// <summary>
    /// The new recipient has no organization number, so dropping it would send to someone else's phone.
    /// </summary>
    [Fact]
    public void Migration_LeavesSmsRecipientsWithMoreThanANumber()
    {
        const string source = """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Sms;

            public class Texter(ISmsNotificationClient client)
            {
                public async Task Send(string number)
                {
                    var order = new SmsNotification
                    {
                        SenderNumber = "Altinn",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [new SmsRecipient(number, OrganizationNumber: "991825827")],
                    };
                    await client.Order(order, default);
                }
            }
            """;
        var (result, migrated) = Migrate("logic/Texter.cs", source);

        Assert.Contains(
            Locations(result),
            w => w.Contains("Texter.cs:") && w.Contains("new SmsRecipient(mobileNumber)")
        );
        Assert.Equal(source, migrated);
    }

    /// <summary>
    /// The SMS order is in a method declared after the one whose try catches the email exception.
    /// </summary>
    [Fact]
    public void Migration_LeavesACatchThatReachesTheOtherChannelThroughALaterMethod()
    {
        const string source = """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;
            using Altinn.App.Core.Models.Notifications.Sms;

            public class Notifier(IEmailNotificationClient email, ISmsNotificationClient sms)
            {
                public async Task Send(string address, string number)
                {
                    try
                    {
                        var mail = new EmailNotification
                        {
                            Subject = "Hei",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(address)],
                        };
                        await email.Order(mail, default);
                        await SendSms(number);
                    }
                    catch (EmailNotificationException)
                    {
                    }
                }

                private async Task SendSms(string number)
                {
                    var text = new SmsNotification
                    {
                        SenderNumber = "Altinn",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [new(number)],
                    };
                    await sms.Order(text, default);
                }
            }
            """;
        var (result, migrated) = Migrate("logic/Notifier.cs", source);

        Assert.Contains(Locations(result), w => w.Contains("Notifier.cs:22") && w.Contains("both channels"));
        Assert.Equal(source, migrated);
    }

    /// <summary>
    /// Another file orders SMS, and a method there may be what the try reaches. The catch is rewritten, and
    /// listed for the developer to check.
    /// </summary>
    [Fact]
    public void Migration_ListsChannelCatchesInAnAppThatOrdersBothChannels()
    {
        _app.Write(
            "logic/Texter.cs",
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Sms;

            public class Texter(ISmsNotificationClient sms)
            {
                public async Task Send(string number)
                {
                    var text = new SmsNotification
                    {
                        SenderNumber = "Altinn",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [new(number)],
                    };
                    await sms.Order(text, default);
                }
            }
            """
        );
        var (result, migrated) = Migrate(
            "logic/Mailer.cs",
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer(IEmailNotificationClient email)
            {
                public async Task Send(string address)
                {
                    try
                    {
                        var mail = new EmailNotification
                        {
                            Subject = "Hei",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(address)],
                        };
                        await email.Order(mail, default);
                    }
                    catch (EmailNotificationException)
                    {
                    }
                }
            }
            """
        );

        var check = Assert.Single(Locations(result), w => w.Contains("was catch (EmailNotificationException)"));
        var line = int.Parse(check.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("catch (NotificationOrderException)", migrated.Split('\n')[line - 1]);
        AssertCompilesAgainstV9();
    }

    /// <summary>
    /// A file without usings that names the old types in full. The new using goes after the #define, which must
    /// come first.
    /// </summary>
    [Fact]
    public void Migration_AddsTheNewUsingAfterTheFilesHeader()
    {
        var (result, migrated) = Migrate(
            "logic/Mailer.cs",
            """
            #define NOTIFY
            // The mailer.

            namespace Altinn.App;

            public class Mailer(Altinn.App.Core.Features.IEmailNotificationClient client)
            {
                public async System.Threading.Tasks.Task Send(string to)
                {
                    var order = new Altinn.App.Core.Models.Notifications.Email.EmailNotification
                    {
                        Subject = "Hei",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [new(to)],
                    };
                    await client.Order(order, default);
                }
            }
            """
        );

        Assert.Empty(result.Todos);
        Assert.StartsWith("#define NOTIFY", migrated);
        AssertCompilesAgainstV9();
    }

    /// <summary>
    /// v9 previews named the token parameter cancellationToken, so apps on them pass it under that name.
    /// </summary>
    [Fact]
    public void Migration_KeepsACancellationTokenLabel()
    {
        var (result, migrated) = Migrate(
            "logic/Mailer.cs",
            """
            using System.Threading;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer(IEmailNotificationClient client)
            {
                public async Task Send(string to, CancellationToken token)
                {
                    var order = new EmailNotification
                    {
                        Subject = "Hei",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [new(to)],
                    };
                    await client.Order(emailNotification: order, cancellationToken: token);
                }
            }
            """
        );

        Assert.Empty(result.Todos);
        Assert.Contains("client.Order(request: order, cancellationToken: token)", migrated);
        AssertCompilesAgainstV9();
    }

    /// <summary>
    /// The app already orders SMS through the new client, so the renamed email catch may also catch those failures.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Migration_ListsChannelCatchesInAnAppThatAlreadyUsesTheNewClient(bool checksMessage)
    {
        var filter = checksMessage ? " when (error.Message.Contains(\"NotFound\"))" : "";
        var (result, migrated) = Migrate(
            "logic/Notifier.cs",
            $$"""
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;
            using Altinn.App.Core.Models.Notifications.Future;

            public class Notifier(IEmailNotificationClient email, INotificationOrderClient orders)
            {
                public async Task Send(string address, NotificationOrderRequest text)
                {
                    try
                    {
                        var mail = new EmailNotification
                        {
                            Subject = "Hei",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(address)],
                        };
                        await email.Order(mail, default);
                        await orders.Order(text, default);
                    }
                    catch (EmailNotificationException error){{filter}}
                    {
                    }
                }
            }
            """
        );

        var channel = Assert.Single(
            result.Findings,
            static action => action.Code == "csharp.rewrite.notifications.checkChannels" && IsGroupSummary(action)
        );
        if (checksMessage)
        {
            var message = Assert.Single(
                result.Findings,
                static action => action.Code == "csharp.rewrite.notifications.checkMessage" && IsGroupSummary(action)
            );
            Assert.Equal(channel.Evidence, message.Evidence);
        }
        Assert.Equal(
            checksMessage ? 2 : 1,
            Locations(result).Count(w => w.Contains("was catch (EmailNotificationException)"))
        );
        Assert.DoesNotContain("EmailNotificationException", migrated);
        Assert.Contains($"catch (NotificationOrderException error){filter}", migrated);
        var repeated = new CSharpSourceScanner(AppFolder).RunAndApply(scanner =>
            new NotificationClientMigration(scanner).Migrate()
        );
        Assert.Empty(repeated.Findings);
        Assert.Equal(migrated, _app.Read("logic/Notifier.cs"));
        AssertCompilesAgainstV9();
    }

    [Fact]
    public void Migration_ReportsACatchThatReadsTheMessageConditionally()
    {
        var (result, _) = Migrate(
            "logic/Mailer.cs",
            """
            using System;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer(IEmailNotificationClient client)
            {
                public async Task Send(string to)
                {
                    try
                    {
                        var order = new EmailNotification
                        {
                            Subject = "Hei",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(to)],
                        };
                        await client.Order(order, default);
                    }
                    catch (EmailNotificationException e)
                    {
                        if (e?.Message.Contains("StatusCode=NotFound") == true)
                        {
                            Console.WriteLine("Not found");
                        }
                    }
                }
            }
            """
        );

        Assert.Contains(
            Locations(result),
            w => w.Contains("Mailer.cs:") && w.Contains("was catch (EmailNotificationException)")
        );
    }

    [Fact]
    public void Migration_IsCleanWithoutTheOldClients()
    {
        var (result, _) = Migrate(
            "logic/Other.cs",
            """
            public class Other
            {
                public void Order(string what) { }
            }
            """
        );

        Assert.Empty(result.Messages);
    }

    /// <summary>
    /// In v8 the catch saw only email failures, and a failed SMS propagated. Renamed, it catches both.
    /// </summary>
    [Fact]
    public void Migration_ReportsACatchThatWouldAlsoCatchTheOtherChannel()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;
            using Altinn.App.Core.Models.Notifications.Sms;

            public class Notifier(IEmailNotificationClient email, ISmsNotificationClient sms)
            {
                public async Task Send(string address, string number)
                {
                    try
                    {
                        var mail = new EmailNotification
                        {
                            Subject = "Hei",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(address)],
                        };
                        await email.Order(mail, default);
                        var text = new SmsNotification
                        {
                            SenderNumber = "Altinn",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(number)],
                        };
                        await sms.Order(text, default);
                    }
                    catch (EmailNotificationException e)
                    {
                        Console.WriteLine("Email failed: " + e);
                    }
                }
            }
            """;
        var (result, migrated) = Migrate("logic/Notifier.cs", source);

        Assert.True(
            migrated == source || result.Todos.Count > 0,
            "The email catch now also swallows SMS failures, without a to-do:\n" + migrated
        );
    }

    /// <summary>
    /// The second order reads the first one's result and recipient, which the plan allows. Those reads are
    /// inside the second order's initializer, which is replaced whole from its original text.
    /// </summary>
    [Fact]
    public void Migration_RewritesReadsOfAnEarlierOrderInsideALaterOrder()
    {
        var (result, _) = Migrate(
            "logic/Notifier.cs",
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;
            using Altinn.App.Core.Models.Notifications.Sms;

            public class Notifier(IEmailNotificationClient email, ISmsNotificationClient sms)
            {
                public async Task Send(string address, string number)
                {
                    var mail = new EmailNotification
                    {
                        Subject = "Hei",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [new(address)],
                    };
                    var mailResult = await email.Order(mail, default);
                    var text = new SmsNotification
                    {
                        SenderNumber = "Altinn",
                        Body = $"Vi har sendt en e-post til {mail.Recipients[0].EmailAddress}",
                        SendersReference = mailResult.OrderId,
                        Recipients = [new(number)],
                    };
                    await sms.Order(text, default);
                }
            }
            """
        );

        AssertCompilesAgainstV9();
        Assert.Empty(result.Todos);
    }

    /// <summary>
    /// The documented shape with the result's type written out instead of var.
    /// </summary>
    [Fact]
    public void Migration_RewritesAResultDeclaredWithItsType()
    {
        var (result, _) = Migrate(
            "logic/Mailer.cs",
            """
            using System;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer(IEmailNotificationClient client)
            {
                public async Task Send(string to)
                {
                    var order = new EmailNotification
                    {
                        Subject = "Hei",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [new(to)],
                    };
                    EmailOrderResponse orderResult = await client.Order(order, default);
                    Console.WriteLine(orderResult.OrderId);
                }
            }
            """
        );

        AssertCompilesAgainstV9();
        Assert.Empty(result.Todos);
    }

    /// <summary>
    /// The developer opens the file at the line the to-do names, and the file there is the rewritten one.
    /// </summary>
    [Fact]
    public void Migration_PointsTheMessageCheckAtTheCatchInTheRewrittenFile()
    {
        var (result, migrated) = Migrate(
            "logic/Mailer.cs",
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer(IEmailNotificationClient client)
            {
                public async Task Send(string to)
                {
                    try
                    {
                        var order = new EmailNotification
                        {
                            Subject = "Hei",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(to)],
                        };
                        await client.Order(order, default);
                    }
                    catch (EmailNotificationException e) when (e.Message.Contains("StatusCode=NotFound"))
                    {
                    }
                }
            }
            """
        );

        var check = Assert.Single(Locations(result), w => w.Contains("catch ("));
        var line = int.Parse(check.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
        var lines = migrated.Split('\n');
        Assert.Contains("catch (", lines[line - 1]);
        var review = Assert.Single(
            result.Findings,
            static action => action.Code == "csharp.rewrite.notifications.checkMessage" && IsGroupSummary(action)
        );
        Assert.Equal(
            new UpgradeEvidence("App/logic/Mailer.cs", 20, "EmailNotificationException"),
            Assert.Single(review.Evidence)
        );
        var site = Assert.Single(
            result.Findings,
            static action => action.Code == "csharp.rewrite.notifications.checkMessage" && !IsGroupSummary(action)
        );
        Assert.Equal(
            new UpgradeEvidence("App/logic/Mailer.cs", 20, "EmailNotificationException"),
            Assert.Single(site.Evidence)
        );
    }

    /// <summary>
    /// The documented order, with the client kept in a field initialized from a primary constructor parameter.
    /// </summary>
    [Fact]
    public void Migration_RewritesAFieldInitializedFromThePrimaryConstructor()
    {
        var (result, _) = Migrate(
            "logic/Mailer.cs",
            """
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer(IEmailNotificationClient emailNotificationClient)
            {
                private readonly IEmailNotificationClient _emailNotificationClient = emailNotificationClient;

                public async Task Send(string to)
                {
                    var order = new EmailNotification
                    {
                        Subject = "Hei",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [new(to)],
                    };
                    await _emailNotificationClient.Order(order, default);
                }
            }
            """
        );

        Assert.Empty(result.Todos);
        AssertCompilesAgainstV9();
    }

    /// <summary>
    /// The documented order, with the constructor guarding the injected client against null.
    /// </summary>
    [Fact]
    public void Migration_RewritesAClientAssignedWithANullGuard()
    {
        var (result, _) = Migrate(
            "logic/Mailer.cs",
            """
            using System;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer
            {
                private readonly IEmailNotificationClient _emailNotificationClient;

                public Mailer(IEmailNotificationClient emailNotificationClient)
                {
                    _emailNotificationClient =
                        emailNotificationClient ?? throw new ArgumentNullException(nameof(emailNotificationClient));
                }

                public async Task Send(string to)
                {
                    var order = new EmailNotification
                    {
                        Subject = "Hei",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [new(to)],
                    };
                    await _emailNotificationClient.Order(order, default);
                }
            }
            """
        );

        Assert.Empty(result.Todos);
        AssertCompilesAgainstV9();
    }

    /// <summary>
    /// The other half of a partial class orders through the private field, with a target-typed order that names
    /// none of the old types.
    /// </summary>
    [Fact]
    public void Migration_ReportsOrdersInAnotherPartOfAPartialClass()
    {
        _app.Write(
            "logic/Mailer.Send.cs",
            """
            using System.Threading.Tasks;

            public partial class Mailer
            {
                public async Task Send(string to)
                {
                    await _client.Order(new() { Subject = "Hei", Body = "Hei", SendersReference = "ref", Recipients = [new(to)] }, default);
                }
            }
            """
        );
        var (result, _) = Migrate(
            "logic/Mailer.cs",
            """
            using Altinn.App.Core.Features;

            public partial class Mailer
            {
                private readonly IEmailNotificationClient _client;

                public Mailer(IEmailNotificationClient client)
                {
                    _client = client;
                }
            }
            """
        );

        var errors = SemanticScannerFactory.CompileErrors(AppFolder, _v9Sdk.Value);
        Assert.True(
            errors.Count == 0 || result.Todos.Count > 0,
            "The migration reports nothing, and the app does not compile:\n" + string.Join("\n", errors)
        );
    }

    /// <summary>
    /// A using inside a namespace block may name the old namespace relative to it.
    /// </summary>
    [Fact]
    public void Migration_RemovesARelativeImportOfAnOldNamespace()
    {
        var (result, migrated) = Migrate(
            "logic/Mailer.cs",
            """
            namespace Altinn.App
            {
                using System.Threading.Tasks;
                using Core.Features;
                using Core.Models.Notifications.Email;

                public class Mailer(IEmailNotificationClient client)
                {
                    public async Task Send(string to)
                    {
                        var order = new EmailNotification
                        {
                            Subject = "Hei",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(to)],
                        };
                        await client.Order(order, default);
                    }
                }
            }
            """
        );

        Assert.Empty(result.Todos);
        Assert.DoesNotContain("Notifications.Email", migrated);
        AssertCompilesAgainstV9();
    }

    /// <summary>
    /// The try orders email directly and reaches the SMS order through a method that calls the one that orders,
    /// or through a lambda. In v8 the email catch let the SMS failures through; renamed, it catches them.
    /// </summary>
    [Theory]
    [InlineData("await NotifyByPhone(number);")]
    [InlineData("await textLater();")]
    public void Migration_ReportsACatchThatReachesTheOtherChannelIndirectly(string smsCall)
    {
        var source = $$"""
            using System;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;
            using Altinn.App.Core.Models.Notifications.Sms;

            public class Notifier(IEmailNotificationClient email, ISmsNotificationClient sms)
            {
                public async Task Send(string address, string number)
                {
                    Func<Task> textLater = async () =>
                    {
                        var later = new SmsNotification
                        {
                            SenderNumber = "Altinn",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(number)],
                        };
                        await sms.Order(later, default);
                    };
                    try
                    {
                        var mail = new EmailNotification
                        {
                            Subject = "Hei",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(address)],
                        };
                        await email.Order(mail, default);
                        {{smsCall}}
                    }
                    catch (EmailNotificationException e)
                    {
                        Console.WriteLine("Email failed: " + e);
                    }
                }

                private Task NotifyByPhone(string number) => SendSms(number);

                private async Task SendSms(string number)
                {
                    var text = new SmsNotification
                    {
                        SenderNumber = "Altinn",
                        Body = "Hei",
                        SendersReference = "ref",
                        Recipients = [new(number)],
                    };
                    await sms.Order(text, default);
                }
            }
            """;
        var (result, migrated) = Migrate("logic/Notifier.cs", source);

        Assert.True(
            migrated == source || result.Findings.Any(IsChannelCheck),
            "The email catch now also swallows SMS failures, without a warning:\n" + migrated
        );
    }

    /// <summary>
    /// The try orders only email here, and the SMS catch is for the texter in another file. In v8 an email
    /// failure went past it; renamed, the catch swallows it.
    /// </summary>
    [Fact]
    public void Migration_ReportsACatchForTheChannelTheTryDoesNotOrder()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;
            using Altinn.App.Core.Models.Notifications.Sms;

            public class Mailer(IEmailNotificationClient email, ITexter texter)
            {
                public async Task Send(string address, string number)
                {
                    try
                    {
                        var mail = new EmailNotification
                        {
                            Subject = "Hei",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [new(address)],
                        };
                        await email.Order(mail, default);
                        await texter.Send(number);
                    }
                    catch (SmsNotificationException e)
                    {
                        Console.WriteLine("SMS failed: " + e);
                    }
                }
            }

            public interface ITexter
            {
                Task Send(string number);
            }
            """;
        var (result, migrated) = Migrate("logic/Mailer.cs", source);

        Assert.True(
            migrated == source || result.Findings.Any(IsChannelCheck),
            "The SMS catch now also swallows email failures, without a warning:\n" + migrated
        );
    }

    /// <summary>
    /// A receipt is ordered inside a lambda that builds the main order's body. Both orders have the documented
    /// shape, and the inner call sits inside the outer order, which Apply replaces whole.
    /// </summary>
    [Fact]
    public void Migration_HandlesAnOrderInsideAnotherOrdersInitializer()
    {
        (MigrationResult Result, string Migrated)? outcome = null;
        var exception = Record.Exception(() =>
            outcome = Migrate(
                "logic/Mailer.cs",
                """
                using System;
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models.Notifications.Email;

                public class Mailer(IEmailNotificationClient client)
                {
                    public async Task Send(string to)
                    {
                        var order = new EmailNotification
                        {
                            Subject = "Hei",
                            Body = await Compose(async () =>
                            {
                                var receipt = new EmailNotification
                                {
                                    Subject = "Kvittering",
                                    Body = "Hei",
                                    SendersReference = "receipt",
                                    Recipients = [new(to)],
                                };
                                await client.Order(receipt, default);
                                return "Hei";
                            }),
                            SendersReference = "ref",
                            Recipients = [new(to)],
                        };
                        await client.Order(order, default);
                    }

                    private static Task<string> Compose(Func<Task<string>> body) => body();
                }
                """
            )
        );

        Assert.Null(exception);
        Assert.NotNull(outcome);
        Assert.Contains(
            Locations(outcome.Value.Result),
            w => w.Contains("Mailer.cs:") && w.Contains("inside another order's values")
        );
        Assert.Contains("new EmailNotification", outcome.Value.Migrated);
    }
}
