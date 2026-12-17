using Altinn.Studio.Cli.Upgrade.V8ToV9;
using static Studioctl.Tests.Upgrade.DeleteAppOwnedDataAtProcessEndTests;
using static Studioctl.Tests.Upgrade.ProcessHookScenarioApp;

namespace Studioctl.Tests.Upgrade;

public sealed class RemovableHookTests
{
    [Theory]
    [InlineData("public class Cleanup", "[System.Obsolete] public class Cleanup")]
    [InlineData(": IProcessEnd", ": Other, IProcessEnd")]
    [InlineData(": IProcessEnd", ": IProcessEnd, System.IDisposable")]
    [InlineData("namespace Hooks;", "[assembly:System.Reflection.AssemblyMetadata(\"a\",\"b\")] namespace Hooks;")]
    [InlineData("using System;", "global using System.Text; using System;")]
    [InlineData("var element", "// important\nvar element")]
    [InlineData("var element", "\n#pragma warning disable CS0168\nvar element")]
    [InlineData("await client", "/* important */ await client")]
    [InlineData("await client", "\n#pragma warning disable CS0168\nawait client")]
    [InlineData("public async Task End", "private int number = 1; public async Task End")]
    [InlineData("public async Task End", "public int Number => 1; public async Task End")]
    [InlineData("public async Task End", "private void OtherWork() {} public async Task End")]
    [InlineData("public async Task End", "private async Task Work()=>await Task.Delay(1); public async Task End")]
    public async Task ExtraResponsibilitiesKeepTheWholeClass(string from, string to)
    {
        var code = Code.Replace(from, to);
        Assert.NotEqual(Code, code);
        await Unchanged(CleanupApp(code));
    }

    [Fact]
    public async Task TheClassMustOwnItsFileAndLeaveItsNamespaceUsable()
    {
        await Unchanged(CleanupApp(Code + "\npublic class Another {}"));
        await Unchanged(CleanupApp(Code + "\n#if NEVER\npublic class Another {}\n#endif"));
        await Unchanged(
            CleanupApp(
                Code.Replace("class Cleanup", "partial class Cleanup"),
                others: Others + " public partial class Cleanup {}"
            )
        );
        await Unchanged(
            CleanupApp(Code.Replace("Names.Copy", "\"copy\""), others: "namespace Elsewhere; public class Other {}")
                .WithFile(Program, Services(Registration).Replace("<Other>", "<Elsewhere.Other>"))
        );
    }

    [Theory]
    [InlineData("public class Use(Cleanup hook) {}")]
    [InlineData("public class Use { public System.Type T = typeof(Cleanup); }")]
    [InlineData("public class Use { public string Name = nameof(Cleanup); }")]
    [InlineData("public class Use(Altinn.App.Core.Internal.Data.IDataClient data):Cleanup(data) {}")]
    [InlineData("using Alias = Hooks.Cleanup;")]
    public async Task AnyOtherReferenceKeepsTheClass(string reference) =>
        await Unchanged(CleanupApp().WithFile("App/Use.cs", "namespace Hooks; " + reference));

    [Theory]
    [InlineData("")]
    [InlineData(Registration + Registration)]
    [InlineData("services.AddTransient<Other>().AddTransient<IProcessEnd,Cleanup>();")]
    [InlineData("if (services != null) " + Registration)]
    [InlineData("if (services != null) {" + Registration + "}")]
    public async Task ARegistrationMustBeUnconditionalAndStandalone(string registration) =>
        await Unchanged(CleanupApp(registration: registration));

    [Fact]
    public async Task ATopLevelStatementIsNotARegistrationInAMethod() =>
        await Unchanged(
            CleanupApp()
                .WithFile(
                    Program,
                    """
                    using Hooks;
                    using Altinn.App.Core.Features;
                    using Microsoft.Extensions.DependencyInjection;
                    IServiceCollection services = null;
                    services.AddTransient<IProcessEnd,Cleanup>();
                    """
                )
        );

    [Theory]
    [InlineData("services.AddScoped<IProcessEnd,Cleanup>();")]
    [InlineData("services.AddSingleton(typeof(IProcessEnd),typeof(Cleanup));")]
    [InlineData("services.AddTransient<IProcessEnd>(sp=>(IProcessEnd)new Cleanup(null));")]
    public async Task StandaloneRegistrationsCanNameTheImplementationInDifferentWays(string registration)
    {
        var run = await Run(CleanupApp(registration: registration + "\n"), new DeleteAppOwnedDataAtProcessEnd());
        Assert.Equal(Services(""), run.Text(Program));
        CompilesAfterRemoval(run);
    }

    [Fact]
    public async Task TheConstructorCanOnlyAssignParametersToFields()
    {
        await Unchanged(
            CleanupApp(Older.Replace("client = data;", "client = data ?? throw new ArgumentNullException();"))
        );
    }

    [Fact]
    public async Task BothMethodsMustHaveBlockBodies()
    {
        await Unchanged(
            CleanupApp(
                Code[..Code.IndexOf("private async Task Remove", StringComparison.Ordinal)]
                    + "private Task Remove(string name,Instance input) => Task.CompletedTask; }"
            )
        );
        await Unchanged(
            CleanupApp(
                Code[..Code.IndexOf("public async Task End", StringComparison.Ordinal)]
                    + "public Task End(Instance instance,List<InstanceEvent> events) => Task.CompletedTask; }"
            )
        );
    }
}
