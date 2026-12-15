using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Common.Serialization;

namespace Altinn.Studio.Common.Domain.App;

/// <summary>
/// The authorization policy of a forms app as it is written: an XACML 3.0 policy. It knows where things are written and
/// nothing of what they mean: <see cref="FormsPolicyParser"/> gives what a rule says, and
/// <see cref="FormsPolicyWriter"/> changes it through <see cref="Edit"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class FormsPolicyDocument : IAppDocument
{
    /// <summary>The namespace of the elements of an XACML 3.0 policy.</summary>
    public const string XacmlNamespace = "urn:oasis:names:tc:xacml:3.0:core:schema:wd-17";

    internal const string PolicyName = "Policy";
    internal const string RuleName = "Rule";

    private readonly XmlSource _xml;

    private FormsPolicyDocument(TextContent content, XmlSource xml)
    {
        Content = content;
        _xml = xml;
        var rules = new List<PolicyRuleEntry>();
        if (xml.Root.Is(XacmlNamespace, PolicyName))
        {
            foreach (XmlSourceElement child in xml.Root.Children)
            {
                if (child.Is(XacmlNamespace, RuleName))
                {
                    rules.Add(new PolicyRuleEntry(this, child, rules.Count, Range(child)));
                }
            }

            Problems = [];
        }
        else
        {
            // An XACML 2.0 policy names its parts otherwise. Read as 3.0, its rules would match every request.
            Problems = [new AppFileProblem(AppFileProblemKind.WrongType, "/", Range(xml.Root))];
        }

        Rules = [.. rules];
    }

    /// <summary>The text of the file.</summary>
    public TextContent Content { get; }

    /// <summary>
    /// The rules of the policy, each a place to read from and to write to, in the order they are written. Empty when
    /// <see cref="Problems"/> says the file is not an XACML 3.0 policy.
    /// </summary>
    public ValueList<PolicyRuleEntry> Rules { get; }

    /// <summary>What kept the document from finding its parts: a file that is not an XACML 3.0 policy.</summary>
    public ValueList<AppFileProblem> Problems { get; }

    internal XmlSourceElement Root => _xml.Root;

    /// <summary>Parses the bytes of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        ReadOnlySpan<byte> utf8,
        [NotNullWhen(true)] out FormsPolicyDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        if (TextContent.TryDecode(utf8, out TextContent? content))
        {
            return TryParse(content, out document, out error);
        }

        document = null;
        error = new AppFileError.NotUtf8();
        return false;
    }

    /// <summary>Parses the text of the file, or says why nothing in it can be read.</summary>
    public static bool TryParse(
        TextContent content,
        [NotNullWhen(true)] out FormsPolicyDocument? document,
        [NotNullWhen(false)] out AppFileError? error
    )
    {
        SerializationCompat.ThrowIfNull(content, nameof(content));
        if (XmlSource.TryRead(content.Value, out XmlSource? xml, out XmlReadError problem))
        {
            document = new FormsPolicyDocument(content, xml);
            error = null;
            return true;
        }

        document = null;
        error = new AppFileError.NotXml(new TextPosition(problem.Line, problem.Column), problem.Message);
        return false;
    }

    /// <summary>Starts a set of changes to the file, for one or more writers.</summary>
    public AppFileEdit Edit() => new(this, Content, _xml);

    // Where an element is written. Parsers ask when they have a problem to report.
    internal TextRange Range(XmlSourceElement element)
    {
        using var lines = new TextLines(Content.Value);
        return lines.Range(element.Start, element.End);
    }
}

/// <summary>
/// One rule of the policy in a policy file: a place to read from and to write to. What the rule says is for
/// <see cref="FormsPolicyParser"/> to give.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class PolicyRuleEntry
{
    internal PolicyRuleEntry(FormsPolicyDocument document, XmlSourceElement node, int index, TextRange range)
    {
        Document = document;
        Node = node;
        Index = index;
        Range = range;
    }

    /// <summary>The position among the rules, from 0.</summary>
    public int Index { get; }

    /// <summary>Where the rule is written.</summary>
    public TextRange Range { get; }

    internal FormsPolicyDocument Document { get; }

    internal XmlSourceElement Node { get; }
}
