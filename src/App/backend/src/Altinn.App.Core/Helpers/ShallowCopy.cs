using System.Runtime.CompilerServices;

namespace Altinn.App.Core.Helpers;

/// <summary>
/// Copies an object, so that a response can change the copy while the original, which may be cached or still in use on
/// the server, stays as it is.
/// </summary>
internal static class ShallowCopy
{
    /// <summary>
    /// Returns a copy of <paramref name="source"/>, whatever state it holds. The objects it refers to are shared with
    /// the original, not copied.
    /// </summary>
    public static T Of<T>(T source)
        where T : class
    {
        return (T)MemberwiseCloneOf(source);
    }

    // object.MemberwiseClone copies any object, but it is protected, so other classes need an accessor to call it
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = nameof(MemberwiseClone))]
    private static extern object MemberwiseCloneOf(object source);
}
