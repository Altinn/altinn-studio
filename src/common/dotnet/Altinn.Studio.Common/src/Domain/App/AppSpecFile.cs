using System.Collections.Generic;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>What an app has at <c>deployment/app.yaml</c>: no file, or a file that is valid or not.</summary>
/// <remarks>
/// The file is YAML 1.2, so <c>yes</c> is a string, unlike in YAML 1.1. Anchors, aliases and tags make it invalid,
/// since no setting needs them.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record AppSpecFile
{
    private AppSpecFile() { }

    /// <summary>The app has no file.</summary>
    public sealed record Absent : AppSpecFile
    {
        internal Absent() { }
    }

    /// <summary>The app has the file.</summary>
    public abstract record Present : AppSpecFile
    {
        private Present() { }

        /// <summary>The file is valid.</summary>
        public sealed record Valid : Present
        {
            internal Valid(AppSpec spec)
            {
                Spec = spec;
            }

            /// <summary>The spec the file gives.</summary>
            public AppSpec Spec { get; }
        }

        /// <summary>The file is not valid.</summary>
        public sealed record Invalid : Present
        {
            internal Invalid(AppSpecProblem first, IEnumerable<AppSpecProblem> rest)
            {
                Problems = [first, .. rest];
            }

            /// <summary>Each problem, in the order of the file. There is at least one.</summary>
            public ValueList<AppSpecProblem> Problems { get; }

            internal static Invalid Of(AppSpecProblem problem) => new(problem, []);
        }
    }
}

