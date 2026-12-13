using System.Collections.Generic;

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
    private AppSpecProblem(string path)
    {
        Path = path;
    }

    /// <summary>Where in the file, as a JSON pointer such as <c>/spec/scaling</c>.</summary>
    public string Path { get; }

    /// <summary>The file is not UTF-8.</summary>
    public sealed record NotUtf8 : AppSpecProblem
    {
        internal NotUtf8(string path)
            : base(path) { }
    }

    /// <summary>The file is not YAML.</summary>
    public sealed record NotYaml : AppSpecProblem
    {
        internal NotYaml(string path, int line, int column, string parserMessage)
            : base(path)
        {
            Line = line;
            Column = column;
            ParserMessage = parserMessage;
        }

        /// <summary>The line where the parser stopped, from 1.</summary>
        public int Line { get; }

        /// <summary>The column where the parser stopped, from 1.</summary>
        public int Column { get; }

        /// <summary>The YAML parser's own description, in English, for logs rather than for users.</summary>
        public string ParserMessage { get; }
    }

    /// <summary>
    /// The file nests mappings and lists deeper than any valid file does, so it is not read further.
    /// </summary>
    public sealed record TooDeep : AppSpecProblem
    {
        internal TooDeep(string path, int line, int column, int maxDepth)
            : base(path)
        {
            Line = line;
            Column = column;
            MaxDepth = maxDepth;
        }

        /// <summary>The line where the file first nests too deep, from 1.</summary>
        public int Line { get; }

        /// <summary>The column where the file first nests too deep, from 1.</summary>
        public int Column { get; }

        /// <summary>How deep the file can nest.</summary>
        public int MaxDepth { get; }
    }

    /// <summary>
    /// The file is valid, but the record of its spec is larger than the build can write on the image, which only a file
    /// with far more values than an app needs gives.
    /// </summary>
    public sealed record RecordTooLarge : AppSpecProblem
    {
        internal RecordTooLarge(string path, int maxKibibytes)
            : base(path)
        {
            MaxKibibytes = maxKibibytes;
        }

        /// <summary>How large the record can be, in KiB.</summary>
        public int MaxKibibytes { get; }
    }

    /// <summary>The file has no YAML document.</summary>
    public sealed record Empty : AppSpecProblem
    {
        internal Empty(string path)
            : base(path) { }
    }

    /// <summary>The file has more than one YAML document.</summary>
    public sealed record SeveralDocuments : AppSpecProblem
    {
        internal SeveralDocuments(string path, int count)
            : base(path)
        {
            Count = count;
        }

        /// <summary>How many it has.</summary>
        public int Count { get; }
    }

    /// <summary>The file uses an anchor or an alias, which no setting needs.</summary>
    public sealed record AnchorOrAlias : AppSpecProblem
    {
        internal AnchorOrAlias(string path)
            : base(path) { }
    }

    /// <summary>The file uses a tag, which could change what a value is.</summary>
    public sealed record Tag : AppSpecProblem
    {
        internal Tag(string path)
            : base(path) { }
    }

    /// <summary>A key is not a string.</summary>
    public sealed record KeyNotAString : AppSpecProblem
    {
        internal KeyNotAString(string path)
            : base(path) { }
    }

    /// <summary>A mapping of fields goes here.</summary>
    public sealed record NotAMapping : AppSpecProblem
    {
        internal NotAMapping(string path)
            : base(path) { }
    }

    /// <summary>A list goes here.</summary>
    public sealed record NotAList : AppSpecProblem
    {
        internal NotAList(string path)
            : base(path) { }
    }

    /// <summary>A single value goes here, not a mapping or a list.</summary>
    public sealed record NotASingleValue : AppSpecProblem
    {
        internal NotASingleValue(string path)
            : base(path) { }
    }

    /// <summary>A whole number goes here.</summary>
    public sealed record NotAWholeNumber : AppSpecProblem
    {
        internal NotAWholeNumber(string path, string value)
            : base(path)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }
    }

    /// <summary>A string goes here. Quoting a value makes it one.</summary>
    public sealed record NotAString : AppSpecProblem
    {
        internal NotAString(string path, string value)
            : base(path)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }
    }

    /// <summary><c>true</c> or <c>false</c> goes here.</summary>
    public sealed record NotABoolean : AppSpecProblem
    {
        internal NotABoolean(string path, string value)
            : base(path)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }
    }

    /// <summary>A string or a number goes here.</summary>
    public sealed record NotAStringOrNumber : AppSpecProblem
    {
        internal NotAStringOrNumber(string path, string value)
            : base(path)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }
    }

    /// <summary>A field the file cannot have here.</summary>
    public sealed record UnknownField : AppSpecProblem
    {
        internal UnknownField(string path, string name, ValueList<string> known)
            : base(path)
        {
            Name = name;
            Known = known;
        }

        /// <summary>The field.</summary>
        public string Name { get; }

        /// <summary>The fields this place can have, which may be none.</summary>
        public ValueList<string> Known { get; }
    }

    /// <summary>A field the file has to have.</summary>
    public sealed record MissingField : AppSpecProblem
    {
        internal MissingField(string path, string name)
            : base(path)
        {
            Name = name;
        }

        /// <summary>The field.</summary>
        public string Name { get; }
    }

    /// <summary>A field the file has to have, which has only one value.</summary>
    public sealed record MissingConstant : AppSpecProblem
    {
        internal MissingConstant(string path, string name, string value)
            : base(path)
        {
            Name = name;
            Value = value;
        }

        /// <summary>The field.</summary>
        public string Name { get; }

        /// <summary>The only value it can have.</summary>
        public string Value { get; }
    }

    /// <summary>A field with another value than the only one it can have.</summary>
    public sealed record NotTheConstant : AppSpecProblem
    {
        internal NotTheConstant(string path, string name, string expected, string value)
            : base(path)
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
    }

    /// <summary>A mapping that sets none of its fields, which has to set at least one.</summary>
    public sealed record NoneSet : AppSpecProblem
    {
        internal NoneSet(string path, ValueList<string> fields)
            : base(path)
        {
            Fields = fields;
        }

        /// <summary>Its fields.</summary>
        public ValueList<string> Fields { get; }
    }

    /// <summary>A choice that sets none, or more than one, of the fields it chooses between.</summary>
    public sealed record NotOneOf : AppSpecProblem
    {
        internal NotOneOf(string path, ValueList<string> choices)
            : base(path)
        {
            Choices = choices;
        }

        /// <summary>The fields of which exactly one is set.</summary>
        public ValueList<string> Choices { get; }
    }

    /// <summary>A whole number outside the range the field allows.</summary>
    public sealed record OutOfRange : AppSpecProblem
    {
        internal OutOfRange(string path, string value, int min, int max)
            : base(path)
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
    }

    /// <summary>A whole number that is not a runtime version.</summary>
    public sealed record NotARuntimeVersion : AppSpecProblem
    {
        internal NotARuntimeVersion(string path, string value, int first)
            : base(path)
        {
            Value = value;
            First = first;
        }

        /// <summary>The number, as the file writes it.</summary>
        public string Value { get; }

        /// <summary>The first runtime version.</summary>
        public int First { get; }
    }

    /// <summary>A name that is not an environment's, such as <c>prod</c> for <c>production</c>.</summary>
    public sealed record UnknownEnvironment : AppSpecProblem
    {
        internal UnknownEnvironment(string path, string name)
            : base(path)
        {
            Name = name;
        }

        /// <summary>The name.</summary>
        public string Name { get; }
    }

    /// <summary>Autoscaling's <c>min</c> is more than its <c>max</c>.</summary>
    public sealed record MinAboveMax : AppSpecProblem
    {
        internal MinAboveMax(string path, int min, int max)
            : base(path)
        {
            Min = min;
            Max = max;
        }

        /// <summary>The value of <c>min</c>.</summary>
        public int Min { get; }

        /// <summary>The value of <c>max</c>.</summary>
        public int Max { get; }
    }

    /// <summary>The CPU request is more than the CPU limit.</summary>
    public sealed record CpuRequestAboveLimit : AppSpecProblem
    {
        internal CpuRequestAboveLimit(string path, string request, string limit)
            : base(path)
        {
            Request = request;
            Limit = limit;
        }

        /// <summary>The request, as written.</summary>
        public string Request { get; }

        /// <summary>The limit, as written.</summary>
        public string Limit { get; }
    }

    /// <summary>The memory request is more than the memory limit.</summary>
    public sealed record MemoryRequestAboveLimit : AppSpecProblem
    {
        internal MemoryRequestAboveLimit(string path, string request, string limit)
            : base(path)
        {
            Request = request;
            Limit = limit;
        }

        /// <summary>The request, as written.</summary>
        public string Request { get; }

        /// <summary>The limit, as written.</summary>
        public string Limit { get; }
    }

    /// <summary>A value that is not an amount of CPU, such as <c>250m</c> or <c>0.5</c>.</summary>
    public sealed record NotACpuQuantity : AppSpecProblem
    {
        internal NotACpuQuantity(string path, string value)
            : base(path)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }
    }

    /// <summary>A value that is not an amount of memory, such as <c>512Mi</c> or <c>1Gi</c>.</summary>
    public sealed record NotAMemoryQuantity : AppSpecProblem
    {
        internal NotAMemoryQuantity(string path, string value)
            : base(path)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }
    }

    /// <summary><c>all</c> is <c>false</c>, which it cannot be. The secrets an app reads are listed in <c>names</c>.</summary>
    public sealed record AllIsFalse : AppSpecProblem
    {
        internal AllIsFalse(string path)
            : base(path) { }
    }

    /// <summary>A name that is not a secret's: 1 to 127 letters, digits and hyphens.</summary>
    public sealed record NotASecretName : AppSpecProblem
    {
        internal NotASecretName(string path, string value)
            : base(path)
        {
            Value = value;
        }

        /// <summary>The value as written.</summary>
        public string Value { get; }
    }

    /// <summary>A secret is in the list twice.</summary>
    public sealed record DuplicateSecretName : AppSpecProblem
    {
        internal DuplicateSecretName(string path, string name)
            : base(path)
        {
            Name = name;
        }

        /// <summary>The secret.</summary>
        public string Name { get; }
    }
}
