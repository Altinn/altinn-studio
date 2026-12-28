// Attributes and methods the domain model uses that netstandard2.0 does not have, so that a netstandard2.0 consumer
// (such as a Roslyn analyzer) can compile the domain source files directly. The compiler reads the attributes by name.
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

namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface, Inherited = false)]
    internal sealed class CollectionBuilderAttribute : Attribute
    {
        public CollectionBuilderAttribute(Type builderType, string methodName)
        {
            BuilderType = builderType;
            MethodName = methodName;
        }

        public Type BuilderType { get; }

        public string MethodName { get; }
    }
}
#endif

#if !NET11_0_OR_GREATER
namespace Altinn.Studio.Common
{
    using System;

    /// <summary>
    /// The ordinal <see cref="StringComparison"/> overloads of searching a string for a character, which .NET 11 has
    /// and its analyzers ask for. On .NET 11 the string's own methods win over these.
    /// </summary>
    internal static class StringCompat
    {
        internal static int IndexOf(this string text, char value, int startIndex, StringComparison comparisonType) =>
            text.IndexOf(value, startIndex, text.Length - startIndex, comparisonType);

        internal static int IndexOf(
            this string text,
            char value,
            int startIndex,
            int count,
            StringComparison comparisonType
        )
        {
            RequireOrdinal(comparisonType);
            return text.IndexOf(value, startIndex, count);
        }

        internal static int LastIndexOf(this string text, char value, StringComparison comparisonType)
        {
            RequireOrdinal(comparisonType);
            return text.LastIndexOf(value);
        }

        internal static int LastIndexOf(
            this string text,
            char value,
            int startIndex,
            int count,
            StringComparison comparisonType
        )
        {
            RequireOrdinal(comparisonType);
            return text.LastIndexOf(value, startIndex, count);
        }

        private static void RequireOrdinal(StringComparison comparisonType)
        {
            if (comparisonType != StringComparison.Ordinal)
            {
                throw new ArgumentException("Only an ordinal search is supported.", nameof(comparisonType));
            }
        }
    }
}
#endif