/// <summary>
/// Something that makes <c>deployment/app.yaml</c> invalid: where it is, and a case with what explains it. A host words
/// it for its users.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record AppSpecProblem
{
    private AppSpecProblem(string path, TextRange? range)
    {
        Path = path;
        Range = range;
    }

    /// <summary>Where in the file, as a JSON pointer such as <c>/spec/scaling</c>.</summary>
    public string Path { get; }

    /// <summary>
    /// Where in the file's text: the value, field name, anchor or tag that is wrong, the mapping that lacks or
    /// combines fields, or the place where the file stops being YAML. <c>null</c> when the problem is not at one
    /// place, as in an empty file.
    /// </summary>
    public TextRange? Range { get; }

    /// <summary>
    /// What is wrong, and what to do about it, in English, with the problem's values. A host that shows
    /// <see cref="Path"/> shows it before the message.
    /// </summary>
    public abstract string Message { get; }

    // A list of fields, as a message names them.
    private static string Join(ValueList<string> names) => string.Join(", ", names);

    /// <summary>The file is not UTF-8.</summary>
    public sealed record NotUtf8 : AppSpecProblem
    {
        internal NotUtf8(string path, TextRange? range)
            : base(path, range) { }

        /// <inheritdoc />
        public override string Message => "The file is not saved as UTF-8. Save it as UTF-8.";
    }

    /// <summary>The file is not YAML.</summary>
    public sealed record NotYaml : AppSpecProblem
    {
        internal NotYaml(string path, TextRange? range, NanoReadErrorKind reason, string parserMessage)
            : base(path, range)
        {
            Reason = reason;
            ParserMessage = parserMessage;
        }

        /// <summary>
        /// What kind of problem the parser found, which is <see cref="NanoReadErrorKind.Syntax"/> when it has no
        /// kind of its own.
        /// </summary>
        public NanoReadErrorKind Reason { get; }

        /// <summary>The YAML parser's own description, in English, for logs rather than for users.</summary>
        public string ParserMessage { get; }

        /// <inheritdoc />
        public override string Message =>
            Reason switch
            {
                NanoReadErrorKind.Indentation =>
                    "The line is indented differently from the lines above it. Indent it as the fields at its level are, "
                        + "and check that the field above has a colon after its name.",
                NanoReadErrorKind.TabIndentation => "The line is indented with a tab. Indent it with spaces.",
                NanoReadErrorKind.InvalidEscape =>
                    "The text has a backslash (\\) before a character it cannot escape. Write two backslashes, or put "
                        + "the text in single quotes.",
                NanoReadErrorKind.MissingColon =>
                    "The name of the field has no colon after it. Write the name, a colon, a space and the value.",
                NanoReadErrorKind.MissingSeparator =>
                    "A comma is missing here, or a [ or { further up is not closed with ] or }. Add what is missing.",
                NanoReadErrorKind.NeedsQuotes =>
                    "The value has characters that mean something else in YAML, such as a colon or a hyphen followed by "
                        + "a space, or @ first. Put text in quotes, or move fields or a list to the lines below, indented.",
                NanoReadErrorKind.Unsupported =>
                    "Studio does not read this part of YAML, such as lines that start with % or ?. Remove it, and write "
                        + "fields with a name, a colon and a value.",
                NanoReadErrorKind.UnterminatedCollection =>
                    "The [ or { that starts here is not closed with ] or }. Add it.",
                NanoReadErrorKind.UnterminatedString => "The text that starts here has no closing quote. Add it.",
                _ => "The file is not valid YAML. Fix the YAML here.",
            };
    }

    /// <summary>
    /// The file nests mappings and lists deeper than any valid file does, so it is not read further.
    /// </summary>
    public sealed record TooDeep : AppSpecProblem
    {
        internal TooDeep(string path, TextRange? range, int maxDepth)
            : base(path, range)
        {
            MaxDepth = maxDepth;
        }

        /// <summary>How deep the file can nest.</summary>
        public int MaxDepth { get; }

        /// <inheritdoc />
        public override string Message =>
            $"The file nests fields and lists more than {MaxDepth} levels deep. Fix the YAML here.";
    }

    /// <summary>
    /// The file is valid, but the record of its spec is larger than the build can write on the image, which only a file
    /// with far more values than an app needs gives.
    /// </summary>
    public sealed record RecordTooLarge : AppSpecProblem
    {
        internal RecordTooLarge(string path, TextRange? range, int maxKibibytes)
            : base(path, range)
        {
            MaxKibibytes = maxKibibytes;
        }

        /// <summary>How large the record can be, in KiB.</summary>
        public int MaxKibibytes { get; }

        /// <inheritdoc />
        public override string Message =>
            $"The settings in the file come to more than {MaxKibibytes} KiB, more than Studio can record with a release. Remove values the app does not need, such as shared secrets it does not use.";
    }

    /// <summary>The file has no YAML document.</summary>
    public sealed record Empty : AppSpecProblem
    {
        internal Empty(string path, TextRange? range)
            : base(path, range) { }

        /// <inheritdoc />
        public override string Message => "The file is empty. Fill it in, or delete it.";
    }

    /// <summary>The file has more than one YAML document.</summary>
    public sealed record SeveralDocuments : AppSpecProblem
    {
        internal SeveralDocuments(string path, TextRange? range, int count)
            : base(path, range)
        {
            Count = count;
        }

        /// <summary>How many it has.</summary>
        public int Count { get; }

        /// <inheritdoc />
        public override string Message => $"The file has {Count} YAML documents. Merge them into one.";
    }

    /// <summary>The file uses an anchor or an alias, which no setting needs.</summary>
    public sealed record AnchorOrAlias : AppSpecProblem
    {
        internal AnchorOrAlias(string path, TextRange? range)
            : base(path, range) { }

        /// <inheritdoc />
        public override string Message => "The file uses an anchor or an alias (& or *). Write the value out in full.";
    }

    /// <summary>The file uses a tag, which could change what a value is.</summary>
    public sealed record Tag : AppSpecProblem
    {
        internal Tag(string path, TextRange? range)
            : base(path, range) { }

        /// <inheritdoc />
        public override string Message => "The file uses a tag, a value that starts with !. Remove the tag.";
    }

    /// <summary>A key is not a string.</summary>
    public sealed record KeyNotAString : AppSpecProblem
    {
        internal KeyNotAString(string path, TextRange? range)
            : base(path, range) { }

        /// <inheritdoc />
        public override string Message => "The name of a field has to be text.";
    }

    /// <summary>A mapping of fields goes here.</summary>
    public sealed record NotAMapping : AppSpecProblem
    {
        internal NotAMapping(string path, TextRange? range)
            : base(path, range) { }

        /// <inheritdoc />
        public override string Message => "Fields with values go here, not a single value or a list.";
    }

    /// <summary>A list goes here.</summary>
    public sealed record NotAList : AppSpecProblem
    {
        internal NotAList(string path, TextRange? range)
            : base(path, range) { }

        /// <inheritdoc />
        public override string Message => "A list goes here.";
    }

    /// <summary>A single value goes here, not a mapping or a list.</summary>
    public sealed record NotASingleValue : AppSpecProblem
    {
        internal NotASingleValue(string path, TextRange? range)
            : base(path, range) { }

        /// <inheritdoc />
        public override string Message => "A single value goes here, not fields or a list.";
    }

    /// <summary>A whole number goes here.</summary>
    public sealed record NotAWholeNumber : AppSpecProblem
    {
        internal NotAWholeNumber(string path, TextRange? range, string value)
            : base(path, range)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message => $"{Value} is not a whole number. Write a whole number, such as 2.";
    }

    /// <summary>A string goes here. Quoting a value makes it one.</summary>
    public sealed record NotAString : AppSpecProblem
    {
        internal NotAString(string path, TextRange? range, string value)
            : base(path, range)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message => $"{Value} is not text. Put the value in quotes.";
    }

    /// <summary><c>true</c> or <c>false</c> goes here.</summary>
    public sealed record NotABoolean : AppSpecProblem
    {
        internal NotABoolean(string path, TextRange? range, string value)
            : base(path, range)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message => $"The value has to be true or false, not {Value}.";
    }

    /// <summary>A string or a number goes here.</summary>
    public sealed record NotAStringOrNumber : AppSpecProblem
    {
        internal NotAStringOrNumber(string path, TextRange? range, string value)
            : base(path, range)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message => $"The value has to be text or a number, not {Value}.";
    }

    /// <summary>A field the file cannot have here.</summary>
    public sealed record UnknownField : AppSpecProblem
    {
        internal UnknownField(string path, TextRange? range, string name, ValueList<string> known)
            : base(path, range)
        {
            Name = name;
            Known = known;
        }

        /// <summary>The field.</summary>
        public string Name { get; }

        /// <summary>The fields this place can have, which may be none.</summary>
        public ValueList<string> Known { get; }

        /// <inheritdoc />
        public override string Message =>
            Known.Count == 0
                ? $"The field {Name} does not belong here, where no fields can be. Remove it."
                : $"The field {Name} does not belong here. Use one of {Join(Known)}.";
    }

    /// <summary>A field that a mapping has more than once. The problem is where it is repeated.</summary>
    public sealed record DuplicateField : AppSpecProblem
    {
        internal DuplicateField(string path, TextRange? range, string name)
            : base(path, range)
        {
            Name = name;
        }

        /// <summary>The field.</summary>
        public string Name { get; }

        /// <inheritdoc />
        public override string Message => $"The field {Name} is here twice. Remove one of them.";
    }

    /// <summary>A field the file has to have.</summary>
    public sealed record MissingField : AppSpecProblem
    {
        internal MissingField(string path, TextRange? range, string name)
            : base(path, range)
        {
            Name = name;
        }

        /// <summary>The field.</summary>
        public string Name { get; }

        /// <inheritdoc />
        public override string Message => $"The field {Name} is missing. Add it.";
    }

    /// <summary>A field the file has to have, which has only one value.</summary>
    public sealed record MissingConstant : AppSpecProblem
    {
        internal MissingConstant(string path, TextRange? range, string name, string value)
            : base(path, range)
        {
            Name = name;
            Value = value;
        }

        /// <summary>The field.</summary>
        public string Name { get; }

        /// <summary>The only value it can have.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message => $"The field {Name} is missing. Add it, with the value {Value}.";
    }

    /// <summary>A field with another value than the only one it can have.</summary>
    public sealed record NotTheConstant : AppSpecProblem
    {
        internal NotTheConstant(string path, TextRange? range, string name, string expected, string value)
            : base(path, range)
        {
            Name = name;
            Expected = expected;
            Value = value;
        }

        /// <summary>The field.</summary>
        public string Name { get; }

        /// <summary>The only value it can have.</summary>
        public string Expected { get; }

        /// <summary>The value it has.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message => $"{Name} has to be {Expected}, not {Value}.";
    }

    /// <summary>A mapping that sets none of its fields, which has to set at least one.</summary>
    public sealed record NoneSet : AppSpecProblem
    {
        internal NoneSet(string path, TextRange? range, ValueList<string> fields)
            : base(path, range)
        {
            Fields = fields;
        }

        /// <summary>Its fields.</summary>
        public ValueList<string> Fields { get; }

        /// <inheritdoc />
        public override string Message => $"Set at least one of the fields {Join(Fields)}.";
    }

    /// <summary>A choice that sets none, or more than one, of the fields it chooses between.</summary>
    public sealed record NotOneOf : AppSpecProblem
    {
        internal NotOneOf(string path, TextRange? range, ValueList<string> choices)
            : base(path, range)
        {
            Choices = choices;
        }

        /// <summary>The fields of which exactly one is set.</summary>
        public ValueList<string> Choices { get; }

        /// <inheritdoc />
        public override string Message => $"Set exactly one of the fields {Join(Choices)}.";
    }

    /// <summary>A whole number outside the range the field allows.</summary>
    public sealed record OutOfRange : AppSpecProblem
    {
        internal OutOfRange(string path, TextRange? range, string value, int min, int max)
            : base(path, range)
        {
            Value = value;
            Min = min;
            Max = max;
        }

        /// <summary>The number, as the file writes it.</summary>
        public string Value { get; }

        /// <summary>The smallest number allowed.</summary>
        public int Min { get; }

        /// <summary>The largest number allowed.</summary>
        public int Max { get; }

        /// <inheritdoc />
        public override string Message => $"{Value} is not allowed here. Write a number from {Min} to {Max}.";
    }

    /// <summary>A whole number that is not a runtime version.</summary>
    public sealed record NotARuntimeVersion : AppSpecProblem
    {
        internal NotARuntimeVersion(string path, TextRange? range, string value, int first)
            : base(path, range)
        {
            Value = value;
            First = first;
        }

        /// <summary>The number, as the file writes it.</summary>
        public string Value { get; }

        /// <summary>The first runtime version.</summary>
        public int First { get; }

        /// <inheritdoc />
        public override string Message => $"{Value} is not a runtime version. The first runtime version is {First}.";
    }

    /// <summary>A name that is not an environment's, such as <c>prod</c> for <c>production</c>.</summary>
    public sealed record UnknownEnvironment : AppSpecProblem
    {
        internal UnknownEnvironment(string path, TextRange? range, string name)
            : base(path, range)
        {
            Name = name;
        }

        /// <summary>The name.</summary>
        public string Name { get; }

        /// <inheritdoc />
        public override string Message =>
            $"{Name} is not an environment. Use production, or a test environment such as tt02.";
    }

    /// <summary>Autoscaling's <c>min</c> is more than its <c>max</c>.</summary>
    public sealed record MinAboveMax : AppSpecProblem
    {
        internal MinAboveMax(string path, TextRange? range, int min, int max)
            : base(path, range)
        {
            Min = min;
            Max = max;
        }

        /// <summary>The value of <c>min</c>.</summary>
        public int Min { get; }

        /// <summary>The value of <c>max</c>.</summary>
        public int Max { get; }

        /// <inheritdoc />
        public override string Message => $"min ({Min}) is more than max ({Max}). Lower min, or raise max.";
    }

    /// <summary>The CPU request is more than the CPU limit.</summary>
    public sealed record CpuRequestAboveLimit : AppSpecProblem
    {
        internal CpuRequestAboveLimit(string path, TextRange? range, string request, string limit)
            : base(path, range)
        {
            Request = request;
            Limit = limit;
        }

        /// <summary>The request, as written.</summary>
        public string Request { get; }

        /// <summary>The limit, as written.</summary>
        public string Limit { get; }

        /// <inheritdoc />
        public override string Message =>
            $"The CPU request ({Request}) is more than the CPU limit ({Limit}). Lower the request, or raise the limit.";
    }

    /// <summary>The memory request is more than the memory limit.</summary>
    public sealed record MemoryRequestAboveLimit : AppSpecProblem
    {
        internal MemoryRequestAboveLimit(string path, TextRange? range, string request, string limit)
            : base(path, range)
        {
            Request = request;
            Limit = limit;
        }

        /// <summary>The request, as written.</summary>
        public string Request { get; }

        /// <summary>The limit, as written.</summary>
        public string Limit { get; }

        /// <inheritdoc />
        public override string Message =>
            $"The memory request ({Request}) is more than the memory limit ({Limit}). Lower the request, or raise the limit.";
    }

    /// <summary>A value that is not an amount of CPU, such as <c>250m</c> or <c>0.5</c>.</summary>
    public sealed record NotACpuQuantity : AppSpecProblem
    {
        internal NotACpuQuantity(string path, TextRange? range, string value)
            : base(path, range)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message =>
            $"{Value} is not an amount of CPU. Write millicores, such as 250m, or cores, such as 1 or 0.5.";
    }

    /// <summary>A value that is not an amount of memory, such as <c>512Mi</c> or <c>1Gi</c>.</summary>
    public sealed record NotAMemoryQuantity : AppSpecProblem
    {
        internal NotAMemoryQuantity(string path, TextRange? range, string value)
            : base(path, range)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message => $"{Value} is not an amount of memory. Write Mi or Gi, such as 512Mi or 1Gi.";
    }

    /// <summary><c>all</c> is <c>false</c>, which it cannot be. The secrets an app reads are listed in <c>names</c>.</summary>
    public sealed record AllIsFalse : AppSpecProblem
    {
        internal AllIsFalse(string path, TextRange? range)
            : base(path, range) { }

        /// <inheritdoc />
        public override string Message =>
            "all can only be true. Remove all, and list the shared secrets the app uses under names.";
    }

    /// <summary>A name that is not a secret's: 1 to 127 letters, digits and hyphens.</summary>
    public sealed record NotASecretName : AppSpecProblem
    {
        internal NotASecretName(string path, TextRange? range, string value)
            : base(path, range)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message =>
            $"{Value} is not the name of a secret. Use 1 to 127 letters, digits and hyphens.";
    }

    /// <summary>A secret is in the list twice.</summary>
    public sealed record DuplicateSecretName : AppSpecProblem
    {
        internal DuplicateSecretName(string path, TextRange? range, string name)
            : base(path, range)
        {
            Name = name;
        }

        /// <summary>The secret.</summary>
        public string Name { get; }

        /// <inheritdoc />
        public override string Message => $"{Name} is in the list twice. Remove one of them.";
    }

    /// <summary>
    /// A value that is not a client id: a GUID in lower case, such as <c>00000000-0000-0000-0000-000000000000</c>.
    /// </summary>
    public sealed record NotAClientId : AppSpecProblem
    {
        internal NotAClientId(string path, TextRange? range, string value)
            : base(path, range)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message =>
            $"{Value} is not a client id. Write the client id of the identity in Microsoft Entra ID in lower case, such as "
            + "0f8fad5b-d9cb-469f-a165-70867728950e.";
    }

    /// <summary>
    /// A value that is not the first part of a host: 1 to 63 lower case letters, digits and hyphens, with no hyphen
    /// first or last.
    /// </summary>
    public sealed record NotAHostName : AppSpecProblem
    {
        internal NotAHostName(string path, TextRange? range, string value)
            : base(path, range)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message =>
            $"{Value} is not a host name. Write only the first part of the host, such as example-owner for "
            + "example-owner.apps.altinn.no, in lower case letters, digits and hyphens.";
    }

    /// <summary>
    /// A value that is not a path the app can answer under: a path that starts and ends with <c>/</c>, of names of
    /// letters, digits, <c>.</c>, <c>_</c>, <c>~</c> and <c>-</c>, at most <see cref="AppRoutes.MaxPathLength"/>
    /// characters long.
    /// </summary>
    public sealed record NotARoutePath : AppSpecProblem
    {
        internal NotARoutePath(string path, TextRange? range, string value)
            : base(path, range)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message =>
            $"{Value} is not a path the app can answer under. Start and end it with /, such as /api/, and use letters, "
            + $"digits, ., _, ~ and -, at most {AppRoutes.MaxPathLength} characters.";
    }

    /// <summary>A value is in the list twice.</summary>
    public sealed record DuplicateValue : AppSpecProblem
    {
        internal DuplicateValue(string path, TextRange? range, string value)
            : base(path, range)
        {
            Value = value;
        }

        /// <summary>The value.</summary>
        public string Value { get; }

        /// <inheritdoc />
        public override string Message => $"{Value} is in the list twice. Remove one of them.";
    }
}
