using static Studioctl.Tests.Upgrade.v8Tov9.ProcessHooks.ProcessHookStubs;

namespace Studioctl.Tests.Upgrade.v8Tov9.ProcessHooks;

/// <summary>
/// The registrations of a ported hook name the v9 interface, in whichever form the app registers it, and only
/// the registrations of hooks the port moved change.
/// </summary>
public sealed class HookRegistrationsTests : IDisposable
{
    private const string Hook = """
        public class Hook : IProcessTaskEnd
        {
            public Task End(string taskId, Instance instance) => Task.CompletedTask;
        }
        """;

    private const string TryAdd =
        "Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions";

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private string AppFolder => Path.Combine(_app.Root, "App");

    public static TheoryData<string, string, string> Registrations =>
        new()
        {
            {
                "type arguments",
                "services.AddTransient<IProcessTaskEnd, Hook>();",
                $"services.AddTransient<{IOnTaskEndingHandler}, Hook>();"
            },
            {
                // dpa/dpa-04-personvernombud registers its task-end hook as scoped.
                "scoped",
                "services.AddScoped<IProcessTaskEnd, Hook>();",
                $"services.AddScoped<{IOnTaskEndingHandler}, Hook>();"
            },
            {
                // brg/signeringsoppgave-sorm registers its task-start hook as a singleton.
                "singleton",
                "services.AddSingleton<IProcessTaskEnd, Hook>();",
                $"services.AddSingleton<{IOnTaskEndingHandler}, Hook>();"
            },
            {
                "typeof operands",
                "services.AddTransient(typeof(IProcessTaskEnd), typeof(Hook));",
                $"services.AddTransient(typeof({IOnTaskEndingHandler}), typeof(Hook));"
            },
            {
                "a factory",
                "services.AddTransient<IProcessTaskEnd>(sp => sp.GetRequiredService<Hook>());",
                $"services.AddTransient<{IOnTaskEndingHandler}>(sp => sp.GetRequiredService<Hook>());"
            },
            {
                // The Arbeidstilsynet package registers its hooks this way.
                "a factory that casts to the interface",
                "services.AddTransient(sp => (IProcessTaskEnd)(object)sp.GetRequiredService<Hook>());",
                $"services.AddTransient(sp => ({IOnTaskEndingHandler})(object)sp.GetRequiredService<Hook>());"
            },
            {
                "TryAdd with type arguments",
                $"{TryAdd}.TryAddTransient<IProcessTaskEnd, Hook>(services);",
                $"{TryAdd}.TryAddTransient<{IOnTaskEndingHandler}, Hook>(services);"
            },
            {
                "TryAdd with typeof operands",
                $"{TryAdd}.TryAddTransient(services, typeof(IProcessTaskEnd), typeof(Hook));",
                $"{TryAdd}.TryAddTransient(services, typeof({IOnTaskEndingHandler}), typeof(Hook));"
            },
        };

    [Theory]
    [MemberData(nameof(Registrations))]
    public void RegistersAPortedHookAsTheV9Interface(string label, string before, string after)
    {
        _ = label;
        _app.Write("logic/Hook.cs", InApp(Hook));
        _app.Write("Program.cs", Program("services.AddTransient<Hook>();", before));

        var result = Port(AppFolder);

        Assert.Equal(Program("services.AddTransient<Hook>();", after), _app.Read("Program.cs"));
        Assert.Contains("Program.cs:12: registered Hook as IOnTaskEndingHandler.", result.Warnings);
        AssertCompilesAgainstV9(AppFolder);
    }

