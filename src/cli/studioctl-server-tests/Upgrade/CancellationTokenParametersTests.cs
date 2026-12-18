using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

public sealed class CancellationTokenParametersTests
{
    private const string Id = "csharp.cancellationTokenParameters";
    private const string Path = "App/logic/Payment.cs";

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                #nullable enable
                using System.Threading.Tasks;
                using Altinn.App.Core.Features.Payment.Models;
                using Altinn.Platform.Storage.Interface.Models;

                namespace Altinn.Platform.Storage.Interface.Models
                {
                    public class Instance { }
                }

                namespace Altinn.App.Core.Features.Payment.Models
                {
                    public class OrderDetails { }

                    public class PaymentDetails { }

                    public class PaymentInformation { }

                    public enum PaymentStatus { Created, Paid }
                }

                namespace Altinn.App.Core.Features.Payment.Processors
                {
                    public interface IPaymentProcessor
                    {
                        string PaymentProcessorId { get; }

                        Task<PaymentDetails> StartPayment(Instance instance, OrderDetails orderDetails, string? language);

                        Task<bool> TerminatePayment(Instance instance, PaymentInformation paymentInformation);

                        Task<(PaymentStatus status, PaymentDetails paymentDetails)> GetPaymentStatus(
                            Instance instance,
                            string paymentId,
                            decimal expectedTotalIncVat,
                            string? language
                        );
                    }
                }

