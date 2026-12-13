// Attributes the domain model uses that netstandard2.0 does not have, so that a netstandard2.0 consumer (such as a
// Roslyn analyzer) can compile the domain source files directly. The compiler reads them by name.
#if !NET8_0_OR_GREATER
namespace System.Diagnostics.CodeAnalysis
{
    [AttributeUsage(AttributeTargets.Parameter)]
    internal sealed class NotNullWhenAttribute : Attribute
    {
        public NotNullWhenAttribute(bool returnValue) => ReturnValue = returnValue;

        public bool ReturnValue { get; }
    }
}
#endif
