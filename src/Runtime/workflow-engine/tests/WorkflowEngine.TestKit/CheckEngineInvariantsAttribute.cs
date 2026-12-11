using System.Reflection;
using Xunit.v3;

namespace WorkflowEngine.TestKit;

/// <summary>
/// A fixture, or a test class, that owns an engine database.
/// </summary>
public interface IEngineDatabaseFixture
{
    /// <summary>The connection string to the engine database.</summary>
    string EngineConnectionString { get; }
}

/// <summary>
/// Checks <see cref="EngineInvariants"/> after every test in the assembly that uses an engine database, so every test
/// that writes engine state also checks the state it leaves behind.
/// </summary>
/// <remarks>
/// A test uses an engine database when its class implements <see cref="IEngineDatabaseFixture"/>, or takes a fixture
/// that does in its constructor.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class CheckEngineInvariantsAttribute : BeforeAfterTestAttribute
{
    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (
            methodUnderTest.IsDefined(typeof(BreaksEngineInvariantsAttribute))
            || methodUnderTest.DeclaringType?.IsDefined(typeof(BreaksEngineInvariantsAttribute)) == true
        )
            return;

        foreach (var database in FindDatabases(test.TestMethod.TestClass.Class))
            EngineInvariants.AssertHold(database.EngineConnectionString).GetAwaiter().GetResult();
    }

    private static List<IEngineDatabaseFixture> FindDatabases(Type testClass)
    {
        var databases = new List<IEngineDatabaseFixture>();
        if (TestContext.Current.TestClassInstance is IEngineDatabaseFixture own)
            databases.Add(own);
        else
            RequireInterfaceIfOwnsDatabase(testClass, testClass);

        var fixtureTypes = testClass
            .GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType)
            .Distinct()
            .Where(type => !RequireInterfaceIfOwnsDatabase(testClass, type))
            .Where(typeof(IEngineDatabaseFixture).IsAssignableFrom);

        foreach (var type in fixtureTypes)
        {
            var fixture = TestContext.Current.GetFixture(type).AsTask().GetAwaiter().GetResult();
            if (fixture is not IEngineDatabaseFixture database)
                throw new InvalidOperationException(
                    $"{testClass.Name} takes a {type.Name}, but xUnit has no such fixture to check the invariants on."
                );
            databases.Add(database);
        }
        return databases;
    }

    /// <summary>
    /// Fails when <paramref name="type"/> starts a PostgreSQL container but does not implement
    /// <see cref="IEngineDatabaseFixture"/>, so a new database cannot slip past the check unnoticed.
    /// </summary>
    /// <returns>False, so it can filter a sequence.</returns>
    private static bool RequireInterfaceIfOwnsDatabase(Type testClass, Type type)
    {
        if (typeof(IEngineDatabaseFixture).IsAssignableFrom(type) || !OwnsPostgresContainer(type))
            return false;

        throw new InvalidOperationException(
            $"{type.Name}, used by {testClass.Name}, starts a database but does not implement "
                + $"{nameof(IEngineDatabaseFixture)}, so the engine invariants cannot be checked on it. Implement it, "
                + "or mark the tests with [BreaksEngineInvariants]."
        );
    }

    private static bool OwnsPostgresContainer(Type type) =>
        type.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Any(f => f.FieldType.FullName == "Testcontainers.PostgreSql.PostgreSqlContainer");
}

/// <summary>
/// Leaves a test, or every test in a class, out of the invariant check, because it writes a broken state on purpose.
/// </summary>
/// <param name="reason">Why the test breaks an invariant.</param>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class BreaksEngineInvariantsAttribute(string reason) : Attribute
{
    /// <summary>Why the test breaks an invariant.</summary>
    public string Reason { get; } = reason;
}