                namespace Altinn.App.Core.Features.Payment
                {
                    public interface IOrderDetailsCalculator
                    {
                        Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language);
                    }
                }
                """
            )
        )
    );

    private const string Usings = """
        #nullable enable
        using System;
        using System.Threading.Tasks;
        using Altinn.App.Core.Features.Payment;
        using Altinn.App.Core.Features.Payment.Models;
        using Altinn.App.Core.Features.Payment.Processors;
        using Altinn.Platform.Storage.Interface.Models;

        """;

    private const string Processor = """
        public class MyPaymentProcessor : IPaymentProcessor
        {
            public string PaymentProcessorId => "mine";

            public Task<PaymentDetails> StartPayment(Instance instance, OrderDetails orderDetails, string? language) =>
                throw new NotImplementedException();

            public Task<bool> TerminatePayment(Instance instance, PaymentInformation paymentInformation) =>
                throw new NotImplementedException();

            public Task<(PaymentStatus status, PaymentDetails paymentDetails)> GetPaymentStatus(Instance instance, string paymentId, decimal expectedTotalIncVat, string? language) =>
                throw new NotImplementedException();
        }
        """;

    private const string Calculator = """
        public class MyCalculator : IOrderDetailsCalculator
        {
            public string MethodName => nameof(CalculateOrderDetails);

            public Task<OrderDetails> Calculate(Instance instance) => CalculateOrderDetails(instance, null);

            public Task<OrderDetails> CalculateOrderDetails(Instance instance, String? language) =>
                throw new NotImplementedException();
        }
        """;

    private const string Token = "CancellationToken cancellationToken";

    // Without the project, the token is written with its namespace where the file writes no CancellationToken alone.
    private static string TokenWritten(bool compiled) => compiled ? Token : "System.Threading." + Token;

    private static Task<UpgradeRun> Run(TestApp app, bool compiled) =>
        UpgradeRun.Of(V8App.Snapshot(app, compiled, () => _v8.Value), new CancellationTokenParameters());

    private static TestApp App(string code, string path = Path) => TestApp.Empty().WithFile(path, Usings + code);

    [Fact]
    public async Task AddsTheTokenWhenALinkedPartialDeclarationListsTheInterface()
    {
        var project = _v8.Value.WithLinkedSource(
            Usings + "public partial class MyCalculator : IOrderDetailsCalculator { }"
        );
        var app = App(
            Calculator.Replace(
                "class MyCalculator : IOrderDetailsCalculator",
                "partial class MyCalculator",
                StringComparison.Ordinal
            )
        );

        var run = await UpgradeRun.Of(V8App.Snapshot(app, true, () => project), new CancellationTokenParameters());

        Assert.Contains(
            "String? language, CancellationToken cancellationToken = default)",
            run.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddsTheTokenToEveryChangedMethod(bool compiled)
    {
        var app = App(Processor).WithFile("App/logic/Calculator.cs", Usings + Calculator);

        var run = await Run(app, compiled);

        Assert.Equal(
            Usings
                + Processor
                    .Replace(
                        "string? language)",
                        $"string? language, {TokenWritten(compiled)} = default)",
                        StringComparison.Ordinal
                    )
                    .Replace(
                        "PaymentInformation paymentInformation)",
                        $"PaymentInformation paymentInformation, {TokenWritten(compiled)} = default)",
                        StringComparison.Ordinal
                    ),
            run.Text(Path)
        );
        Assert.Contains(
            $"String? language, {TokenWritten(compiled)} = default)",
            run.Text("App/logic/Calculator.cs"),
            StringComparison.Ordinal
        );
        var findings = run.Step(Id).Findings;
        Assert.Equal(4, findings.Count);
        Assert.All(findings, finding => Assert.Equal("csharp.rewrite.cancellation.addParameter", finding.Code));
        Assert.All(findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.Contains(
            new Evidence(AppPath.Parse(Path), 12, "MyPaymentProcessor.StartPayment"),
            findings.SelectMany(f => f.Evidence)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WritesTheTokenByItsNameWhereTheCodeImportsItOnlyWithTheProject(bool compiled)
    {
        var run = await Run(App("using System.Threading;\n" + Calculator), compiled);

        Assert.Contains(
            $"String? language, {TokenWritten(compiled)} = default)",
            run.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddsTheTokenWithoutADefaultToAnExplicitImplementation(bool compiled)
    {
        var run = await Run(
            App(
                """
                public class MyCalculator : IOrderDetailsCalculator
                {
                    Task<OrderDetails> IOrderDetailsCalculator.CalculateOrderDetails(Instance instance, string? language) =>
                        throw new NotImplementedException();
                }
                """
            ),
            compiled
        );

        Assert.Contains(
            $"IOrderDetailsCalculator.CalculateOrderDetails(Instance instance, string? language, {TokenWritten(compiled)}) =>",
            run.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task KeepsTheLayoutAndCommentsOfAParameterListOnSeveralLines()
    {
        var app = App(
            """
            public abstract class MyPaymentProcessor : IPaymentProcessor
            {
                public Task<bool> TerminatePayment(
                    Instance instance,
                    // Only the payment id is used.
                    PaymentInformation paymentInformation
                ) => throw new NotImplementedException();

                public Task<(PaymentStatus status, PaymentDetails paymentDetails)> GetPaymentStatus(
                    Instance instance,
                    string paymentId,
                    decimal expectedTotalIncVat,
                    string? language // not used yet
                )
                {
                    throw new NotImplementedException();
                }
            }
            """
        );

        var run = await Run(app, compiled: false);

        var text = run.Text(Path);
        Assert.Contains(
            $"        // Only the payment id is used.\n        PaymentInformation paymentInformation,\n        {TokenWritten(compiled: false)} = default\n    ) =>",
            text,
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"        string? language, // not used yet\n        {TokenWritten(compiled: false)} = default\n    )\n",
            text,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAMethodThatAlsoImplementsAnInterfaceThatDidNotChangeToAPerson(bool compiled)
    {
        var app = App(
            """
            public interface IPriceCalculator
            {
                Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language);
            }

            public class PriceCalculator : IOrderDetailsCalculator, IPriceCalculator
            {
                public Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language) =>
                    throw new NotImplementedException();
            }
            """
        );

        var run = await Run(app, compiled);

        Assert.Equal(app.ReadText(Path), run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.cancellation.sharedMember", finding.Code);
        Assert.Contains("IPriceCalculator.CalculateOrderDetails", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithTheProjectLeavesAFamilyWithAnOverrideThatAlsoImplementsAnInterfaceThatDidNotChange()
    {
        var app = App(
            """
            public interface IPriceCalculator
            {
                Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language);
            }

            public class CalculatorBase : IOrderDetailsCalculator
            {
                public virtual Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language) =>
                    throw new NotImplementedException();
            }

            public class PriceCalculator : CalculatorBase, IPriceCalculator
            {
                public override Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language) =>
                    throw new NotImplementedException();
            }
            """
        );

        var run = await Run(app, compiled: true);

        Assert.Equal(app.ReadText(Path), run.Text(Path));
        Assert.Equal("csharp.rewrite.cancellation.sharedMember", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAPartialMethodToAPerson(bool compiled)
    {
        var app = App(
                """
                public partial class MyCalculator : IOrderDetailsCalculator
                {
                    public partial Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language);
                }
                """
            )
            .WithFile(
                "App/logic/Calculator.cs",
                Usings
                    + """
                    public partial class MyCalculator
                    {
                        public partial Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language) =>
                            throw new NotImplementedException();
                    }
                    """
            );

        var run = await Run(app, compiled);

        Assert.Equal(app.ReadText(Path), run.Text(Path));
        Assert.Equal(app.ReadText("App/logic/Calculator.cs"), run.Text("App/logic/Calculator.cs"));
        Assert.Equal("csharp.rewrite.cancellation.partial", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData("CalculateOrderDetails", true)]
    [InlineData("this.CalculateOrderDetails", true)]
    [InlineData("((IOrderDetailsCalculator)this).CalculateOrderDetails", true)]
    [InlineData("CalculateOrderDetails", false)]
    public async Task LeavesAMethodUsedAsADelegateToAPerson(string group, bool compiled)
    {
        var app = App(
            $$"""
            public class MyCalculator : IOrderDetailsCalculator
            {
                public Func<Instance, string?, Task<OrderDetails>> Factory() => {{group}};

                public Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language) =>
                    throw new NotImplementedException();
            }
            """
        );

        var run = await Run(app, compiled);

        Assert.Equal(app.ReadText(Path), run.Text(Path));
        Assert.Equal(
            compiled ? "csharp.rewrite.cancellation.methodGroup" : "csharp.rewrite.cancellation.possibleMethodGroup",
            Assert.Single(run.Step(Id).Findings).Code
        );
    }

    [Fact]
    public async Task WithTheProjectAnOverloadOfAnotherSignatureAndItsDelegateAreLeft()
    {
        var app = App(
            """
            public class MyCalculator : IOrderDetailsCalculator
            {
                private readonly Func<Instance, Uri, Task<OrderDetails>> _redirecting;

                public MyCalculator() => _redirecting = CalculateOrderDetails;

                public Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language) =>
                    CalculateOrderDetails(instance, new Uri("https://example.com"));

                private Task<OrderDetails> CalculateOrderDetails(Instance instance, Uri returnUrl) =>
                    Task.FromResult(new OrderDetails());
            }
            """
        );

        var run = await Run(app, compiled: true);

        Assert.Contains(
            $"CalculateOrderDetails(Instance instance, string? language, {Token} = default)",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "CalculateOrderDetails(Instance instance, Uri returnUrl) =>",
            run.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task WithTheProjectAnImplementationInABaseClassChangesWithItsOverrides()
    {
        var run = await Run(Hierarchy(), compiled: true);

        Assert.Contains(
            $"public abstract Task<PaymentDetails> StartPayment(Instance instance, OrderDetails orderDetails, string? language, {Token} = default);",
            run.Text(Path),
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"public override Task<PaymentDetails> StartPayment(Instance instance, OrderDetails orderDetails, string? language, {Token} = default) =>",
            run.Text("App/logic/MyPaymentProcessor.cs"),
            StringComparison.Ordinal
        );
        Assert.Equal(4, run.Step(Id).Findings.Count);
        Assert.All(run.Step(Id).Findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
    }

    [Fact]
    public async Task WithoutTheProjectTheOverridesOfAMethodThatCanBeOverriddenAreLeftToAPerson()
    {
        var run = await Run(Hierarchy(), compiled: false);

        Assert.Contains($"string? language, {TokenWritten(compiled: false)}", run.Text(Path), StringComparison.Ordinal);
        Assert.DoesNotContain(
            "cancellationToken",
            run.Text("App/logic/MyPaymentProcessor.cs"),
            StringComparison.Ordinal
        );
        var manual = Assert.Single(run.Step(Id).Findings, finding => finding.Kind == FindingKind.Manual);
        Assert.Equal("csharp.rewrite.cancellation.overrides", manual.Code);
        Assert.Contains("PaymentProcessorBase.StartPayment", manual.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithTheProjectAFamilyWithAMemberThatUsesTheNameIsLeftWhole()
    {
        var app = Hierarchy()
            .WithFile(
                "App/logic/MyPaymentProcessor.cs",
                Usings
                    + """
                    public class MyPaymentProcessor : PaymentProcessorBase
                    {
                        public override string PaymentProcessorId => "mine";

                        public override Task<PaymentDetails> StartPayment(Instance instance, OrderDetails orderDetails, string? language)
                        {
                            System.Threading.CancellationToken cancellationToken = default;
                            return Task.FromResult(new PaymentDetails());
                        }
                    }
                    """
            );

        var run = await Run(app, compiled: true);

        const string v8 = "StartPayment(Instance instance, OrderDetails orderDetails, string? language)";
        Assert.Contains(v8, run.Text(Path), StringComparison.Ordinal);
        Assert.Contains(v8, run.Text("App/logic/MyPaymentProcessor.cs"), StringComparison.Ordinal);
        var manual = Assert.Single(run.Step(Id).Findings, finding => finding.Kind == FindingKind.Manual);
        Assert.Equal("csharp.rewrite.cancellation.familyNameConflict", manual.Code);
        Assert.Contains("in MyPaymentProcessor.StartPayment", manual.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesAMethodThatUsesTheNameToAPerson(bool compiled)
    {
        var app = App(
            """
            public class MyCalculator : IOrderDetailsCalculator
            {
                private readonly System.Threading.CancellationToken cancellationToken = default;

                public Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language) =>
                    Task.FromResult(cancellationToken.IsCancellationRequested ? new OrderDetails() : new OrderDetails());
            }
            """
        );

        var run = await Run(app, compiled);

        Assert.Equal(app.ReadText(Path), run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(
            compiled ? "csharp.rewrite.cancellation.familyNameConflict" : "csharp.rewrite.cancellation.nameConflict",
            finding.Code
        );
    }

    [Fact]
    public async Task WithTheProjectLeavesTheAppsOwnInterfaceOfTheSameName()
    {
        var run = await Run(OwnInterface(), compiled: true);

        Assert.Equal(OwnInterface().ReadText(Path), run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task WithoutTheProjectLeavesAnInterfaceThatMayNotBeTheAppLibrarysToAPerson()
    {
        var run = await Run(OwnInterface(), compiled: false);

        Assert.Equal(OwnInterface().ReadText(Path), run.Text(Path));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal("csharp.rewrite.cancellation.ambiguous", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
    }

    [Fact]
    public async Task WithoutTheProjectLeavesAnInterfaceTheCodeDoesNotImportToAPerson()
    {
        var code =
            Usings.Replace("using Altinn.App.Core.Features.Payment;\n", "", StringComparison.Ordinal) + Calculator;

        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled: false);

        Assert.Equal(code, run.Text(Path));
        Assert.Equal("csharp.rewrite.cancellation.ambiguous", Assert.Single(run.Step(Id).Findings).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavesATypeThatImplementsNoneOfTheInterfaces(bool compiled)
    {
        var app = App(
            """
            public class NotAProcessor
            {
                public Task<bool> TerminatePayment(Instance instance, PaymentInformation paymentInformation) =>
                    throw new NotImplementedException();

                public Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language) =>
                    throw new NotImplementedException();
            }
            """
        );

        var run = await Run(app, compiled);

        Assert.Equal(app.ReadText(Path), run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task KeepsTheLineEndingsOfTheFile()
    {
        var app = TestApp.Empty().WithFile(Path, (Usings + Calculator).ReplaceLineEndings("\r\n"));

        var run = await Run(app, compiled: true);

        Assert.Contains("CancellationToken", run.Text(Path), StringComparison.Ordinal);
        Assert.DoesNotContain(
            "\n",
            run.Text(Path).Replace("\r\n", "", StringComparison.Ordinal),
            StringComparison.Ordinal
        );
    }

    private static TestApp Hierarchy() =>
        App(
                """
                public abstract class PaymentProcessorBase : IPaymentProcessor
                {
                    public abstract string PaymentProcessorId { get; }

                    public abstract Task<PaymentDetails> StartPayment(Instance instance, OrderDetails orderDetails, string? language);

                    public Task<bool> TerminatePayment(Instance instance, PaymentInformation paymentInformation) =>
                        throw new NotImplementedException();

                    public Task<(PaymentStatus status, PaymentDetails paymentDetails)> GetPaymentStatus(Instance instance, string paymentId, decimal expectedTotalIncVat, string? language) =>
                        throw new NotImplementedException();
                }
                """
            )
            .WithFile(
                "App/logic/MyPaymentProcessor.cs",
                Usings
                    + """
                    public class MyPaymentProcessor : PaymentProcessorBase
                    {
                        public override string PaymentProcessorId => "mine";

                        public override Task<PaymentDetails> StartPayment(Instance instance, OrderDetails orderDetails, string? language) =>
                            throw new NotImplementedException();
                    }
                    """
            );

    private static TestApp OwnInterface() =>
        TestApp
            .Empty()
            .WithFile(
                "App/logic/IPaymentProcessor.cs",
                """
                using System.Threading.Tasks;
                using Altinn.App.Core.Features.Payment.Models;
                using Altinn.Platform.Storage.Interface.Models;

                namespace MyApp.Payments
                {
                    public interface IPaymentProcessor
                    {
                        Task<bool> TerminatePayment(Instance instance, PaymentInformation paymentInformation);
                    }
                }
                """
            )
            .WithFile(
                Path,
                """
                using System;
                using System.Threading.Tasks;
                using Altinn.App.Core.Features.Payment.Models;
                using Altinn.Platform.Storage.Interface.Models;
                using MyApp.Payments;

                public class LocalProcessor : IPaymentProcessor
                {
                    public Task<bool> TerminatePayment(Instance instance, PaymentInformation paymentInformation) =>
                        throw new NotImplementedException();
                }
                """
            );

    private static readonly Lazy<CSharpProject> _v9 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                #nullable enable
                using System.Threading.Tasks;
                using Altinn.App.Core.Features.Payment.Models;
                using Altinn.Platform.Storage.Interface.Models;

                namespace Altinn.Platform.Storage.Interface.Models
                {
                    public class Instance { }
                }

                namespace Altinn.App.Core.Features.Payment.Models
                {
                    public class OrderDetails { }

                    public class PaymentDetails { }

                    public class PaymentInformation { }

                    public enum PaymentStatus { Created, Paid }
                }

                namespace Altinn.App.Core.Features.Payment.Processors
                {
                    public interface IPaymentProcessor
                    {
                        string PaymentProcessorId { get; }

                        Task<PaymentDetails> StartPayment(
                            Instance instance,
                            OrderDetails orderDetails,
                            string? language,
                            System.Threading.CancellationToken cancellationToken = default
                        );

                        Task<bool> TerminatePayment(
                            Instance instance,
                            PaymentInformation paymentInformation,
                            System.Threading.CancellationToken cancellationToken = default
                        );

                        Task<(PaymentStatus status, PaymentDetails paymentDetails)> GetPaymentStatus(
                            Instance instance,
                            string paymentId,
                            decimal expectedTotalIncVat,
                            string? language,
                            System.Threading.CancellationToken cancellationToken = default
                        );
                    }
                }

                namespace Altinn.App.Core.Features.Payment
                {
                    public interface IOrderDetailsCalculator
                    {
                        Task<OrderDetails> CalculateOrderDetails(
                            Instance instance,
                            string? language,
                            System.Threading.CancellationToken cancellationToken = default
                        );
                    }
                }
                """
            )
        )
    );

    private static List<Diagnostic> V9CompileErrors(UpgradeRun run) =>
        UpgradedApp.Errors(
            run,
            _v9.Value.WithoutCode,
            run.Result.Paths.Where(path => path.Value.EndsWith(".cs", StringComparison.Ordinal))
                .Select(path => path.Value)
        );

    private static void AssertCompilesAgainstV9(UpgradeRun run)
    {
        var errors = V9CompileErrors(run);
        Assert.True(errors.Count == 0, "Migrated app does not compile against v9:\n" + string.Join("\n", errors));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RewrittenImplementationsCompileAgainstV9(bool compiled)
    {
        var app = App(Processor)
            .WithFile("App/logic/Calculator.cs", Usings + Calculator)
            .WithFile(
                "App/logic/Explicit.cs",
                Usings
                    + """
                    public class ExplicitCalculator : IOrderDetailsCalculator
                    {
                        Task<OrderDetails> IOrderDetailsCalculator.CalculateOrderDetails(Instance instance, string? language) =>
                            throw new NotImplementedException();
                    }
                    """
            );

        var run = await Run(app, compiled);

        AssertCompilesAgainstV9(run);
    }

    [Fact]
    public async Task WithTheProjectInheritedOverridesCompileAgainstV9()
    {
        var run = await Run(Hierarchy(), compiled: true);

        AssertCompilesAgainstV9(run);
    }

    [Fact]
    public async Task WithoutTheProjectPrivateOverloadAndItsDelegateLeaveOnlyTheOverloadedMethodToAPerson()
    {
        var app = App(
            """
            public class MyPaymentProcessor : IPaymentProcessor
            {
                private readonly Func<Instance, OrderDetails, Uri, Task<PaymentDetails>> _redirecting;

                public MyPaymentProcessor()
                {
                    _redirecting = StartPayment;
                }

                public string PaymentProcessorId => "mine";

                public Task<PaymentDetails> StartPayment(Instance instance, OrderDetails orderDetails, string? language) =>
                    StartPayment(instance, orderDetails, new Uri("https://example.com/return"));

                private Task<PaymentDetails> StartPayment(Instance instance, OrderDetails orderDetails, Uri returnUrl) =>
                    Task.FromResult(new PaymentDetails());

                public Task<bool> TerminatePayment(Instance instance, PaymentInformation paymentInformation) =>
                    throw new NotImplementedException();

                public Task<(PaymentStatus status, PaymentDetails paymentDetails)> GetPaymentStatus(Instance instance, string paymentId, decimal expectedTotalIncVat, string? language) =>
                    throw new NotImplementedException();
            }
            """
        );

        var run = await Run(app, compiled: false);

        var findings = run.Step(Id).Findings;
        Assert.Equal(2, findings.Count(finding => finding.Kind == FindingKind.Changed));
        var manual = Assert.Single(findings, finding => finding.Kind == FindingKind.Manual);
        Assert.Equal("csharp.rewrite.cancellation.possibleMethodGroup", manual.Code);
        Assert.Contains(
            "StartPayment(Instance instance, OrderDetails orderDetails, Uri returnUrl)",
            run.Text(Path),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task WithTheProjectDelegateBoundToAnOverrideLeavesTheWholeFamilyForManualMigration()
    {
        const string derivedPath = "App/logic/MyCalculator.cs";
        var app = App(
                """
                public abstract class CalculatorBase : IOrderDetailsCalculator
                {
                    public abstract Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language);
                }
                """
            )
            .WithFile(
                derivedPath,
                Usings
                    + """
                    public class MyCalculator : CalculatorBase
                    {
                        public Func<Instance, string?, Task<OrderDetails>> Factory() => CalculateOrderDetails;

                        public override Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language) =>
                            throw new NotImplementedException();
                    }
                    """
            );

        var run = await Run(app, compiled: true);

        Assert.Equal(app.ReadText(Path), run.Text(Path));
        Assert.Equal(app.ReadText(derivedPath), run.Text(derivedPath));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.cancellation.methodGroup", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Equal(
            [
                new Evidence(AppPath.Parse(Path), 10, "CalculatorBase.CalculateOrderDetails"),
                new Evidence(AppPath.Parse(derivedPath), 10, "CalculatorBase.CalculateOrderDetails"),
            ],
            finding.Evidence
        );
    }

    [Fact]
    public async Task OverrideFamilyWithConflictAgreesWithItselfAgainstV9()
    {
        var app = Hierarchy()
            .WithFile(
                "App/logic/MyPaymentProcessor.cs",
                Usings
                    + """
                    public class MyPaymentProcessor : PaymentProcessorBase
                    {
                        public override string PaymentProcessorId => "mine";

                        public override Task<PaymentDetails> StartPayment(Instance instance, OrderDetails orderDetails, string? language)
                        {
                            System.Threading.CancellationToken cancellationToken = default;
                            return Task.FromResult(new PaymentDetails());
                        }
                    }
                    """
            );

        var run = await Run(app, compiled: true);

        var errors = V9CompileErrors(run);
        Assert.Contains(errors, error => error.Id == "CS0535");
        Assert.DoesNotContain(errors, error => error.Id is "CS0115" or "CS0534" or "CS0506");
    }

    [Fact]
    public async Task RunningAgainWithV8ReferencesOrWithoutTheProjectChangesNothing()
    {
        var token = TestContext.Current.CancellationToken;
        var first = await Run(App("using System.Threading;\n" + Processor), compiled: true);
        var migrated = first.Text(Path);
        AssertCompilesAgainstV9(first);

        // An app already upgraded to v9 does not have a v8 project value: V8Code.Project.Problem rejects a v9
        // compilation because v9 removed IProcessTaskEnd, so a real run on a v9 app always works from syntax.
        // The engine's own second run reuses the pre-upgrade v8 references.
        var v9Compilation = _v9.Value.WithoutCode.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(migrated, path: Path, cancellationToken: token)
        );
        Assert.DoesNotContain(v9Compilation.GetDiagnostics(token), d => d.Severity == DiagnosticSeverity.Error);
        var problem = V8Code.Project.Problem(
            new LoadedCSharpProject(v9Compilation, new ProjectAnalysis(_v9.Value, null), []),
            token
        );
        Assert.NotNull(problem);
        Assert.Contains("does not find v8", problem, StringComparison.Ordinal);

        var withV8Project = await UpgradeRun.Of(
            first.Result.WithAnalysis(V8Code.Analysis, _v8.Value),
            new CancellationTokenParameters()
        );
        var withoutProject = await UpgradeRun.Of(
            first.Result.Given(V8Code.Analysis, null),
            new CancellationTokenParameters()
        );

        Assert.Empty(withV8Project.Step(Id).Findings);
        Assert.Empty(withoutProject.Step(Id).Findings);
        Assert.Equal(migrated, withV8Project.Text(Path));
        Assert.Equal(migrated, withoutProject.Text(Path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QualifiesCancellationTokenWhenAUsingAliasShadowsIt(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Path,
                """
                #nullable enable
                using CancellationToken = System.Threading.CancellationTokenSource;
                using System;
                using System.Threading.Tasks;
                using Altinn.App.Core.Features.Payment;
                using Altinn.App.Core.Features.Payment.Models;
                using Altinn.Platform.Storage.Interface.Models;

                public class Calculator : IOrderDetailsCalculator
                {
                    public Task<OrderDetails> CalculateOrderDetails(Instance instance, string? language) =>
                        throw new NotImplementedException();
                }
                """
            );

        var run = await Run(app, compiled);

        Assert.Contains(
            ", System.Threading.CancellationToken cancellationToken = default",
            run.Text(Path),
            StringComparison.Ordinal
        );
        AssertCompilesAgainstV9(run);
    }
}
