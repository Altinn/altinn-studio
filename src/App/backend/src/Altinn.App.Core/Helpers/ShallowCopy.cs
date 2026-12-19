using System.Reflection;

namespace Altinn.App.Core.Helpers;

/// <summary>
/// Copies the readable and writable properties of an object into a new one, so that a response can change the copy
/// while the original, which may be cached or still in use on the server, stays as it is.
/// </summary>
internal static class ShallowCopy
{
    /// <summary>
    /// Returns a new <typeparamref name="T"/> with every readable and writable property of <paramref name="source"/>.
    /// </summary>
    public static T Of<T>(T source)
        where T : new()
    {
        T copy = new();
        foreach (PropertyInfo property in CopyableProperties<T>.Properties)
        {
            property.SetValue(copy, property.GetValue(source));
        }

        return copy;
    }

    // Reflected once per type, not on every copy.
    private static class CopyableProperties<T>
    {
        public static readonly PropertyInfo[] Properties = typeof(T)
            .GetProperties()
            .Where(property => property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0)
            .ToArray();
    }
}
