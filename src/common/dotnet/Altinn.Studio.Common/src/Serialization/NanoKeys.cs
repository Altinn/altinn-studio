using System;

namespace Altinn.Studio.Common.Serialization;

/// <summary>Gives the text of a key in a reader's nodes, by the key's index.</summary>
internal interface INanoKeyTexts
{
    ReadOnlySpan<char> GetKeyText(int key);
}

/// <summary>The check for a key that is there twice, which the readers share.</summary>
internal static class NanoKeys
{
    /// <summary>
    /// The first key that has the same text as one before it, or -1. The keys are the indexes of one mapping's keys
    /// in the order of the document, and come back in another order.
    /// </summary>
    internal static int FindDuplicate<TTexts>(int[] keys, int count, TTexts texts)
        where TTexts : struct, INanoKeyTexts
    {
        if (count <= 8)
        {
            for (int i = 1; i < count; i++)
            {
                ReadOnlySpan<char> text = texts.GetKeyText(keys[i]);
                for (int earlier = 0; earlier < i; earlier++)
                {
                    if (texts.GetKeyText(keys[earlier]).SequenceEqual(text))
                    {
                        return keys[i];
                    }
                }
            }

            return -1;
        }

        // Sorted by text, equal keys are neighbors. A heap sort, since it allocates nothing and no document can
        // make it slow, as one with chosen keys can a hash table.
        for (int i = (count / 2) - 1; i >= 0; i--)
        {
            SiftDown(keys, i, count, texts);
        }

        for (int end = count - 1; end > 0; end--)
        {
            (keys[0], keys[end]) = (keys[end], keys[0]);
            SiftDown(keys, 0, end, texts);
        }

        int duplicate = -1;
        for (int i = 1; i < count; i++)
        {
            // Of equal keys the later one in the document is the later one here too.
            if (
                (duplicate < 0 || keys[i] < duplicate)
                && texts.GetKeyText(keys[i - 1]).SequenceEqual(texts.GetKeyText(keys[i]))
            )
            {
                duplicate = keys[i];
            }
        }

        return duplicate;
    }

    private static void SiftDown<TTexts>(int[] keys, int root, int count, TTexts texts)
        where TTexts : struct, INanoKeyTexts
    {
        while (true)
        {
            int child = (2 * root) + 1;
            if (child >= count)
            {
                return;
            }

            if (child + 1 < count && Compare(keys[child], keys[child + 1], texts) < 0)
            {
                child++;
            }

            if (Compare(keys[root], keys[child], texts) >= 0)
            {
                return;
            }

            (keys[root], keys[child]) = (keys[child], keys[root]);
            root = child;
        }
    }

    // By text, and for the same text by place in the document.
    private static int Compare<TTexts>(int left, int right, TTexts texts)
        where TTexts : struct, INanoKeyTexts
    {
        int order = texts.GetKeyText(left).SequenceCompareTo(texts.GetKeyText(right));
        return order != 0 ? order : left.CompareTo(right);
    }
}