    [Fact]
    public void ARegistrationOfAPackageClass_StaysAsItIs_WithATodo()
    {
        // krt ×13 App/Program.cs:27 services.AddTransient<IProcessEnd, XsdMetadataGenerator>();
        var program = Program("services.AddTransient<IProcessTaskEnd, Dibk.Ftpb.Common.AltinnApps.ProcessTaskEnd>();");
        _app.Write("Program.cs", program);
        _app.Write("logic/Model.cs", InApp("public class Model { }"));
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Dibk.Ftpb.Common.AltinnApps" Version="1.7.0" />
              </ItemGroup>
            </Project>
            """
        );

        var result = Port(AppFolder, Package);

        Assert.Equal(
            [
                Todo(
                    "Program.cs:11: Dibk.Ftpb.Common.AltinnApps 1.7.0 implements IProcessTaskEnd in ProcessTaskEnd, which "
                        + "the app registers here; v9 removed that interface, so the app needs a v9 version of the "
                        + "package. The registration was left unchanged."
                ),
            ],
            result.Messages
        );
        Assert.Equal(program, _app.Read("Program.cs"));
    }

    [Fact]
    public void AHookWithNoVisibleRegistration_IsPortedAndReported()
    {
        // nve/nve-0018 and others have their registration commented out.
        var source = InApp(Hook);
        _app.Write("logic/Hook.cs", source);

        var result = Port(AppFolder);

        Assert.Equal(
            [
                Ported($"logic/Hook.cs:{LineOf(source, "public class Hook")}", "Hook", "IOnTaskEndingHandler"),
                Info($"logic/Hook.cs:{LineOf(source, "public class Hook")}: No registration of Hook was found."),
            ],
            result.Messages
        );
    }

    [Fact]
    public void OverlappingTaskHandlersKeepTheirOwnFiltersAndRegistrationOrder()
    {
        _app.Write(
            "Shared.cs",
            InApp(
                """
                public class Shared : IProcessTaskEnd
                {
                    public async Task End(string taskId, Instance instance)
                    {
                        if (taskId == "A" || taskId == "B") await Task.Delay(1);
                    }
                }
                """
            )
        );
        _app.Write(
            "Specific.cs",
            InApp(
                """
                public partial class Specific : IProcessTaskEnd
                {
                    public async Task End(string taskId, Instance instance)
                    {
                        if (taskId != OnlyTask) return;
                        await Task.Delay(2);
                    }
                }
                """
            )
        );
        _app.Write("Settings.cs", InApp("""public partial class Specific { const string OnlyTask = "B"; }"""));
        _app.Write(
            "Program.cs",
            Program("services.AddScoped<IProcessTaskEnd, Specific>().AddTransient<IProcessTaskEnd, Shared>();")
        );

        var result = Port(AppFolder);

        Assert.Empty(result.Todos);
        Assert.Equal(
            Program(
                $"services.AddScoped<{IOnTaskEndingHandler}, Specific>().AddTransient<{IOnTaskEndingHandler}, Shared>();"
            ),
            _app.Read("Program.cs")
        );
        Assert.Contains(
            """ShouldRunForTask(string taskId) => taskId == "A" || taskId == "B";""",
            _app.Read("Shared.cs")
        );
        Assert.Contains("ShouldRunForTask(string taskId) => taskId == OnlyTask;", _app.Read("Specific.cs"));
        AssertCompilesAgainstV9(AppFolder);
    }

    [Fact]
    public void ProcessEndedHandlersRemainSeparateEvenWhenTheyInheritTheSameImplementation()
    {
        _app.Write(
            "Hooks.cs",
            InApp(
                """
                public abstract class Base : IProcessEnd
                {
                    public Task End(Instance instance, List<InstanceEvent>? events) => Task.CompletedTask;
                }
                public class First : Base { }
                public class Second : Base { }
                """
            )
        );
        _app.Write(
            "Program.cs",
            Program("services.AddTransient<IProcessEnd, Second>();", "services.AddScoped<IProcessEnd, First>();")
        );

        var result = Port(AppFolder);

        Assert.Empty(result.Todos);
        Assert.Equal(
            Program(
                $"services.AddTransient<{IOnProcessEndedHandler}, Second>();",
                $"services.AddScoped<{IOnProcessEndedHandler}, First>();"
            ),
            _app.Read("Program.cs")
        );
        AssertCompilesAgainstV9(AppFolder);
    }

    [Fact]
    public void ARegistrationTargetsOnlyTheImplementationTheDerivedClassRuns()
    {
        _app.Write(
            "Hooks.cs",
            InApp(
                """
                public class Base : IProcessEnd
                {
                    public Task End(Instance instance, List<InstanceEvent>? events) => Task.CompletedTask;
                }
                public class Derived : Base, IProcessEnd
                {
                    Task IProcessEnd.End(Instance instance, List<InstanceEvent>? events) => Task.Delay(1);
                }
                """
            )
        );
        _app.Write("Program.cs", Program("services.AddTransient<IProcessEnd, Derived>();"));

        var result = Port(AppFolder);

        Assert.Contains(
            result.Messages,
            message => message.Text.EndsWith("No registration of Base was found.", StringComparison.Ordinal)
        );
        Assert.Equal(Program($"services.AddTransient<{IOnProcessEndedHandler}, Derived>();"), _app.Read("Program.cs"));
        AssertCompilesAgainstV9(AppFolder);
    }

    [Fact]
    public void RepeatedRegistrationByTypeRequiresReview()
    {
        _app.Write("Hook.cs", InApp(Hook));
        _app.Write(
            "Program.cs",
            Program("services.AddTransient<IProcessTaskEnd, Hook>();", "services.AddScoped<IProcessTaskEnd, Hook>();")
        );

        var result = Port(AppFolder);

        Assert.Contains("registrations of Hook as IOnTaskEndingHandler", Assert.Single(result.Todos));
        AssertCompilesAgainstV9(AppFolder);
    }

    [Theory]
    [InlineData("services.AddTransient<IProcessTaskEnd>(sp => new Hook());")]
    [InlineData(TryAdd + ".TryAddTransient<IProcessTaskEnd, Hook>(services);")]
    public void RepeatingAFactoryOrTryAddDoesNotReportADuplicateType(string registration)
    {
        _app.Write("Hook.cs", InApp(Hook));
        _app.Write("Program.cs", Program(registration, registration));

        var result = Port(AppFolder);

        Assert.Empty(result.Todos);
        AssertCompilesAgainstV9(AppFolder);
    }
}
