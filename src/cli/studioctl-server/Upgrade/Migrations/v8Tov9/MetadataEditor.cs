using System.Text;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

/// <summary>A change to one data type's legacy <c>taskId</c> declaration.</summary>
internal enum TaskIdEdit
{
    Keep,
    ReplaceWithList,
    Remove,
}

/// <summary>
/// Surgical JSON editing and preservation checks for <see cref="FormsApplicationMetadata"/>, kept internal to the v8→v9
/// migrations so <c>Altinn.Studio.Common</c> remains a pure read-side domain model.
/// </summary>
internal static class MetadataEditor
{
    /// <summary>
    /// Applies one instruction per data type in document order, including entries without IDs.
    /// Returns the original text when all instructions are <see cref="TaskIdEdit.Keep"/>.
    /// </summary>
    internal static string ApplyTaskIdEdits(this FormsApplicationMetadata metadata, ReadOnlySpan<TaskIdEdit> edits)
    {
        if (metadata.HasInvalidDataTypes || metadata.HasDuplicateDataTypes || edits.Length != metadata.DataTypes.Count)
            throw new ArgumentException(
                "Expected one instruction per data type in an unambiguous array.",
                nameof(edits)
            );

        var parsed = ParsedDocument.Parse(metadata.Source);
        var writer = new Writer(metadata.Source);
        for (var i = 0; i < edits.Length; i++)
        {
            var edit = edits[i];
            if (edit == TaskIdEdit.Keep)
                continue;

            var binding = metadata.DataTypes[i];
            var spans = parsed.DataTypes[i];
            if (
                binding.TaskId is not { } property
                || spans.LastTaskId is not { } span
                || !CanApply(binding, property, edit)
            )
                throw new ArgumentException(
                    $"The edit does not preserve the binding at dataTypes[{i}].",
                    nameof(edits)
                );

            if (edit == TaskIdEdit.Remove)
                writer.Remove(span);
            else
                writer.ReplaceWithList(span);
        }
        return writer.Finish();
    }

    private static bool CanApply(DataTypeDeclaration binding, TaskIdDeclaration property, TaskIdEdit edit)
    {
        if (
            binding.TaskIdDeclarations.Count != 1
            || property.Kind == TaskIdKind.Invalid
            || binding.HasDuplicateTaskIds
            || binding.TaskIdsKind is not (TaskIdsKind.Missing or TaskIdsKind.Array)
        )
            return false;

        return edit switch
        {
            TaskIdEdit.ReplaceWithList => binding.TaskIdsKind == TaskIdsKind.Missing
                && property.Value is { Length: > 0 },
            TaskIdEdit.Remove => string.IsNullOrEmpty(property.Value) || binding.ListedTasks.Contains(property.Value),
            _ => false,
        };
    }

    /// <summary>
    /// Renames each unambiguous legacy contributor list to its schema spelling. Returns null if a rename
    /// would introduce a duplicate or the metadata has no unambiguous array to edit.
    /// </summary>
    internal static string? RenameLegacyContributors(this FormsApplicationMetadata metadata)
    {
        if (metadata.HasInvalidDataTypes || metadata.HasDuplicateDataTypes)
            return null;

        var parsed = ParsedDocument.Parse(metadata.Source);
        var writer = new Writer(metadata.Source);
        for (var i = 0; i < metadata.DataTypes.Count; i++)
        {
            var declarations = metadata.DataTypes[i].Contributors;
            var spans = parsed.DataTypes[i].Contributors;
            for (var j = 0; j < declarations.Count; j++)
            {
                if (!declarations[j].IsLegacy)
                    continue;
                if (declarations.Count > 1)
                    return null;

                writer.RenameContributorList(spans[j]);
            }
        }
        return writer.Finish();
    }

    /// <summary>
    /// Appends distinct content types to existing, nonempty lists. Supply one set of additions per data
    /// type in source order. An empty set leaves that entry alone, including malformed declarations.
    /// </summary>
    internal static string AddAllowedContentTypes(
        this FormsApplicationMetadata metadata,
        ReadOnlySpan<ValueList<string>> additions
    )
    {
        if (
            metadata.HasInvalidDataTypes
            || metadata.HasDuplicateDataTypes
            || additions.Length != metadata.DataTypes.Count
        )
            throw new ArgumentException("Expected one list per data type in an unambiguous array.", nameof(additions));

        var parsed = ParsedDocument.Parse(metadata.Source);
        var writer = new Writer(metadata.Source);
        for (var i = 0; i < additions.Length; i++)
        {
            var values = additions[i];
            if (values.Count == 0)
                continue;

            if (
                metadata.DataTypes[i].ContentTypes is not { IsInvalid: false, Values.Count: > 0 } list
                || parsed.DataTypes[i].LastContentTypeItem is not { } lastItem
            )
                throw new ArgumentException("Only an existing restriction can be extended.", nameof(additions));

            var seen = new HashSet<string>(list.Values, StringComparer.Ordinal);
            for (var j = 0; j < values.Count; j++)
            {
                if (string.IsNullOrWhiteSpace(values[j]) || !seen.Add(values[j]))
                    throw new ArgumentException("Expected distinct new content types.", nameof(additions));
            }

            writer.Append(lastItem.Start, lastItem.End, values);
        }
        return writer.Finish();
    }

