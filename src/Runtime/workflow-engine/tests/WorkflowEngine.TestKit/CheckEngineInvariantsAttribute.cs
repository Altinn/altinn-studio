using System.Reflection;
using Xunit.v3;

namespace WorkflowEngine.TestKit;

/// <summary>
/// A fixture that owns an engine database.
/// </summary>
public interface IEngineDatabaseFixture
{
    /// <summary>The connection string to the engine database.</summary>
    string EngineConnectionString { get; }
}

/// <summary>
/// Checks <see cref="EngineInvariants"/> after every test in the assembly that uses a <typeparamref name="TFixture"/>,
/// so every test that writes engine state also checks the state it leaves behind.
/// </summary>
/// <remarks>
/// Tests that build their own database instead of using the fixture are not checked.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class CheckEngineInvariantsAttribute<TFixture> : BeforeAfterTestAttribute
    where TFixture : class, IEngineDatabaseFixture
{
    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (
            methodUnderTest.IsDefined(typeof(BreaksEngineInvariantsAttribute))
            || methodUnderTest.DeclaringType?.IsDefined(typeof(BreaksEngineInvariantsAttribute)) == true
        )
            return;

        var fixture = TestContext.Current.GetFixture(typeof(TFixture)).AsTask().GetAwaiter().GetResult();
        if (fixture is not TFixture engineFixture)
            return;

        EngineInvariants.AssertHold(engineFixture.EngineConnectionString).GetAwaiter().GetResult();
    }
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
