using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class CorrespondenceApisTests
{
    private const string Id = "csharp.correspondenceApis";
    private const string Path = "App/logic/Send.cs";
    private const string Authentication = "CorrespondenceAuthenticationMethod";

    // The Correspondence API as v8 and v9 have it, with what the tests use. Early versions of v8 do not have the
    // authentication method.
    private static string Library(bool v9, bool authentication = true)
    {
        string v8 = v9 ? "" : "#define V8\n";
        string method = authentication ? "#define AUTHENTICATION\n" : "";
        return v8
            + method
            + """
                using System;
                using System.Collections.Generic;
                using System.IO;
                using System.Threading.Tasks;
                using Altinn.App.Core.Features.Correspondence.Models;

                #if AUTHENTICATION
                namespace Altinn.App.Core.Features
                {
                    public sealed record CorrespondenceAuthenticationMethod
                    {
                        public static CorrespondenceAuthenticationMethod Default() => new();
                        public static CorrespondenceAuthenticationMethod Custom(Func<Task<string>> tokenFactory) => new();
                    }
                }
                #endif

                namespace Altinn.App.Core.Internal.Data
                {
                    public interface IDataClient
                    {
                        Task<byte[]> GetDataBytes(string id);
                        Task<Stream> GetBinaryData(string id);
                    }
                }

                namespace Altinn.App.Core.Features.Correspondence.Models
                {
                #if V8
                    public enum CorrespondenceAuthorisation { Maskinporten }
                #endif

                    public sealed record CorrespondenceRequest
                    {
                        public string? SendersReference { get; init; }
                #if V8
                        public string? Sender { get; init; }
                        public DateTimeOffset? AllowSystemDeleteAfter { get; init; }
                #endif
                    }

                    public sealed record CorrespondenceNotification
                    {
                        public string? SmsBody { get; init; }
                #if V8
                        public DateTimeOffset? RequestedSendTime { get; init; }
                        public string? CustomRecipient { get; init; }
                #else
                        public IReadOnlyList<string>? CustomRecipients { get; init; }
                #endif
                    }

                    public sealed record CorrespondenceAttachment
                    {
                        public string? Filename { get; init; }
                #if V8
                        public int DataLocationType { get; init; }
                #endif
                    }

                    public sealed record SendCorrespondencePayload
                    {
                #if V8
                        public SendCorrespondencePayload(CorrespondenceRequest request, CorrespondenceAuthorisation authorisation) { }
                        public SendCorrespondencePayload(CorrespondenceRequest request, Func<Task<string>> accessTokenFactory) { }
                #endif
                #if AUTHENTICATION
                        public SendCorrespondencePayload(
                            CorrespondenceRequest request,
                            Altinn.App.Core.Features.CorrespondenceAuthenticationMethod authenticationMethod
                        ) { }
                #endif
                    }
                }

                namespace Altinn.App.Core.Features.Correspondence.Builder
                {
                #if V8
                    public interface ICorrespondenceRequestBuilder
                    {
                        ICorrespondenceRequestBuilderSender WithResourceId(string resourceId);
                    }

                    public interface ICorrespondenceRequestBuilderSender : ICorrespondenceRequestBuilderSendersReference
                    {
                        ICorrespondenceRequestBuilderSendersReference WithSender(string sender);
                    }
                #else
                    public interface ICorrespondenceRequestBuilder
                    {
                        ICorrespondenceRequestBuilderSendersReference WithResourceId(string resourceId);
                    }
                #endif

                    public interface ICorrespondenceRequestBuilderSendersReference
                    {
                        ICorrespondenceRequestBuilderEnd WithSendersReference(string reference);
                    }

                    public interface ICorrespondenceRequestBuilderEnd
                    {
                #if V8
                        ICorrespondenceRequestBuilderEnd WithAllowSystemDeleteAfter(DateTimeOffset allowSystemDeleteAfter);
                #endif
                        CorrespondenceRequest Build();
                    }

                    public static class CorrespondenceRequestBuilder
                    {
                        public static ICorrespondenceRequestBuilder Create() => throw new NotSupportedException();
                    }

                    public interface ICorrespondenceAttachmentBuilder
                    {
                        ICorrespondenceAttachmentBuilder WithData(Stream data);
                #if V8
                        ICorrespondenceAttachmentBuilder WithData(ReadOnlyMemory<byte> data);
                #endif
                        CorrespondenceAttachment Build();
                    }

                    public static class CorrespondenceAttachmentBuilder
                    {
                        public static ICorrespondenceAttachmentBuilder Create() => throw new NotSupportedException();
                    }
                }
                """;
    }

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(("Altinn.App.Core", Library(v9: false)))
    );

    private static readonly Lazy<CSharpProject> _earlyV8 = new(() =>
        TestProject.Referencing(("Altinn.App.Core", Library(v9: false, authentication: false)))
    );

    private static readonly Lazy<CSharpProject> _v9 = new(() =>
        TestProject.Referencing(("Altinn.App.Core", Library(v9: true)))
    );

    private const string Usings = """
        using System;
        using System.IO;
        using System.Text;
        using System.Threading.Tasks;
        using Altinn.App.Core.Features.Correspondence.Builder;
        using Altinn.App.Core.Features.Correspondence.Models;
        using Altinn.App.Core.Internal.Data;

        """;

    private static Task<UpgradeRun> Run(string code, bool compiled, CSharpProject? project = null) =>
        Run(TestApp.Empty().WithFile(Path, code), compiled, project);

    private static Task<UpgradeRun> Run(TestApp app, bool compiled, CSharpProject? project = null) =>
        UpgradeRun.Of(V8App.Snapshot(app, compiled, () => project ?? _v8.Value), new CorrespondenceApis());

    private static void CompilesAgainstV9(UpgradeRun run, string path = Path) =>
        UpgradedApp.AssertCompiles(run, _v9.Value.WithoutCode, [path], CSharpDocument.WithoutProject);

    private static List<string> Codes(UpgradeRun run) =>
        [.. run.Step(Id).Findings.Select(finding => $"{finding.Code}:{finding.Evidence[0].Line}")];

    [Fact]
    public async Task RecognizesRequestThroughAGlobalAliasOutsideTheApp()
    {
        var project = _v8.Value.WithLinkedSource(
            "global using Request = Altinn.App.Core.Features.Correspondence.Models.CorrespondenceRequest;"
        );

        var run = await Run(
            """class Send { Request Build() => new Request { Sender = "org", SendersReference = "ref" }; }""",
            compiled: true,
            project
        );

        Assert.DoesNotContain("Sender =", run.Text(Path), StringComparison.Ordinal);
        Assert.Contains("SendersReference =", run.Text(Path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovesTheBuilderCallsV8DidNotSendAndKeepsTheRestOfTheChain(bool compiled)
    {
        var run = await Run(
            Usings
                + """
                public class Send
                {
                    public CorrespondenceRequest Build(DateTimeOffset deleteAfter) =>
                        CorrespondenceRequestBuilder
                            .Create()
                            .WithResourceId("resource")
                            .WithSender("991825827") // the org
                            .WithSendersReference("ref")
                            .WithAllowSystemDeleteAfter(deleteAfter) // until then
                            .Build();

                    public void Statements(string sender)
                    {
                        var builder = CorrespondenceRequestBuilder.Create().WithResourceId("resource");
                        builder.WithSender(sender);
                        builder.WithSender(sender.Trim()).WithSendersReference("ref");
                    }

                    public void Last(ICorrespondenceRequestBuilderEnd end, DateTimeOffset at)
                    {
                        end.Build();
                        end
                            .Build();
                        CorrespondenceRequestBuilder
                            .Create()
                            .WithResourceId("resource")
                            .WithAllowSystemDeleteAfter(at); // until then
                    }
                }
                """,
            compiled
        );

        Assert.Equal(
            Usings
                + """
                public class Send
                {
                    public CorrespondenceRequest Build(DateTimeOffset deleteAfter) =>
                        CorrespondenceRequestBuilder
                            .Create()
                            .WithResourceId("resource") // the org
                            .WithSendersReference("ref") // until then
                            .Build();

                    public void Statements(string sender)
                    {
                        var builder = CorrespondenceRequestBuilder.Create().WithResourceId("resource");
                        builder.WithSendersReference("ref");
                    }

                    public void Last(ICorrespondenceRequestBuilderEnd end, DateTimeOffset at)
                    {
                        end.Build();
                        end
                            .Build();
                        CorrespondenceRequestBuilder
                            .Create()
                            .WithResourceId("resource"); // until then
                    }
                }
                """,
            run.Text(Path)
        );
        CompilesAgainstV9(run);
        var findings = run.Step(Id).Findings;
        Assert.All(findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.Equal([14, 16, 22, 23, 34], findings.Select(finding => finding.Evidence[0].Line).Order());
        Assert.Contains("includes a call", findings.Single(finding => finding.Evidence[0].Line == 23).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesACallThatCannotBeRemovedWhereItIsToAPerson(bool compiled)
    {
        string code =
            Usings
            + """
                public class Send
                {
                    private ICorrespondenceRequestBuilderEnd? _end;

                    public object Arrow(string sender) =>
                        CorrespondenceRequestBuilder.Create().WithResourceId("resource").WithSender(sender);

                    public void NullConditional(DateTimeOffset at) => _end?.WithAllowSystemDeleteAfter(at);
                }
                """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Equal(
            ["csharp.rewrite.reviewCorrespondence:13", "csharp.rewrite.reviewCorrespondence:15"],
            Codes(run).Order()
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesBuildersOfTheApp(bool compiled)
    {
        string code =
            Usings
            + """
                public class Letter
                {
                    public Letter WithSender(string sender) => this;
                    public Letter WithData(byte[] data) => this;
                    public static Letter Create() => new();
                }

                public class Send
                {
                    public void Run(byte[] data)
                    {
                        var letter = Letter.Create();
                        letter.WithSender("org");
                        Letter.Create().WithSender("org").WithData(data);
                    }
                }
                """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovesThePropertiesV8DidNotSendAndGivesTheNotificationAListOfRecipients(bool compiled)
    {
        var run = await Run(
            Usings
                + """
                public class Send
                {
                    public CorrespondenceRequest Request(DateTimeOffset at) =>
                        new CorrespondenceRequest
                        {
                            Sender = "991825827",
                            SendersReference = "ref",
                            AllowSystemDeleteAfter = at,
                        };

                    public CorrespondenceNotification Notification(DateTimeOffset at)
                    {
                        CorrespondenceNotification notification = new()
                        {
                            SmsBody = "sms",
                            RequestedSendTime = at,
                            CustomRecipient = "recipient", // the one
                        };
                        return notification;
                    }

                    public CorrespondenceAttachment Attachment() => new CorrespondenceAttachment { DataLocationType = 1 };
                }
                """,
            compiled
        );

        Assert.Equal(
            Usings
                + """
                public class Send
                {
                    public CorrespondenceRequest Request(DateTimeOffset at) =>
                        new CorrespondenceRequest
                        {
                            SendersReference = "ref",
                        };

                    public CorrespondenceNotification Notification(DateTimeOffset at)
                    {
                        CorrespondenceNotification notification = new()
                        {
                            SmsBody = "sms",
                            CustomRecipients = ["recipient"], // the one
                        };
                        return notification;
                    }

                    public CorrespondenceAttachment Attachment() => new CorrespondenceAttachment();
                }
                """,
            run.Text(Path)
        );
        CompilesAgainstV9(run);
        Assert.Equal(5, run.Step(Id).Findings.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesPropertiesOfTypesOfTheApp(bool compiled)
    {
        string code = """
            using System;
            using Altinn.App.Core.Features.Correspondence.Models;

            namespace Mine
            {
                public class EmailNotification
                {
                    public DateTime RequestedSendTime { get; set; }
                }

                public class CorrespondenceRequest
                {
                    public string? Sender { get; set; }
                }

                public class Send
                {
                    public object Email() => new EmailNotification { RequestedSendTime = DateTime.Now };

                    public object Own() => new CorrespondenceRequest { Sender = "me" };
                }
            }
            """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GivesAPayloadTheAuthenticationMethodV9Takes(bool compiled)
    {
        var run = await Run(
            Usings
                + """
                public class Send
                {
                    public SendCorrespondencePayload Default(CorrespondenceRequest request) =>
                        new SendCorrespondencePayload(request, CorrespondenceAuthorisation.Maskinporten);

                    public SendCorrespondencePayload Custom(CorrespondenceRequest request) =>
                        new SendCorrespondencePayload(
                            request,
                            () => Task.FromResult("token")
                        );
                }
                """,
            compiled
        );

        // Without the project, the file does not write the name alone, so it is written with its namespace.
        var authentication = compiled ? Authentication : "Altinn.App.Core.Features." + Authentication;
        Assert.Equal(
            Usings
                + $$"""
                public class Send
                {
                    public SendCorrespondencePayload Default(CorrespondenceRequest request) =>
                        new SendCorrespondencePayload(request, {{authentication}}.Default());

                    public SendCorrespondencePayload Custom(CorrespondenceRequest request) =>
                        new SendCorrespondencePayload(
                            request,
                            {{authentication}}.Custom(() => Task.FromResult("token"))
                        );
                }
                """,
            run.Text(Path)
        );
        CompilesAgainstV9(run);
        Assert.Contains("instances.write", run.Step(Id).Findings[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NamesTheAuthenticationMethodWithoutItsNamespaceWhereTheFileImportsItOnlyWithTheProject(
        bool compiled
    )
    {
        var run = await Run(
            Usings
                + """
                using Altinn.App.Core.Features;

                public class Send
                {
                    public SendCorrespondencePayload Default(CorrespondenceRequest request) =>
                        new(request, CorrespondenceAuthorisation.Maskinporten);
                }
                """,
            compiled
        );

        Assert.Contains(
            $"new(request, {(compiled ? "" : "Altinn.App.Core.Features.")}CorrespondenceAuthenticationMethod.Default());",
            run.Text(Path),
            StringComparison.Ordinal
        );
        CompilesAgainstV9(run);
    }

    [Fact]
    public async Task WithAnEarlyV8ProjectThatLacksTheAuthenticationMethodNamesItAsV9HasIt()
    {
        var run = await Run(
            Usings
                + """
                using Altinn.App.Core.Features;

                public class Send
                {
                    public SendCorrespondencePayload Default(CorrespondenceRequest request) =>
                        new SendCorrespondencePayload(request, CorrespondenceAuthorisation.Maskinporten);
                }
                """,
            compiled: true,
            _earlyV8.Value
        );

        Assert.Contains(
            $"new SendCorrespondencePayload(request, {Authentication}.Default())",
            run.Text(Path),
            StringComparison.Ordinal
        );
        CompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenamesTheStepForTheSender(bool compiled)
    {
        var run = await Run(
            Usings
                + """
                public class Steps
                {
                    private ICorrespondenceRequestBuilderSender? _step;

                    public Altinn.App.Core.Features.Correspondence.Builder.ICorrespondenceRequestBuilderSender Start() =>
                        _step = CorrespondenceRequestBuilder.Create().WithResourceId("resource");
                }
                """,
            compiled
        );

        Assert.Contains(
            "private ICorrespondenceRequestBuilderSendersReference? _step;",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "Builder.ICorrespondenceRequestBuilderSendersReference Start()",
            run.Text(Path),
            StringComparison.Ordinal
        );
        CompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WrapsBytesGivenToWithDataInAStreamAndLeavesStreams(bool compiled)
    {
        var run = await Run(
            Usings
                + """
                public class Attach(IDataClient dataClient)
                {
                    public async Task Run(byte[] raw, Stream open, string text)
                    {
                        CorrespondenceAttachmentBuilder.Create().WithData(raw);
                        CorrespondenceAttachmentBuilder.Create().WithData(Encoding.UTF8.GetBytes(text));
                        CorrespondenceAttachmentBuilder.Create().WithData(Convert.FromBase64String(text));
                        CorrespondenceAttachmentBuilder.Create().WithData("literal"u8.ToArray());
                        var bytes = await dataClient.GetDataBytes("id");
                        CorrespondenceAttachmentBuilder.Create().WithData(bytes);
                        var attachment = CorrespondenceAttachmentBuilder.Create();
                        attachment.WithData(await dataClient.GetDataBytes("id"));

                        CorrespondenceAttachmentBuilder.Create().WithData(open);
                        CorrespondenceAttachmentBuilder.Create().WithData(new MemoryStream(raw));
                        CorrespondenceAttachmentBuilder.Create().WithData(await dataClient.GetBinaryData("id"));
                    }
                }
                """,
            compiled
        );

        Assert.Equal(
            Usings
                + """
                public class Attach(IDataClient dataClient)
                {
                    public async Task Run(byte[] raw, Stream open, string text)
                    {
                        CorrespondenceAttachmentBuilder.Create().WithData(new MemoryStream(raw));
                        CorrespondenceAttachmentBuilder.Create().WithData(new MemoryStream(Encoding.UTF8.GetBytes(text)));
                        CorrespondenceAttachmentBuilder.Create().WithData(new MemoryStream(Convert.FromBase64String(text)));
                        CorrespondenceAttachmentBuilder.Create().WithData(new MemoryStream("literal"u8.ToArray()));
                        var bytes = await dataClient.GetDataBytes("id");
                        CorrespondenceAttachmentBuilder.Create().WithData(new MemoryStream(bytes));
                        var attachment = CorrespondenceAttachmentBuilder.Create();
                        attachment.WithData(new MemoryStream(await dataClient.GetDataBytes("id")));

                        CorrespondenceAttachmentBuilder.Create().WithData(open);
                        CorrespondenceAttachmentBuilder.Create().WithData(new MemoryStream(raw));
                        CorrespondenceAttachmentBuilder.Create().WithData(await dataClient.GetBinaryData("id"));
                    }
                }
                """,
            run.Text(Path)
        );
        CompilesAgainstV9(run);
        Assert.Equal(6, run.Step(Id).Findings.Count(finding => finding.Kind == FindingKind.Changed));
    }

    [Fact]
    public async Task WithoutTheProjectWritesTheStreamWithItsNamespaceWhereTheFileDoesNotImportIt()
    {
        var run = await Run(
            """
            using Altinn.App.Core.Features.Correspondence.Builder;

            public class Attach
            {
                public void Run(byte[] raw) => CorrespondenceAttachmentBuilder.Create().WithData(raw);
            }
            """,
            compiled: false
        );

        Assert.Contains("WithData(new System.IO.MemoryStream(raw))", run.Text(Path), StringComparison.Ordinal);
        CompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesDataItCannotWrapToAPerson(bool compiled)
    {
        string code =
            Usings
            + """
                public record Vedlegg(string Navn, ReadOnlyMemory<byte> Innhold);

                public class Attach
                {
                    public void Run(Vedlegg vedlegg, Func<object> payload)
                    {
                        CorrespondenceAttachmentBuilder.Create().WithData(vedlegg.Innhold);
                        CorrespondenceAttachmentBuilder.Create().WithData(new ReadOnlyMemory<byte>([1]));
                        var unknown = payload();
                        CorrespondenceAttachmentBuilder.Create().WithData((dynamic)unknown);
                    }
                }
                """;

        var run = await Run(code, compiled);

        Assert.Equal(code, run.Text(Path));
        var findings = run.Step(Id).Findings;
        Assert.All(findings, finding => Assert.Equal(FindingKind.Manual, finding.Kind));
        Assert.Equal([14, 15, 17], findings.Select(finding => finding.Evidence[0].Line).Order());
        Assert.Contains(
            "ReadOnlyMemory<byte>",
            findings.Single(finding => finding.Evidence[0].Line == 15).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task WithTheProjectKnowsBytesThatAreDeclaredElsewhere()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/models/Holder.cs", "public class Holder { public byte[] Payload { get; } = []; }")
            .WithFile(
                Path,
                Usings
                    + """
                    public class Attach
                    {
                        public void Run(Holder holder) => CorrespondenceAttachmentBuilder.Create().WithData(holder.Payload);
                    }
                    """
            );

        var syntax = await Run(app, compiled: false);
        var compiled = await Run(app, compiled: true);

        Assert.Equal(FindingKind.Manual, Assert.Single(syntax.Step(Id).Findings).Kind);
        Assert.Contains("WithData(new MemoryStream(holder.Payload))", compiled.Text(Path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeepsTheLineEndingsOfTheFile()
    {
        var run = await Run(
            (
                Usings
                + """
                public class Send
                {
                    public CorrespondenceRequest Build() =>
                        CorrespondenceRequestBuilder
                            .Create()
                            .WithResourceId("resource")
                            .WithSender("org")
                            .WithSendersReference("ref")
                            .Build();
                }
                """
            ).ReplaceLineEndings("\r\n"),
            compiled: true
        );

        Assert.Contains(
            ".WithResourceId(\"resource\")\r\n            .WithSendersReference(\"ref\")\r\n",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.DoesNotMatch("[^\r]\n", run.Text(Path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithDataUsesEachFilesOwnScopeWhenTheSameNameHasDifferentTypesAcrossFiles(bool compiled)
    {
        const string fileA = "App/logic/A.cs";
        const string fileB = "App/logic/B.cs";
        var app = TestApp
            .Empty()
            .WithFile(
                fileA,
                Usings
                    + """
                    public class A
                    {
                        public void Send(byte[] payload) => CorrespondenceAttachmentBuilder.Create().WithData(payload);
                    }
                    """
            )
            .WithFile(
                fileB,
                Usings
                    + """
                    public class B
                    {
                        public void Send(Stream payload) => CorrespondenceAttachmentBuilder.Create().WithData(payload);
                    }
                    """
            );

        var run = await Run(app, compiled);

        Assert.Contains(
            $"WithData(new {(compiled ? "" : "System.IO.")}MemoryStream(payload))",
            run.Text(fileA),
            StringComparison.Ordinal
        );
        Assert.Contains("WithData(payload)", run.Text(fileB), StringComparison.Ordinal);
        Assert.DoesNotContain("MemoryStream(payload)", run.Text(fileB), StringComparison.Ordinal);
        Assert.DoesNotContain(run.Step(Id).Findings, finding => finding.Kind == FindingKind.Manual);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithDataReportsAnAmbiguousOutOfScopeMemberInsteadOfGuessing(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/models/A.cs", "public record VedleggA(byte[] Innhold);\n")
            .WithFile("App/models/B.cs", "using System.IO;\npublic record VedleggB(Stream Innhold);\n")
            .WithFile(
                Path,
                Usings
                    + """
                    public class Send
                    {
                        public void Attach(dynamic vedlegg) => CorrespondenceAttachmentBuilder.Create().WithData(vedlegg.Innhold);
                    }
                    """
            );

        var run = await Run(app, compiled);

        Assert.Contains("WithData(vedlegg.Innhold)", run.Text(Path), StringComparison.Ordinal);
        Assert.DoesNotContain("new MemoryStream(", run.Text(Path), StringComparison.Ordinal);
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(FindingKind.Manual, finding.Kind);
    }

    [Fact]
    public async Task WithTheProjectLeavesAStreamPassedThroughAVarVariableAloneSilently()
    {
        var code =
            Usings
            + """
                public class Attach
                {
                    public void Send(ICorrespondenceAttachmentBuilder builder, Stream payload)
                    {
                        var data = payload;
                        builder.WithData(data);
                    }
                }
                """;

        var run = await Run(code, compiled: true);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QualifiesCorrespondenceAuthenticationMethodWhenAMemberShadowsIt(bool compiled)
    {
        var run = await Run(
            """
            using Altinn.App.Core.Features.Correspondence.Models;

            public class Client
            {
                public string CorrespondenceAuthenticationMethod => "custom";

                public SendCorrespondencePayload Send(CorrespondenceRequest request) =>
                    new SendCorrespondencePayload(request, CorrespondenceAuthorisation.Maskinporten);
            }
            """,
            compiled
        );

        Assert.Contains(
            "(request, Altinn.App.Core.Features.CorrespondenceAuthenticationMethod.Default())",
            run.Text(Path),
            StringComparison.Ordinal
        );
        CompilesAgainstV9(run);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeepsCommentsAtTheEndOfRemovedBuilderCalls(bool compiled)
    {
        var run = await Run(
            Usings
                + """
                public class Send
                {
                    public CorrespondenceRequest MovedToPreviousLine(DateTimeOffset deleteAfter) =>
                        CorrespondenceRequestBuilder
                            .Create()
                            .WithResourceId("resource")
                            .WithSendersReference("ref") 
                            .WithAllowSystemDeleteAfter(deleteAfter) // TODO: confirm this date
                            .Build();

                    public CorrespondenceRequest KeepsCommentOnBothLines(DateTimeOffset deleteAfter) =>
                        CorrespondenceRequestBuilder
                            .Create()
                            .WithResourceId("resource") // keep resource
                            .WithSender("991825827") // keep sender note
                            .WithSendersReference("ref") // keep ref
                            .WithAllowSystemDeleteAfter(deleteAfter)
                            .Build();
                }
                """,
            compiled
        );

        Assert.Equal(
            Usings
                + """
                public class Send
                {
                    public CorrespondenceRequest MovedToPreviousLine(DateTimeOffset deleteAfter) =>
                        CorrespondenceRequestBuilder
                            .Create()
                            .WithResourceId("resource")
                            .WithSendersReference("ref") // TODO: confirm this date
                            .Build();

                    public CorrespondenceRequest KeepsCommentOnBothLines(DateTimeOffset deleteAfter) =>
                        CorrespondenceRequestBuilder
                            .Create()
                            .WithResourceId("resource") // keep resource
                            // keep sender note
                            .WithSendersReference("ref") // keep ref
                            .Build();
                }
                """,
            run.Text(Path)
        );
        CompilesAgainstV9(run);
    }
}
