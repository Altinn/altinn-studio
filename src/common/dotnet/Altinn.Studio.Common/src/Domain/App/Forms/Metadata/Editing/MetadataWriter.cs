using System;
using System.Text;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed partial class FormsMetadata
{
    // Only the owning document can supply properties. Visit them in source order and copy the untouched
    // ranges between edits once, including the original escapes and line endings.
    private ref struct MetadataWriter(string source)
    {
        private StringBuilder? _result;
        private int _cursor;

        internal readonly string Finish() =>
            _result is null ? source : _result.Append(source, _cursor, source.Length - _cursor).ToString();

        internal void RenameContributorList(ContributorDeclaration property)
        {
            var result = _result ??= new StringBuilder(source.Length);
            result.Append(source, _cursor, property.Start - _cursor);
            result.Append('"').Append(ContributorDeclaration.Name).Append('"');
            _cursor = property.NameEnd;
        }

        internal void Append(AllowedContentTypes list, ValueList<string> values)
        {
            var result = _result ??= new StringBuilder(source.Length);
            result.Append(source, _cursor, list.LastItemEnd - _cursor);
            var separator = Separator(list.LastItemStart);
            for (int i = 0; i < values.Count; i++)
            {
                var json = new NanoJsonWriter();
                json.WriteStringValue(values[i]);
                result.Append(',').Append(separator).Append(json.ToString());
            }
            _cursor = list.LastItemEnd;
        }

        private readonly string Separator(int start)
        {
            var offset = start;
            while (offset > 0 && source[offset - 1] is ' ' or '\t' or '\r' or '\n')
            {
                offset--;
                if (source[offset] == '\n')
                {
                    if (offset > 0 && source[offset - 1] == '\r')
                    {
                        offset--;
                    }
                    break;
                }
            }
            return offset == start ? " " : source.Substring(offset, start - offset);
        }

        internal void ReplaceWithList(TaskIdDeclaration property)
        {
            var result = _result ??= new StringBuilder(source.Length);
            result.Append(source, _cursor, property.Start - _cursor);
            result.Append("\"taskIds\"");
            result.Append(source, property.NameEnd, property.ValueStart - property.NameEnd);
            result.Append('[').Append(source, property.ValueStart, property.End - property.ValueStart).Append(']');
            _cursor = property.End;
        }

        // Prefer removing the following comma. For the last member, remove the one before it.
        // Keep comments even when they split the property itself or contain punctuation.
        internal void Remove(MetadataProperty property)
        {
            var result = _result ??= new StringBuilder(source.Length);
            int start = property.Start;
            int end = property.End;
            int next = SkipTrivia(end);
            bool hasNextComma = source[next] == ',';
            if (!hasNextComma)
            {
                int previous = SkipTrivia(property.PreviousEnd);
                if (previous < start && source[previous] == ',')
                {
                    result.Append(source, _cursor, previous - _cursor);
                    _cursor = previous + 1;
                }
            }

            bool commentInside =
                source.AsSpan(property.NameEnd, property.ValueStart - property.NameEnd).IndexOf('/') >= 0;
            bool commentBeforeComma = hasNextComma && source.AsSpan(end, next - end).IndexOf('/') >= 0;
            if (commentInside || commentBeforeComma)
            {
                result.Append(source, _cursor, start - _cursor);
                int colon = SkipTrivia(property.NameEnd);
                result.Append(source, property.NameEnd, colon - property.NameEnd);
                result.Append(source, colon + 1, property.ValueStart - colon - 1);
                if (hasNextComma)
                {
                    result.Append(source, end, next - end);
                }
                _cursor = hasNextComma ? next + 1 : end;
                return;
            }

            if (hasNextComma)
            {
                end = next + 1;
            }
            while (source[end] is ' ' or '\t')
            {
                end++;
            }
            if (source[end] is '\r' or '\n')
            {
                while (start > _cursor && source[start - 1] is ' ' or '\t')
                {
                    start--;
                }

                // A declaration alone on its line takes its indentation and line break with it.
                if (start > 0 && source[start - 1] is '\r' or '\n')
                {
                    if (source[end] == '\r')
                    {
                        end++;
                    }
                    if (source[end] == '\n')
                    {
                        end++;
                    }
                }
            }
            result.Append(source, _cursor, start - _cursor);
            _cursor = end;
        }

        // The reader has already validated this input. Trivia between members always ends at
        // another token (possibly the closing brace), never at the end of the document.
        private readonly int SkipTrivia(int offset)
        {
            while (true)
            {
                switch (source[offset])
                {
                    case ' ' or '\t' or '\r' or '\n':
                        offset++;
                        break;
                    case '/' when source[offset + 1] == '/':
                        offset += 2;
                        while (source[offset] is not ('\r' or '\n'))
                        {
                            offset++;
                        }
                        break;
                    case '/':
                        offset = source.IndexOf("*/", offset + 2, StringComparison.Ordinal) + 2;
                        break;
                    default:
                        return offset;
                }
            }
        }
    }
}
