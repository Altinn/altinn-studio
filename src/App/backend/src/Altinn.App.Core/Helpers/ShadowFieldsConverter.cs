namespace Altinn.App.Core.Helpers;

/// <summary>
/// This class extends the <![CDATA[IList<T>]]> interface with a RemoveAll method.
/// </summary>
public static class ListHelpers
{
    /// <summary>
    /// <![CDATA[IList<T>]]> implementation of <![CDATA[IList<T>.RemoveAll]]> method.
    /// </summary>
    public static void RemoveAll<T>(this IList<T> list, Predicate<T> predicate)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (predicate(list[i]))
            {
                list.RemoveAt(i--);
            }
        }
    }
}
