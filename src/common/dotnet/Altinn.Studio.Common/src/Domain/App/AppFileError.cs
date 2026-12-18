namespace Altinn.Studio.Common.Domain.App;

/// <summary>Why a file of an app could not be parsed at all, so that nothing in it can be read or changed.</summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
abstract record AppFileError
{
    private AppFileError() { }

    /// <summary>The file is not UTF-8.</summary>
    public sealed record NotUtf8 : AppFileError
    {
        internal NotUtf8() { }
    }

    /// <summary>The file is not JSON as the app reads it, which allows comments and trailing commas.</summary>
    public sealed record NotJson : AppFileError
    {
        internal NotJson(TextPosition position, string parserMessage)
        {
            Position = position;
            ParserMessage = parserMessage;
        }

        /// <summary>Where the file stops being JSON.</summary>
        public TextPosition Position { get; }

        /// <summary>The parser's own description, in English, for logs rather than for users.</summary>
        public string ParserMessage { get; }
    }

    /// <summary>The file is JSON, but not an object, which every configuration file of an app is.</summary>
    public sealed record NotAnObject : AppFileError
    {
        internal NotAnObject() { }
    }

    /// <summary>The file is not XML. A file with a document type declaration is not read either.</summary>
    public sealed record NotXml : AppFileError
    {
        internal NotXml(TextPosition position, string parserMessage)
        {
            Position = position;
            ParserMessage = parserMessage;
        }

        /// <summary>Where the file stops being XML.</summary>
        public TextPosition Position { get; }

        /// <summary>The parser's own description, in English, for logs rather than for users.</summary>
        public string ParserMessage { get; }
    }

    /// <summary>The file is not one YAML document of mappings, lists and values, without aliases.</summary>
    public sealed record NotYaml : AppFileError
    {
        internal NotYaml(TextPosition position, string parserMessage)
        {
            Position = position;
            ParserMessage = parserMessage;
        }

        /// <summary>Where the file stops being YAML that is read.</summary>
        public TextPosition Position { get; }

        /// <summary>The parser's own description, in English, for logs rather than for users.</summary>
        public string ParserMessage { get; }
    }
}