    /// <summary>
    /// Removes all explicit <c>enablePdfCreation</c> flags, preserving comments and other properties.
    /// Returns the original text if no flags exist or <c>null</c> if any declaration is ambiguous.
    /// </summary>
    internal static string? RemovePdfCreation(this FormsApplicationMetadata metadata)
    {
        var root = metadata.PdfCreation;
        if (
            metadata.HasDuplicateDataTypes
            || metadata.HasInvalidDataTypes
            || root is { Enabled: null } or { IsRepeated: true }
        )
            return null;

        var parsed = ParsedDocument.Parse(metadata.Source);
        var rootSpan = parsed.RootPdfCreation;
        var writer = new Writer(metadata.Source);
        for (var i = 0; i < metadata.DataTypes.Count; i++)
        {
            if (metadata.DataTypes[i].PdfCreation is not { } flag)
                continue;
            if (flag.Enabled is null || flag.IsRepeated || parsed.DataTypes[i].PdfCreation is not { } flagSpan)
                return null;

            // The root flag must be either before the entire array or after it.
            if (rootSpan is { } pendingRoot && pendingRoot.Start < flagSpan.Start)
            {
                writer.Remove(pendingRoot);
                rootSpan = null;
            }
            writer.Remove(flagSpan);
        }

        if (rootSpan is { } trailingRoot)
            writer.Remove(trailingRoot);
        return writer.Finish();
    }

    /// <summary>Checks that every contributor value survived and only its legacy spelling changed.</summary>
    internal static bool HasRenamedContributors(
        this FormsApplicationMetadata metadata,
        FormsApplicationMetadata candidate
    )
    {
        if (!metadata.HasSameDataTypeEntries(candidate))
            return false;

        for (var i = 0; i < metadata.DataTypes.Count; i++)
        {
            var before = metadata.DataTypes[i].Contributors;
            var after = candidate.DataTypes[i].Contributors;
            if (before.Count != after.Count)
                return false;

            for (var j = 0; j < before.Count; j++)
            {
                var left = before[j];
                var right = after[j];
                if (
                    right.IsLegacy
                    || (left.IsLegacy && before.Count != 1)
                    || !SameToken(
                        metadata.Source,
                        (left.ValueStart, left.End),
                        candidate.Source,
                        (right.ValueStart, right.End)
                    )
                )
                    return false;
            }
        }
        return true;
    }

