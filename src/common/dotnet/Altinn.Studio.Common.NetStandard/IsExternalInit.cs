namespace System.Runtime.CompilerServices
{
    // Records and init-only properties need this type, which netstandard2.0 does not have. The analyzers declare it too.
    internal static class IsExternalInit { }
}
