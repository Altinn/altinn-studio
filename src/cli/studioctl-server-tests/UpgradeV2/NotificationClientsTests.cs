using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.UpgradeV2;

public sealed class NotificationClientsTests
{
    private const string Id = "csharp.notificationClients";
    private const string Path = "App/logic/Mailer.cs";

    // The new client and its models, which v8 has as well as v9.
    private const string Future = """
        namespace Altinn.App.Core.Features
        {
            using System.Threading;
            using System.Threading.Tasks;
            using Altinn.App.Core.Models.Notifications.Future;

            public interface INotificationOrderClient
            {
                Task<NotificationOrderResponse> Order(NotificationOrderRequest request, CancellationToken cancellationToken);
            }
        }

        namespace Altinn.App.Core.Models.Notifications.Future
        {
            using System;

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
        """;

    // v8's old clients, beside the new one.
    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                Future
                    + """

                    namespace Altinn.App.Core.Features
                    {
                        using System.Threading;
                        using System.Threading.Tasks;
                        using Altinn.App.Core.Models.Notifications.Email;
                        using Altinn.App.Core.Models.Notifications.Sms;

                        public interface IEmailNotificationClient
                        {
                            Task<EmailOrderResponse> Order(EmailNotification emailNotification, CancellationToken ct);
                        }

                        public interface ISmsNotificationClient
                        {
                            Task<SmsOrderResponse> Order(SmsNotification smsNotification, CancellationToken ct);
                        }
                    }

                    namespace Altinn.App.Core.Models.Notifications.Email
                    {
                        using System;
                        using System.Collections.Generic;

                        public sealed record EmailNotification
                        {
                            public required string Subject { get; init; }
                            public required string Body { get; init; }
                            public required string SendersReference { get; init; }
                            public required IReadOnlyList<EmailRecipient> Recipients { get; init; }
                            public string ContentType { get; init; } = "Plain";
                            public DateTime? RequestedSendTime { get; init; }
                        }

                        public sealed record EmailRecipient(string EmailAddress);

                        public sealed record EmailOrderResponse(string OrderId);

                        public sealed class EmailNotificationException : Exception { }
                    }

                    namespace Altinn.App.Core.Models.Notifications.Sms
                    {
                        using System;
                        using System.Collections.Generic;

                        public sealed record SmsNotification
                        {
                            public required string SenderNumber { get; init; }
                            public required string Body { get; init; }
                            public required string SendersReference { get; init; }
                            public required IReadOnlyList<SmsRecipient> Recipients { get; init; }
                            public DateTime? RequestedSendTime { get; init; }
                        }

                        public sealed record SmsRecipient(
                            string MobileNumber,
                            string? OrganisationNumber = null,
                            string? NationalIdentityNumber = null
                        );

                        public sealed record SmsOrderResponse(string OrderId);

                        public sealed class SmsNotificationException : Exception { }
                    }
                    """
            )
        )
    );

    // What v9 has: the new client alone.
    private static readonly Lazy<CSharpProject> _v9 = new(() => TestProject.Referencing(("Altinn.App.Core", Future)));

    private static Task<UpgradeRun> Run(TestApp app, bool compiled)
    {
        var snapshot = UpgradeRun.Snapshot(app);
        return UpgradeRun.Of(
            compiled ? snapshot.Given(V8Project.Value, _v8.Value) : snapshot,
            new NotificationClients()
        );
    }

    private static TestApp App(string code) => TestApp.Empty().WithFile(Path, code);

    // The errors of the code of the app against v9, other than those of the files given.
    private static List<Diagnostic> ErrorsAgainstV9(UpgradeRun run, params string[] except)
    {
        var trees = run
            .Result.Find(new FilePattern("App/**/*.cs"))
            .Where(file => !except.Contains(file.Path.Value))
            .Select(file =>
                CSharpSyntaxTree.ParseText(
                    run.Text(file.Path.Value),
                    path: file.Path.Value,
                    cancellationToken: TestContext.Current.CancellationToken
                )
            );
        return
        [
            .. UpgradedApp
                .Compile(_v9.Value.WithoutCode, trees)
                .GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error),
        ];
    }

    private static void AssertCompilesAgainstV9(UpgradeRun run) => Assert.Empty(ErrorsAgainstV9(run));

    private static Finding Single(UpgradeRun run, string code) =>
        Assert.Single(run.Step(Id).Findings, finding => finding.Code == code);

    private static string Order(string channel, string recipient) =>
        channel == "email"
            ? $$"""
                new EmailNotification
                        {
                            Subject = "Hei",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [{{recipient}}],
                        }
                """
            : $$"""
                new SmsNotification
                        {
                            SenderNumber = "Altinn",
                            Body = "Hei",
                            SendersReference = "ref",
                            Recipients = [{{recipient}}],
                        }
                """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovesTheDocumentedOrderToTheNewClient(bool compiled)
    {
        var run = await Run(
            App(
                """
                using System;
                using System.Threading;
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models.Notifications.Email;

                public class Mailer(IEmailNotificationClient emailNotificationClient)
                {
                    public async Task Send(string reference, string address)
                    {
                        try
                        {
                            var order = new EmailNotification
                            {
                                Subject = "Klar til signering",
                                Body = "Meldingen er klar til signering.",
                                SendersReference = reference,
                                Recipients = [new(address)],
                            };
                            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                            var orderResult = await emailNotificationClient.Order(order, cts.Token);
                            Console.WriteLine($"Sent to {order.Recipients[0].EmailAddress}, {orderResult.OrderId}");
                        }
                        catch (Exception e)
                        {
                            Console.WriteLine(e);
                        }
                    }
                }
                """
            ),
            compiled
        );

        Assert.Equal(
            """
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Future;

            public class Mailer(INotificationOrderClient emailNotificationClient)
            {
                public async Task Send(string reference, string address)
                {
                    try
                    {
                        var order = new NotificationOrderRequest
                        {
                            IdempotencyId = Guid.NewGuid().ToString(),
                            SendersReference = reference,
                            RequestedSendTime = DateTime.UtcNow.AddMinutes(1),
                            Recipient = new NotificationRecipient
                            {
                                RecipientEmail = new RecipientEmail
                                {
                                    EmailAddress = address,
                                    Settings = new EmailSendingOptions
                                    {
                                        Subject = "Klar til signering",
                                        Body = "Meldingen er klar til signering.",
                                    },
                                },
                            },
                        };
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        var orderResult = await emailNotificationClient.Order(order, cts.Token);
                        Console.WriteLine($"Sent to {order.Recipient.RecipientEmail!.EmailAddress}, {orderResult.OrderChainId.ToString()}");
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine(e);
                    }
                }
            }
            """,
            run.Text(Path)
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.notifications.moveOrders", finding.Code);
        Assert.Equal(FindingKind.Changed, finding.Kind);
        Assert.Equal([new Evidence(AppPath.Parse(Path), 21, "IEmailNotificationClient.Order")], finding.Evidence);
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovesAnSmsOrderAndAFieldSetInTheConstructor(bool compiled)
    {
        var run = await Run(
            App(
                $$"""
                using System;
                using System.Collections.Generic;
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models.Notifications.Sms;

                public class Texter
                {
                    private readonly ISmsNotificationClient _client;

                    public Texter(ISmsNotificationClient client)
                    {
                        _client = client ?? throw new ArgumentNullException(nameof(client));
                    }

                    public async Task Send(string number)
                    {
                        try
                        {
                            var text = new SmsNotification
                            {
                                SenderNumber = "Altinn",
                                Body = "Hei",
                                SendersReference = "ref",
                                Recipients = new List<SmsRecipient> { new SmsRecipient("0047" + number) },
                            };
                            await _client.Order(text, default);
                        }
                        catch (SmsNotificationException e)
                        {
                            Console.WriteLine(e);
                        }
                    }
                }
                """
            ),
            compiled
        );

        var text = run.Text(Path);
        Assert.Contains("private readonly INotificationOrderClient _client;", text, StringComparison.Ordinal);
        Assert.Contains("public Texter(INotificationOrderClient client)", text, StringComparison.Ordinal);
        Assert.Contains("PhoneNumber = \"0047\" + number,", text, StringComparison.Ordinal);
        Assert.Contains("Sender = \"Altinn\",", text, StringComparison.Ordinal);
        Assert.Contains("catch (NotificationOrderException e)", text, StringComparison.Ordinal);
        Assert.Equal(
            ["csharp.rewrite.notifications.moveOrders"],
            run.Step(Id).Findings.Select(finding => finding.Code)
        );
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TranslatesContentTypeAndSendTimeAndTheCatchOfTheCaller(bool compiled)
    {
        var run = await Run(
            App(
                """
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models.Notifications.Email;

                public class Mailer(IEmailNotificationClient emailNotificationClient)
                {
                    public async Task End(string id, string email, string body)
                    {
                        try
                        {
                            await Send(id, email, body);
                        }
                        catch (EmailNotificationException e)
                        {
                            System.Console.WriteLine(e);
                        }
                    }

                    private async Task Send(string id, string email, string body)
                    {
                        var order = new EmailNotification
                        {
                            Subject = "Søknad mottatt",
                            Body = body,
                            SendersReference = id,
                            ContentType = "Html",
                            RequestedSendTime = System.DateTime.Now,
                            Recipients = [new(email)],
                        };
                        await emailNotificationClient.Order(order, default);
                    }
                }
                """
            ),
            compiled
        );

        var text = run.Text(Path);
        Assert.Contains("ContentType = EmailContentType.Html,", text, StringComparison.Ordinal);
        Assert.Contains("RequestedSendTime = DateTime.UtcNow.AddMinutes(1),", text, StringComparison.Ordinal);
        Assert.Contains("IdempotencyId = Guid.NewGuid().ToString(),", text, StringComparison.Ordinal);
        Assert.Contains("catch (NotificationOrderException e)", text, StringComparison.Ordinal);
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsACatchThatReadsTheMessage(bool compiled)
    {
        var run = await Run(
            App(
                $$"""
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
                            var order = {{Order("email", "new(to)")}};
                            await client.Order(order, default);
                        }
                        catch (EmailNotificationException e) when (e.Message.Contains("StatusCode=NotFound"))
                        {
                        }
                    }
                }
                """
            ),
            compiled
        );

        Assert.Contains("catch (NotificationOrderException e) when", run.Text(Path), StringComparison.Ordinal);
        var check = Single(run, "csharp.rewrite.notifications.checkMessage");
        Assert.Equal(FindingKind.Manual, check.Kind);
        Assert.Equal([new Evidence(AppPath.Parse(Path), 21, "EmailNotificationException")], check.Evidence);
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenamesNamedArguments(bool compiled)
    {
        var run = await Run(
            App(
                $$"""
                using System.Threading;
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models.Notifications.Email;

                public class Mailer(IEmailNotificationClient client)
                {
                    public async Task Send(string to, CancellationToken token)
                    {
                        var order = {{Order("email", "new(to)")}};
                        await client.Order(ct: token, emailNotification: order);
                    }
                }
                """
            ),
            compiled
        );

        Assert.Contains(
            "client.Order(cancellationToken: token, request: order)",
            run.Text(Path),
            StringComparison.Ordinal
        );
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RewritesReadsOfAnEarlierOrderInALaterOneAndATypedResult(bool compiled)
    {
        var run = await Run(
            App(
                $$"""
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models.Notifications.Email;
                using Altinn.App.Core.Models.Notifications.Sms;

                public class Notifier(IEmailNotificationClient email, ISmsNotificationClient sms)
                {
                    public async Task Send(string address, string number)
                    {
                        var mail = {{Order("email", "new(address)")}};
                        EmailOrderResponse mailResult = await email.Order(mail, default);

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
            ),
            compiled
        );

        var text = run.Text(Path);
        Assert.Contains("NotificationOrderResponse mailResult", text, StringComparison.Ordinal);
        Assert.Contains("{mail.Recipient.RecipientEmail!.EmailAddress}", text, StringComparison.Ordinal);
        Assert.Contains("SendersReference = mailResult.OrderChainId.ToString(),", text, StringComparison.Ordinal);
        Assert.Equal(2, run.Step(Id).Findings.Count);
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovesOrdersInAFileThatImportsTheNamespacesFromItsNamespaceWithTheProject(bool compiled)
    {
        var run = await Run(
            App(
                $$"""
                namespace Altinn.App
                {
                    using System.Threading.Tasks;
                    using Core.Features;
                    using Core.Models.Notifications.Email;

                    public class Mailer(IEmailNotificationClient client)
                    {
                        public async Task Send(string to)
                        {
                            var order = {{Order("email", "new(to)")}};
                            await client.Order(order, default);
                        }
                    }
                }
                """
            ),
            compiled
        );

        var text = run.Text(Path);
        if (compiled)
        {
            Assert.DoesNotContain("Notifications.Email", text, StringComparison.Ordinal);
            Assert.Contains("    using Altinn.App.Core.Models.Notifications.Future;\n", text, StringComparison.Ordinal);
            AssertCompilesAgainstV9(run);
        }
        else
        {
            // Without the project a name is taken for the library's only where its namespace is imported in full.
            Assert.Empty(run.Step(Id).ChangedFiles);
            Assert.All(
                run.Step(Id).Findings,
                finding => Assert.Equal("csharp.rewrite.notifications.removeReferences", finding.Code)
            );
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddsTheImportAfterWhatHeadsAFileWithoutImports(bool compiled)
    {
        var run = await Run(
            App(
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
            ),
            compiled
        );

        var text = run.Text(Path);
        Assert.StartsWith(
            "#define NOTIFY\n// The mailer.\n\nusing Altinn.App.Core.Models.Notifications.Future;\nnamespace Altinn.App;",
            text,
            StringComparison.Ordinal
        );
        Assert.Contains("Altinn.App.Core.Features.INotificationOrderClient client", text, StringComparison.Ordinal);
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChecksTheCatchesOfAnAppThatOrdersBothChannels(bool compiled)
    {
        const string texter = "App/logic/Texter.cs";
        var run = await Run(
            App(
                    $$"""
                    using System.Threading.Tasks;
                    using Altinn.App.Core.Features;
                    using Altinn.App.Core.Models.Notifications.Email;

                    public class Mailer(IEmailNotificationClient email)
                    {
                        public async Task Send(string address)
                        {
                            try
                            {
                                var mail = {{Order("email", "new(address)")}};
                                await email.Order(mail, default);
                            }
                            catch (EmailNotificationException)
                            {
                            }
                        }
                    }
                    """
                )
                .WithFile(
                    texter,
                    $$"""
                    using System.Threading.Tasks;
                    using Altinn.App.Core.Features;
                    using Altinn.App.Core.Models.Notifications.Sms;

                    public class Texter(ISmsNotificationClient sms)
                    {
                        public async Task Send(string number)
                        {
                            var text = {{Order("sms", "new(number)")}};
                            await sms.Order(text, default);
                        }
                    }
                    """
                ),
            compiled
        );

        var check = Single(run, "csharp.rewrite.notifications.checkChannels");
        Assert.Equal([new Evidence(AppPath.Parse(Path), 20, "EmailNotificationException")], check.Evidence);
        Assert.Contains("catch (NotificationOrderException)", run.Text(Path), StringComparison.Ordinal);
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChecksTheCatchesOfAnAppThatUsesTheNewClient(bool compiled)
    {
        var run = await Run(
            App(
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
                            var mail = {{Order("email", "new(address)")}};
                            await email.Order(mail, default);
                            await orders.Order(text, default);
                        }
                        catch (EmailNotificationException error) when (error.Message.Contains("NotFound"))
                        {
                        }
                    }
                }
                """
            ),
            compiled
        );

        Assert.Equal(FindingKind.Manual, Single(run, "csharp.rewrite.notifications.checkChannels").Kind);
        Assert.Equal(FindingKind.Manual, Single(run, "csharp.rewrite.notifications.checkMessage").Kind);
        var text = run.Text(Path);
        Assert.Contains("catch (NotificationOrderException error) when", text, StringComparison.Ordinal);
        Assert.Single(text.Split("using Altinn.App.Core.Models.Notifications.Future;")[1..]);
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacesAQualifiedExceptionWhole(bool compiled)
    {
        var run = await Run(
            App(
                $$"""
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models.Notifications.Email;

                public class Mailer(IEmailNotificationClient client)
                {
                    public async Task Send(string to)
                    {
                        try
                        {
                            var order = {{Order("email", "new(to)")}};
                            await client.Order(order, default);
                        }
                        catch (Altinn.App.Core.Models.Notifications.Email.EmailNotificationException)
                        {
                        }
                    }
                }
                """
            ),
            compiled
        );

        Assert.Contains(
            "catch (Altinn.App.Core.Models.Notifications.Future.NotificationOrderException)",
            run.Text(Path),
            StringComparison.Ordinal
        );
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsReferencesLeftInOtherFiles(bool compiled)
    {
        const string caller = "App/logic/Caller.cs";
        var run = await Run(
            App(
                    $$"""
                    using System.Threading.Tasks;
                    using Altinn.App.Core.Features;
                    using Altinn.App.Core.Models.Notifications.Email;

                    public class Mailer(IEmailNotificationClient client)
                    {
                        public async Task Send(string to)
                        {
                            var order = {{Order("email", "new(to)")}};
                            await client.Order(order, default);
                        }
                    }
                    """
                )
                .WithFile(
                    caller,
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
                ),
            compiled
        );

        Assert.Equal(
            [
                new Evidence(AppPath.Parse(caller), 2, "using Altinn.App.Core.Models.Notifications.Email"),
                new Evidence(AppPath.Parse(caller), 12, "EmailNotificationException"),
            ],
            run.Step(Id)
                .Findings.Where(finding => finding.Code == "csharp.rewrite.notifications.removeReferences")
                .Select(finding => finding.Evidence.Single())
        );
        Assert.All(ErrorsAgainstV9(run), error => Assert.Equal(caller, error.Location.SourceTree?.FilePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsATypeThatImplementsAnOldClient(bool compiled)
    {
        var code = """
            using System.Threading;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class FakeEmail : IEmailNotificationClient
            {
                public Task<EmailOrderResponse> Order(EmailNotification notification, CancellationToken ct) =>
                    Task.FromResult(new EmailOrderResponse("1"));
            }
            """;

        var run = await Run(App(code), compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Equal(
            [
                ("using Altinn.App.Core.Models.Notifications.Email", 4),
                ("IEmailNotificationClient", 6),
                ("EmailOrderResponse", 8),
                ("EmailNotification", 8),
                ("EmailOrderResponse", 9),
            ],
            run.Step(Id).Findings.Select(finding => (finding.Evidence.Single().Symbol, finding.Evidence.Single().Line))
        );
    }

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
    [InlineData("new(to), new(format)", "", "await client.Order(order, default); return \"\";", "2 recipients")]
    [InlineData("new(to)", "", "await client.Order(order, default, true); return \"\";", "does not pass an order")]
    public async Task LeavesAFileWithAnOrderItCannotTranslate(
        string recipient,
        string extra,
        string call,
        string reason
    )
    {
        var code = $$"""
            using System;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;

            public class Mailer(IEmailNotificationClient client)
            {
                public async Task<object> Send(string to, string format)
                {
                    var receipt = {{Order("email", "new(to)")}};
                    await client.Order(receipt, default);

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

        var run = await Run(App(code), compiled: false);

        Assert.Equal(code, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.notifications.portOrders", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
        Assert.Contains(reason, finding.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "Recipients = [new SmsRecipient(number, OrganisationNumber: \"991825827\")],",
        "new SmsRecipient(mobileNumber)"
    )]
    [InlineData("Recipients = numbers.Select(n => new SmsRecipient(n)).ToList(),", "not written out")]
    public async Task LeavesAnSmsOrderItCannotTranslate(string recipients, string reason)
    {
        var code = $$"""
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Sms;

            public class Texter(ISmsNotificationClient client)
            {
                public async Task Send(string number, List<string> numbers)
                {
                    var order = new SmsNotification
                    {
                        SenderNumber = "Altinn",
                        Body = "Hei",
                        SendersReference = "ref",
                        {{recipients}}
                    };
                    await client.Order(order, default);
                }
            }
            """;

        var run = await Run(App(code), compiled: true);

        Assert.Equal(code, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Contains(reason, finding.Message, StringComparison.Ordinal);
        Assert.Equal([new Evidence(AppPath.Parse(Path), 18, "ISmsNotificationClient.Order")], finding.Evidence);
    }

    [Theory]
    [InlineData(
        """
            public class Sender(IEmailNotificationClient client)
            {
                public IEmailNotificationClient Client { get; } = client;
            }
            """,
        "other code can reach the client"
    )]
    [InlineData(
        """
            public class Sender(IEmailNotificationClient client)
            {
                public Helper Create() => new Helper(client);
            }

            public class Helper(IEmailNotificationClient client) { }
            """,
        "uses client other than to order"
    )]
    [InlineData(
        """
            public partial class Sender
            {
                private readonly IEmailNotificationClient _client;

                public Sender(IEmailNotificationClient client)
                {
                    _client = client;
                }
            }
            """,
        "the class is partial"
    )]
    public async Task LeavesAFileWhoseClientOtherCodeMayUse(string code, string reason)
    {
        code =
            """
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models.Notifications.Email;

                """ + code;

        var run = await Run(App(code), compiled: false);

        Assert.Equal(code, run.Text(Path));
        Assert.Contains(
            run.Step(Id).Findings,
            finding =>
                finding.Code == "csharp.rewrite.notifications.portOrders"
                && finding.Message.Contains(reason, StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData(
        """
                        catch (NotificationOrderException)
                        {
                        }
                        catch (EmailNotificationException)
                        {
                        }
            """,
        "",
        "an earlier catch"
    )]
    [InlineData(
        """
                        catch (EmailNotificationException)
                        {
                        }
            """,
        "await SendSms(number);",
        "would catch both channels"
    )]
    public async Task LeavesAFileWithACatchThatWouldChangeWhatItCatches(string catches, string more, string reason)
    {
        var code = $$"""
            using System.Threading.Tasks;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Models.Notifications.Email;
            using Altinn.App.Core.Models.Notifications.Future;
            using Altinn.App.Core.Models.Notifications.Sms;

            public class Notifier(IEmailNotificationClient email, ISmsNotificationClient sms)
            {
                public async Task Send(string address, string number)
                {
                    try
                    {
                        var mail = {{Order("email", "new(address)")}};
                        await email.Order(mail, default);
                        {{more}}
                    }
            {{catches}}
                }

                private async Task SendSms(string number)
                {
                    var text = {{Order("sms", "new(number)")}};
                    await sms.Order(text, default);
                }
            }
            """;

        var run = await Run(App(code), compiled: false);

        Assert.Equal(code, run.Text(Path));
        Assert.Contains(reason, Assert.Single(run.Step(Id).Findings).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("await NotifyByPhone(number);")]
    [InlineData("await textLater();")]
    public async Task ChecksACatchThatMayReachTheOtherChannel(string smsCall)
    {
        var run = await Run(
            App(
                $$"""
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
                            var later = {{Order("sms", "new(number)")}};
                            await sms.Order(later, default);
                        };
                        try
                        {
                            var mail = {{Order("email", "new(address)")}};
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
                        var text = {{Order("sms", "new(number)")}};
                        await sms.Order(text, default);
                    }
                }
                """
            ),
            compiled: false
        );

        Assert.Equal(FindingKind.Manual, Single(run, "csharp.rewrite.notifications.checkChannels").Kind);
        AssertCompilesAgainstV9(run);
    }

    [Fact]
    public async Task LeavesAFileWithAnOrderInsideTheValuesOfAnother()
    {
        var code = """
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
            """;

        var run = await Run(App(code), compiled: false);

        Assert.Equal(code, run.Text(Path));
        Assert.Contains(
            "inside another order's values",
            Assert.Single(run.Step(Id).Findings).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task LeavesAClientOfAnotherNameWithoutTheProject()
    {
        var code = """
            using System.Threading.Tasks;

            public class Mailer(IEmailNotificationClient client)
            {
                public Task Send(EmailNotification order) => client.Order(order, default);
            }
            """;

        var run = await Run(App(code), compiled: false);

        Assert.Equal(code, run.Text(Path));
        Assert.All(
            run.Step(Id).Findings,
            finding => Assert.Equal("csharp.rewrite.notifications.removeReferences", finding.Code)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesTheAppsOwnTypesOfTheNames(bool compiled)
    {
        var code = """
            using System.Threading;
            using System.Threading.Tasks;

            public interface IEmailNotificationClient
            {
                Task Order(EmailNotification order, CancellationToken token);
            }

            public sealed record EmailNotification(string To);

            public class Mailer(IEmailNotificationClient client)
            {
                public async Task Send(string to)
                {
                    var order = new EmailNotification(to);
                    await client.Order(order, default);
                }
            }
            """;

        var run = await Run(App(code), compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesOrdersBuiltElsewhereAndReportsThem(bool compiled)
    {
        const string code = """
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

        var run = await Run(App(code), compiled);

        Assert.Equal(code, run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.notifications.portOrders", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Contains("object initializer", finding.Message, StringComparison.Ordinal);
        Assert.Equal(13, finding.Evidence.Single().Line);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeepsACancellationTokenArgumentLabel(bool compiled)
    {
        var run = await Run(
            App(
                $$"""
                using System.Threading;
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models.Notifications.Email;

                public class Mailer(IEmailNotificationClient client)
                {
                    public async Task Send(string to, CancellationToken token)
                    {
                        var order = {{Order("email", "new(to)")}};
                        await client.Order(emailNotification: order, cancellationToken: token);
                    }
                }
                """
            ),
            compiled
        );

        Assert.Contains(
            "client.Order(request: order, cancellationToken: token)",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(run.Step(Id).Findings, finding => finding.Kind == FindingKind.Manual);
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChecksOnlyChannelsWhenCatchInAppUsingNewClientDoesNotReadMessage(bool compiled)
    {
        var run = await Run(
            App(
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
                            var mail = {{Order("email", "new(address)")}};
                            await email.Order(mail, default);
                            await orders.Order(text, default);
                        }
                        catch (EmailNotificationException error)
                        {
                        }
                    }
                }
                """
            ),
            compiled
        );

        Assert.Equal(FindingKind.Manual, Single(run, "csharp.rewrite.notifications.checkChannels").Kind);
        Assert.DoesNotContain(
            run.Step(Id).Findings,
            finding => finding.Code == "csharp.rewrite.notifications.checkMessage"
        );
        Assert.Contains("catch (NotificationOrderException error)", run.Text(Path), StringComparison.Ordinal);
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsACatchThatReadsTheMessageConditionally(bool compiled)
    {
        var run = await Run(
            App(
                $$"""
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
                            var order = {{Order("email", "new(to)")}};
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
            ),
            compiled
        );

        var check = Single(run, "csharp.rewrite.notifications.checkMessage");
        Assert.Equal(FindingKind.Manual, check.Kind);
        Assert.Equal(21, check.Evidence.Single().Line);
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsOrLeavesACatchThatWouldAlsoCatchTheOtherChannelDirectly(bool compiled)
    {
        var code = $$"""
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
                        var mail = {{Order("email", "new(address)")}};
                        await email.Order(mail, default);
                        var text = {{Order("sms", "new(number)")}};
                        await sms.Order(text, default);
                    }
                    catch (EmailNotificationException e)
                    {
                        Console.WriteLine("Email failed: " + e);
                    }
                }
            }
            """;

        var run = await Run(App(code), compiled);

        Assert.True(
            run.Text(Path) == code || run.Step(Id).Findings.Any(finding => finding.Kind == FindingKind.Manual),
            "The email catch now also swallows SMS failures without a manual finding."
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RewritesAFieldInitializedFromThePrimaryConstructor(bool compiled)
    {
        var run = await Run(
            App(
                $$"""
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models.Notifications.Email;

                public class Mailer(IEmailNotificationClient emailNotificationClient)
                {
                    private readonly IEmailNotificationClient _emailNotificationClient = emailNotificationClient;

                    public async Task Send(string to)
                    {
                        var order = {{Order("email", "new(to)")}};
                        await _emailNotificationClient.Order(order, default);
                    }
                }
                """
            ),
            compiled
        );

        Assert.DoesNotContain(run.Step(Id).Findings, finding => finding.Kind == FindingKind.Manual);
        Assert.Contains(
            "private readonly INotificationOrderClient _emailNotificationClient = emailNotificationClient;",
            run.Text(Path),
            StringComparison.Ordinal
        );
        AssertCompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportsOrLeavesACatchForTheChannelTheTryDoesNotOrder(bool compiled)
    {
        var code = $$"""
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
                        var mail = {{Order("email", "new(address)")}};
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

        var run = await Run(App(code), compiled);

        Assert.True(
            run.Text(Path) == code || run.Step(Id).Findings.Any(finding => finding.Kind == FindingKind.Manual),
            "The SMS catch now also swallows email failures without a manual finding."
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RewritesOrdersAndReportsLeftoverReferencesInTheSameFile(bool compiled)
    {
        var run = await Run(
            App(
                $$"""
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models.Notifications.Email;

                public class Mailer(IEmailNotificationClient client)
                {
                    public async Task Send(string to)
                    {
                        var order = {{Order("email", "new(to)")}};
                        await client.Order(order, default);
                    }

                    private static void Log(EmailNotificationException error) { }
                }
                """
            ),
            compiled
        );

        var text = run.Text(Path);
        Assert.Contains("public class Mailer(INotificationOrderClient client)", text, StringComparison.Ordinal);
        Assert.Contains("new NotificationOrderRequest", text, StringComparison.Ordinal);
        Assert.Contains("using Altinn.App.Core.Models.Notifications.Future;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Notifications.Email", text, StringComparison.Ordinal);
        Assert.Equal(FindingKind.Changed, Single(run, "csharp.rewrite.notifications.moveOrders").Kind);
        var leftover = Single(run, "csharp.rewrite.notifications.removeReferences");
        Assert.Equal(FindingKind.Manual, leftover.Kind);
        Assert.Equal([new Evidence(AppPath.Parse(Path), 19, "EmailNotificationException")], leftover.Evidence);
        var error = Assert.Single(ErrorsAgainstV9(run));
        Assert.Equal("CS0246", error.Id);
        Assert.Contains(
            "EmailNotificationException",
            error.GetMessage(System.Globalization.CultureInfo.InvariantCulture),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QualifiesGuidWhenAMemberShadowsIt(bool compiled)
    {
        var run = await Run(
            App(
                $$"""
                using System.Threading.Tasks;
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models.Notifications.Email;

                public class Mailer(IEmailNotificationClient client)
                {
                    private string Guid => "ref";

                    public async Task Send(string to)
                    {
                        var order = {{Order("email", "new(to)")}};
                        await client.Order(order, default);
                    }
                }
                """
            ),
            compiled
        );

        Assert.Contains(
            "IdempotencyId = global::System.Guid.NewGuid().ToString(),",
            run.Text(Path),
            StringComparison.Ordinal
        );
        AssertCompilesAgainstV9(run);
    }
}
