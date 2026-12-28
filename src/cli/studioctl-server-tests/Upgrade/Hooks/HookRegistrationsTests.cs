using Altinn.Studio.Common.AppTesting;
using static Studioctl.Tests.Upgrade.Hooks.HookExamples;

namespace Studioctl.Tests.Upgrade.Hooks;

public sealed class HookRegistrationsTests
{
    private const string Hook = """
        public class Hook : IProcessTaskEnd
        {
            public Task End(string taskId, Instance instance) => Task.CompletedTask;
        }
        """;

    private const string TryAdd =
        "Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions";

    public static TheoryData<string, string, string> Registrations =>
        new()
        {
            {
                "type arguments",
                "services.AddTransient<IProcessTaskEnd, Hook>();",
                $"services.AddTransient<{IOnTaskEndingHandler}, Hook>();"
            },
            {
                "scoped",
                "services.AddScoped<IProcessTaskEnd, Hook>();",
                $"services.AddScoped<{IOnTaskEndingHandler}, Hook>();"
            },
            {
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
    public async Task RegistersAPortedHookAsTheV9Interface(string label, string before, string after)
    {
        var app = TestApp.Empty();
        _ = label;
        app = app.WithFile("App/" + "logic/Hook.cs", InApp(Hook));
        app = app.WithFile("App/" + "Program.cs", Program("services.AddTransient<Hook>();", before));

        var result = await ConvertHooks(app);

        Assert.Equal(WithProcessImport(Program("services.AddTransient<Hook>();", after)), result.Text("Program.cs"));
        Assert.Contains("Program.cs:12: registered Hook as IOnTaskEndingHandler.", result.Warnings);
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task AHookWithNoVisibleRegistration_IsPortedAndReported()
    {
        var app = TestApp.Empty();
        var source = InApp(Hook);
        app = app.WithFile("App/" + "logic/Hook.cs", source);

        var result = await ConvertHooks(app);

        Assert.Equal(
            [
                Ported($"logic/Hook.cs:{LineOf(source, "public class Hook")}", "Hook", "IOnTaskEndingHandler"),
                Info($"logic/Hook.cs:{LineOf(source, "public class Hook")}: No registration of Hook was found."),
            ],
            result.Messages
        );
    }

    [Fact]
    public async Task OverlappingTaskHandlersKeepTheirOwnFiltersAndRegistrationOrder()
    {
        var app = TestApp.Empty();
        app = app.WithFile(
            "App/" + "Shared.cs",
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
        app = app.WithFile(
            "App/" + "Specific.cs",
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
        app = app.WithFile(
            "App/" + "Settings.cs",
            InApp("""public partial class Specific { const string OnlyTask = "B"; }""")
        );
        app = app.WithFile(
            "App/" + "Program.cs",
            Program("services.AddScoped<IProcessTaskEnd, Specific>().AddTransient<IProcessTaskEnd, Shared>();")
        );

        var result = await ConvertHooks(app);

        Assert.Empty(result.Todos);
        Assert.Equal(
            WithProcessImport(
                Program(
                    $"services.AddScoped<{IOnTaskEndingHandler}, Specific>().AddTransient<{IOnTaskEndingHandler}, Shared>();"
                )
            ),
            result.Text("Program.cs")
        );
        Assert.Contains(
            """ShouldRunForTask(string taskId) => taskId == "A" || taskId == "B";""",
            result.Text("Shared.cs")
        );
        Assert.Contains("ShouldRunForTask(string taskId) => taskId == OnlyTask;", result.Text("Specific.cs"));
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task ProcessEndedHandlersRemainSeparateEvenWhenTheyInheritTheSameImplementation()
    {
        var app = TestApp.Empty();
        app = app.WithFile(
            "App/" + "Hooks.cs",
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
        app = app.WithFile(
            "App/" + "Program.cs",
            Program("services.AddTransient<IProcessEnd, Second>();", "services.AddScoped<IProcessEnd, First>();")
        );

        var result = await ConvertHooks(app);

        Assert.Empty(result.Todos);
        Assert.Equal(
            WithProcessImport(
                Program(
                    $"services.AddTransient<{IOnProcessEndedHandler}, Second>();",
                    $"services.AddScoped<{IOnProcessEndedHandler}, First>();"
                )
            ),
            result.Text("Program.cs")
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task ARegistrationTargetsOnlyTheImplementationTheDerivedClassRuns()
    {
        var app = TestApp.Empty();
        app = app.WithFile(
            "App/" + "Hooks.cs",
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
        app = app.WithFile("App/" + "Program.cs", Program("services.AddTransient<IProcessEnd, Derived>();"));

        var result = await ConvertHooks(app);

        Assert.Contains(
            result.Messages,
            message => message.Text.EndsWith("No registration of Base was found.", StringComparison.Ordinal)
        );
        Assert.Equal(
            WithProcessImport(Program($"services.AddTransient<{IOnProcessEndedHandler}, Derived>();")),
            result.Text("Program.cs")
        );
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task RepeatedRegistrationByTypeRequiresReview()
    {
        var app = TestApp.Empty();
        app = app.WithFile("App/" + "Hook.cs", InApp(Hook));
        app = app.WithFile(
            "App/" + "Program.cs",
            Program("services.AddTransient<IProcessTaskEnd, Hook>();", "services.AddScoped<IProcessTaskEnd, Hook>();")
        );

        var result = await ConvertHooks(app);

        Assert.Contains("registrations of Hook as IOnTaskEndingHandler", Assert.Single(result.Todos));
        result.Compiles(Target.Value);
    }

    [Theory]
    [InlineData("services.AddTransient<IProcessTaskEnd>(sp => new Hook());")]
    [InlineData(TryAdd + ".TryAddTransient<IProcessTaskEnd, Hook>(services);")]
    public async Task RepeatingAFactoryOrTryAddDoesNotReportADuplicateType(string registration)
    {
        var app = TestApp.Empty();
        app = app.WithFile("App/" + "Hook.cs", InApp(Hook));
        app = app.WithFile("App/" + "Program.cs", Program(registration, registration));

        var result = await ConvertHooks(app);

        Assert.Empty(result.Todos);
        result.Compiles(Target.Value);
    }

    [Fact]
    public async Task ARegistrationOfAPackageClass_StaysAsItIs_WithATodo()
    {
        var app = TestApp.Empty();
        var program = Program("services.AddTransient<IProcessTaskEnd, Dibk.Ftpb.Common.AltinnApps.ProcessTaskEnd>();");
        app = app.WithFile("App/" + "Program.cs", program);
        app = app.WithFile("App/" + "logic/Model.cs", InApp("public class Model { }"));
        app = app.WithFile(
            "App/" + "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Dibk.Ftpb.Common.AltinnApps" Version="1.7.0" />
              </ItemGroup>
            </Project>
            """
        );

        var result = await ConvertHooks(app, Package);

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
        Assert.Equal(program, result.Text("Program.cs"));
    }
}