    /// <summary>Checks that each existing restriction was extended by exactly the requested content types.</summary>
    internal static bool HasAppendedContentTypes(
        this FormsApplicationMetadata metadata,
        FormsApplicationMetadata candidate,
        ReadOnlySpan<ValueList<string>> additions
    )
    {
        if (additions.Length != metadata.DataTypes.Count || !metadata.HasSameDataTypeEntries(candidate))
            return false;

        for (var i = 0; i < metadata.DataTypes.Count; i++)
        {
            var before = metadata.DataTypes[i].ContentTypes;
            var after = candidate.DataTypes[i].ContentTypes;
            var added = additions[i];
            if (before is null || after is null)
            {
                if (before != after || added.Count != 0)
                    return false;
                continue;
            }
            if (added.Count == 0)
            {
                if (
                    !SameToken(
                        metadata.Source,
                        (before.ValueStart, before.End),
                        candidate.Source,
                        (after.ValueStart, after.End)
                    )
                )
                    return false;
                continue;
            }

            if (
                before.IsInvalid
                || before.Values.Count == 0
                || after.IsInvalid
                || after.Values.Count != before.Values.Count + added.Count
            )
                return false;

            for (var j = 0; j < after.Values.Count; j++)
            {
                var expected = j < before.Values.Count ? before.Values[j] : added[j - before.Values.Count];
                if (after.Values[j] != expected)
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Checks an unrelated change. Every data type must keep its task declarations, including conflicts.
    /// </summary>
    internal static bool PreservesTaskBindings(
        this FormsApplicationMetadata metadata,
        FormsApplicationMetadata? candidate
    )
    {
        if (candidate is null || !metadata.HasSameDataTypeEntries(candidate))
            return false;

        var leftParsed = ParsedDocument.Parse(metadata.Source);
        var rightParsed = ParsedDocument.Parse(candidate.Source);
        for (var i = 0; i < metadata.DataTypes.Count; i++)
        {
            if (!HasSameTaskDeclarations(metadata, candidate, leftParsed.DataTypes[i], rightParsed.DataTypes[i], i))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Whether both documents have unambiguous arrays with the same data type identities in file order.
    /// </summary>
    internal static bool HasSameDataTypeEntries(
        this FormsApplicationMetadata metadata,
        FormsApplicationMetadata candidate
    )
    {
        if (
            metadata.HasInvalidDataTypes
            || metadata.HasDuplicateDataTypes
            || candidate.HasDuplicateDataTypes
            || candidate.HasInvalidDataTypes
            || candidate.HasDataTypes != metadata.HasDataTypes
            || candidate.DataTypes.Count != metadata.DataTypes.Count
        )
            return false;

        ParsedDocument? leftParsed = null;
        ParsedDocument? rightParsed = null;
        for (var i = 0; i < metadata.DataTypes.Count; i++)
        {
            var before = metadata.DataTypes[i];
            var after = candidate.DataTypes[i];
            if (
                before.Id != after.Id
                || before.IsObject != after.IsObject
                || before.HasInvalidId != after.HasInvalidId
                || before.HasDuplicateId != after.HasDuplicateId
            )
                return false;

            if (!before.IsObject || before.HasInvalidId || before.HasDuplicateId)
            {
                leftParsed ??= ParsedDocument.Parse(metadata.Source);
                rightParsed ??= ParsedDocument.Parse(candidate.Source);
                if (
                    !SameTokens(
                        metadata.Source,
                        leftParsed.DataTypes[i].UnresolvedIds,
                        candidate.Source,
                        rightParsed.DataTypes[i].UnresolvedIds
                    )
                )
                    return false;
            }
        }
        return true;
    }

    internal static FormsApplicationMetadata? ParseMetadata(ReadOnlySpan<byte> bytes) =>
        TextContent.TryDecode(bytes, out var text) ? FormsApplicationMetadata.Parse(text.Value) : null;

    /// <summary>
    /// Compares task declarations across every unchanged data type in a single parse of both documents.
    /// </summary>
    internal static bool PreservesUnchangedTaskDeclarations(
        this FormsApplicationMetadata metadata,
        FormsApplicationMetadata candidate,
        ReadOnlySpan<TaskIdEdit> edits
    )
    {
        ParsedDocument? leftParsed = null;
        ParsedDocument? rightParsed = null;
        for (var i = 0; i < edits.Length; i++)
        {
            if (edits[i] != TaskIdEdit.Keep)
                continue;
            leftParsed ??= ParsedDocument.Parse(metadata.Source);
            rightParsed ??= ParsedDocument.Parse(candidate.Source);
            if (!HasSameTaskDeclarations(metadata, candidate, leftParsed.DataTypes[i], rightParsed.DataTypes[i], i))
                return false;
        }
        return true;
    }

    private static bool HasSameTaskDeclarations(
        FormsApplicationMetadata metadata,
        FormsApplicationMetadata candidate,
        EntrySpans leftSpans,
        EntrySpans rightSpans,
        int index
    )
    {
        var before = metadata.DataTypes[index];
        var after = candidate.DataTypes[index];
        var original = before.TaskIdDeclarations;
        var updated = after.TaskIdDeclarations;
        if (
            before.TaskIdsKind != after.TaskIdsKind
            || before.ListedTasks != after.ListedTasks
            || before.HasDuplicateTaskIds != after.HasDuplicateTaskIds
            || original.Count != updated.Count
            || !SameTokens(
                metadata.Source,
                leftSpans.UnresolvedTaskLists,
                candidate.Source,
                rightSpans.UnresolvedTaskLists
            )
        )
            return false;

        for (var i = 0; i < original.Count; i++)
        {
            var left = original[i];
            var right = updated[i];
            if (left.Kind != right.Kind || left.Value != right.Value)
                return false;
            if (
                left.Kind == TaskIdKind.Invalid
                && !SameToken(
                    metadata.Source,
                    (left.ValueStart, left.End),
                    candidate.Source,
                    (right.ValueStart, right.End)
                )
            )
                return false;
        }
        return true;
    }

    private static bool SameTokens(
        string original,
        IReadOnlyList<(int Start, int End)> left,
        string revised,
        IReadOnlyList<(int Start, int End)> right
    )
    {
        if (left.Count != right.Count)
            return false;
        for (var i = 0; i < left.Count; i++)
        {
            if (!SameToken(original, left[i], revised, right[i]))
                return false;
        }
        return true;
    }

    private static bool SameToken(
        string original,
        (int Start, int End) left,
        string revised,
        (int Start, int End) right
    ) =>
        original
            .AsSpan(left.Start, left.End - left.Start)
            .Equals(revised.AsSpan(right.Start, right.End - right.Start), StringComparison.Ordinal);

    private readonly record struct PropertySpan(int PreviousEnd, int Start, int NameEnd, int ValueStart, int End)
    {
        internal PropertySpan(NanoJsonProperty property, int previousEnd)
            : this(previousEnd, property.Key.Start, property.Key.End, property.Value.Start, property.Value.End) { }
    }

    private sealed class EntrySpans
    {
        internal List<PropertySpan> Contributors { get; } = [];
        internal (int Start, int End)? LastContentTypeItem { get; set; }
        internal PropertySpan? PdfCreation { get; set; }
        internal PropertySpan? LastTaskId { get; set; }
        internal List<(int Start, int End)> UnresolvedIds { get; } = [];
        internal List<(int Start, int End)> UnresolvedTaskLists { get; } = [];
    }

    private sealed class ParsedDocument(PropertySpan? rootPdfCreation, EntrySpans[] dataTypes)
    {
        internal PropertySpan? RootPdfCreation { get; } = rootPdfCreation;
        internal EntrySpans[] DataTypes { get; } = dataTypes;

        internal static ParsedDocument Parse(string source)
        {
            using var reader = new NanoJsonReader(
                allowTrailingCommas: true,
                allowComments: true,
                allowDuplicateKeys: true
            );
            if (!reader.TryRead(source, out var root, out _) || root.Type != NanoJsonType.Object)
                return new ParsedDocument(null, []);

            NanoJsonValue dataTypes = default;
            PropertySpan? rootPdf = null;
            var previousEnd = root.Start + 1;
            foreach (var property in root.EnumerateObject())
            {
                if (property.IsPropertyNameIgnoreCase("dataTypes".AsSpan()))
                    dataTypes = property.Value;
                else if (property.IsPropertyNameIgnoreCase("enablePdfCreation".AsSpan()))
                    rootPdf = new PropertySpan(property, previousEnd);
                previousEnd = property.Value.End;
            }

            if (dataTypes.Type != NanoJsonType.Array)
                return new ParsedDocument(rootPdf, []);

            var entries = new EntrySpans[dataTypes.Count];
            var index = 0;
            foreach (var item in dataTypes.EnumerateArray())
                entries[index++] = ParseEntry(item);
            return new ParsedDocument(rootPdf, entries);
        }

        private static EntrySpans ParseEntry(NanoJsonValue dataType)
        {
            var entry = new EntrySpans();
            if (dataType.Type != NanoJsonType.Object)
            {
                entry.UnresolvedIds.Add((dataType.Start, dataType.End));
                return entry;
            }

            NanoJsonValue id = default;
            NanoJsonValue taskIds = default;
            var previousEnd = dataType.Start + 1;
            foreach (var property in dataType.EnumerateObject())
            {
                if (property.IsPropertyNameIgnoreCase("id".AsSpan()))
                {
                    if (id.Type != NanoJsonType.Undefined)
                        entry.UnresolvedIds.Add((id.Start, id.End));
                    id = property.Value;
                }
                else if (
                    property.IsPropertyNameIgnoreCase(ContributorDeclaration.LegacyName.AsSpan())
                    || property.IsPropertyNameIgnoreCase(ContributorDeclaration.Name.AsSpan())
                )
                {
                    entry.Contributors.Add(new PropertySpan(property, previousEnd));
                }
                else if (property.IsPropertyNameIgnoreCase("allowedContentTypes".AsSpan()))
                {
                    entry.LastContentTypeItem = ReadLastStringItem(property.Value);
                }
                else if (property.IsPropertyNameIgnoreCase("enablePdfCreation".AsSpan()))
                {
                    entry.PdfCreation = new PropertySpan(property, previousEnd);
                }
                else if (property.IsPropertyNameIgnoreCase("taskId".AsSpan()))
                {
                    entry.LastTaskId = new PropertySpan(property, previousEnd);
                }
                else if (property.IsPropertyNameIgnoreCase("taskIds".AsSpan()))
                {
                    if (taskIds.Type != NanoJsonType.Undefined)
                        entry.UnresolvedTaskLists.Add((taskIds.Start, taskIds.End));
                    taskIds = property.Value;
                }
                previousEnd = property.Value.End;
            }

            if (id.Type is not (NanoJsonType.Undefined or NanoJsonType.String))
                entry.UnresolvedIds.Add((id.Start, id.End));

            if (IsUnresolvedTaskList(taskIds))
                entry.UnresolvedTaskLists.Add((taskIds.Start, taskIds.End));

            return entry;
        }

        private static (int Start, int End)? ReadLastStringItem(NanoJsonValue value)
        {
            if (value.Type != NanoJsonType.Array)
                return null;
            (int Start, int End)? last = null;
            foreach (var item in value.EnumerateArray())
            {
                if (item.Type != NanoJsonType.String)
                    return null;
                last = (item.Start, item.End);
            }
            return last;
        }

        private static bool IsUnresolvedTaskList(NanoJsonValue value)
        {
            if (value.Type is NanoJsonType.Undefined or NanoJsonType.Null)
                return false;
            if (value.Type != NanoJsonType.Array)
                return true;
            foreach (var item in value.EnumerateArray())
            {
                if (item.Type != NanoJsonType.String)
                    return true;
            }
            return false;
        }
    }

    private ref struct Writer(string source)
    {
        private StringBuilder? _result;
        private int _cursor;

        internal readonly string Finish() =>
            _result is null ? source : _result.Append(source, _cursor, source.Length - _cursor).ToString();

        internal void RenameContributorList(PropertySpan property)
        {
            var result = _result ??= new StringBuilder(source.Length);
            result.Append(source, _cursor, property.Start - _cursor);
            result.Append('"').Append(ContributorDeclaration.Name).Append('"');
            _cursor = property.NameEnd;
        }

        internal void Append(int lastItemStart, int lastItemEnd, ValueList<string> values)
        {
            var result = _result ??= new StringBuilder(source.Length);
            result.Append(source, _cursor, lastItemEnd - _cursor);
            var separator = Separator(lastItemStart);
            for (var i = 0; i < values.Count; i++)
            {
                var json = new NanoJsonWriter();
                json.WriteStringValue(values[i]);
                result.Append(',').Append(separator).Append(json.ToString());
            }
            _cursor = lastItemEnd;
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
                        offset--;
                    break;
                }
            }
            return offset == start ? " " : source.Substring(offset, start - offset);
        }

        internal void ReplaceWithList(PropertySpan property)
        {
            var result = _result ??= new StringBuilder(source.Length);
            result.Append(source, _cursor, property.Start - _cursor);
            result.Append("\"taskIds\"");
            result.Append(source, property.NameEnd, property.ValueStart - property.NameEnd);
            result.Append('[').Append(source, property.ValueStart, property.End - property.ValueStart).Append(']');
            _cursor = property.End;
        }

        internal void Remove(PropertySpan property)
        {
            var result = _result ??= new StringBuilder(source.Length);
            var start = property.Start;
            var end = property.End;
            var next = SkipTrivia(end);
            var hasNextComma = source[next] == ',';
            if (!hasNextComma)
            {
                var previous = SkipTrivia(property.PreviousEnd);
                if (previous < start && source[previous] == ',')
                {
                    result.Append(source, _cursor, previous - _cursor);
                    _cursor = previous + 1;
                }
            }

            var commentInside =
                source.AsSpan(property.NameEnd, property.ValueStart - property.NameEnd).IndexOf('/') >= 0;
            var commentBeforeComma = hasNextComma && source.AsSpan(end, next - end).IndexOf('/') >= 0;
            if (commentInside || commentBeforeComma)
            {
                result.Append(source, _cursor, start - _cursor);
                var colon = SkipTrivia(property.NameEnd);
                result.Append(source, property.NameEnd, colon - property.NameEnd);
                result.Append(source, colon + 1, property.ValueStart - colon - 1);
                if (hasNextComma)
                    result.Append(source, end, next - end);
                _cursor = hasNextComma ? next + 1 : end;
                return;
            }

            if (hasNextComma)
                end = next + 1;
            while (source[end] is ' ' or '\t')
                end++;
            if (source[end] is '\r' or '\n')
            {
                while (start > _cursor && source[start - 1] is ' ' or '\t')
                    start--;

                if (start > 0 && source[start - 1] is '\r' or '\n')
                {
                    if (source[end] == '\r')
                        end++;
                    if (source[end] == '\n')
                        end++;
                }
            }
            result.Append(source, _cursor, start - _cursor);
            _cursor = end;
        }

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
                            offset++;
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
