using System;
using System.Collections.Generic;
using System.Linq;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain.App;

using Assert = Xunit.Assert;

public sealed class PolicyDocumentTests
{
    private const string Xacml = "urn:oasis:names:tc:xacml:3.0:core:schema:wd-17";
    private const string Subject = "urn:oasis:names:tc:xacml:1.0:subject-category:access-subject";
    private const string Resource = "urn:oasis:names:tc:xacml:3.0:attribute-category:resource";
    private const string ActionCategory = "urn:oasis:names:tc:xacml:3.0:attribute-category:action";
    private const string ActionId = "urn:oasis:names:tc:xacml:1.0:action:action-id";
    private const string Equal = "urn:oasis:names:tc:xacml:1.0:function:string-equal";
    private const string IgnoringCase = "urn:oasis:names:tc:xacml:3.0:function:string-equal-ignore-case";

    private static FormsPolicyDocument Document(string text)
    {
        Assert.True(FormsPolicyDocument.TryParse(TextContent.From(text).Encode(), out var document, out var error));
        Assert.Null(error);
        return document;
    }

    // A policy with the rules given, each on lines of its own, as Altinn Studio writes one.
    private static FormsPolicyDocument Policy(params string[] rules) =>
        Document(
            $"<xacml:Policy xmlns:xacml=\"{Xacml}\" PolicyId=\"p\">\n  <xacml:Target />\n"
                + string.Concat(rules.Select(rule => rule + "\n"))
                + "</xacml:Policy>"
        );

    private static string Rule(string id, params string[] anyOfs) =>
        $"  <xacml:Rule RuleId=\"{id}\" Effect=\"Permit\">\n    <xacml:Target>\n"
        + string.Concat(anyOfs.Select(anyOf => anyOf + "\n"))
        + "    </xacml:Target>\n  </xacml:Rule>";

    private static string AnyOf(params string[] allOfs) =>
        "<xacml:AnyOf>"
        + string.Concat(allOfs.Select(allOf => "<xacml:AllOf>" + allOf + "</xacml:AllOf>"))
        + "</xacml:AnyOf>";

    private static string Match(
        string attributeId,
        string value,
        string category = Subject,
        string function = IgnoringCase,
        string mustBePresent = "false"
    ) =>
        $"<xacml:Match MatchId=\"{function}\">"
        + $"<xacml:AttributeValue DataType=\"http://www.w3.org/2001/XMLSchema#string\">{value}</xacml:AttributeValue>"
        + $"<xacml:AttributeDesignator AttributeId=\"{attributeId}\" Category=\"{category}\" DataType=\"http://www.w3.org/2001/XMLSchema#string\" MustBePresent=\"{mustBePresent}\" />"
        + "</xacml:Match>";

    private static string Action(string action) => Match(ActionId, action, ActionCategory);

    private static PolicyRule Parsed(FormsPolicyDocument document, int index)
    {
        Assert.True(new FormsPolicyParser(document).TryParse(document.Rules[index], out var rule, out var problem));
        Assert.Null(problem);
        return rule;
    }

    private static Dictionary<string, string> Attributes(params string[] pairs)
    {
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < pairs.Length; i += 2)
        {
            attributes[pairs[i]] = pairs[i + 1];
        }

        return attributes;
    }

    [Fact]
    public void ADocumentGivesTheRulesOfThePolicyAsPlacesInTheOrderTheyAreWritten()
    {
        var document = Policy(Rule("a"), "  <xacml:ObligationExpressions />", Rule("b"));

        Assert.Empty(document.Problems);
        Assert.Equal([0, 1], document.Rules.Select(rule => rule.Index));
        Assert.Equal([3, 8], document.Rules.Select(rule => rule.Range.Start.Line));
    }

    [Theory]
    [InlineData(
        "<Policy xmlns=\"urn:oasis:names:tc:xacml:2.0:policy:schema:os\"><Rule RuleId=\"a\" Effect=\"Permit\" /></Policy>"
    )]
    [InlineData("<root />")]
    public void AFileThatIsNotAnXacml3PolicyIsAProblemOfTheDocument(string text)
    {
        var document = Document(text);

        Assert.Empty(document.Rules);
        var problem = Assert.Single(document.Problems);
        Assert.Equal((nameof(AppFileProblemKind.WrongType), "/"), (problem.Kind.ToString(), problem.Path));
    }

    [Fact]
    public void AFileThatIsNotXmlHasNoDocument()
    {
        Assert.False(FormsPolicyDocument.TryParse(TextContent.From("<a>\n<b></a>").Encode(), out _, out var error));
        Assert.Equal(2, Assert.IsType<AppFileError.NotXml>(error).Position.Line);
        Assert.False(FormsPolicyDocument.TryParse([0xFF], out _, out var notUtf8));
        Assert.IsType<AppFileError.NotUtf8>(notUtf8);
    }

    [Fact]
    public void ARuleIsReadAsAltinnAuthorizationReadsItEachCategoryOnItsOwn()
    {
        // The subject and the action share AllOfs, and Altinn authorization asks of each category on its own.
        var document = Policy(
            Rule(
                "a",
                AnyOf(
                    Match("urn:altinn:org", "ttd") + Action("read"),
                    Match("urn:altinn:rolecode", "dagl") + Action("write")
                ),
                AnyOf(
                    Match("urn:altinn:org", "ttd", Resource, Equal) + Match("urn:altinn:app", "myapp", Resource, Equal)
                )
            )
        );

        var rule = Parsed(document, 0);

        Assert.Equal(("a", PolicyEffect.Permit, false), (rule.Id, rule.Effect, rule.HasCondition));
        Assert.Equal(["urn:altinn:org", "urn:altinn:rolecode"], rule.Subjects.Select(s => s.Matches[0].AttributeId));
        Assert.Equal(["read", "write"], rule.Actions.Select(a => a.Matches[0].Value));
        Assert.True(rule.IsFor(Attributes("urn:altinn:org", "TTD")));
        Assert.False(rule.IsFor(Attributes("urn:altinn:rolecode", "priv")));
        Assert.True(rule.Grants("write"));
        Assert.True(V9ServiceOwnerPolicy.Grants(rule, "ttd", "myapp", "read", null));
        Assert.False(V9ServiceOwnerPolicy.Grants(rule, "ttd", "myapp", "write", null));
        Assert.False(rule.Grants("delete"));
        Assert.True(
            rule.Covers(Attributes("urn:altinn:org", "ttd", "urn:altinn:app", "myapp", "urn:altinn:task", "T"))
        );
        Assert.False(rule.Covers(Attributes("urn:altinn:org", "ttd", "urn:altinn:app", "MyApp")));
        Assert.False(rule.Covers(Attributes("urn:altinn:org", "ttd")));
    }

    [Fact]
    public void ARuleWithoutMatchesOfACategoryHoldsForAnyRequestOfIt()
    {
        var document = Policy(
            "  <xacml:Rule RuleId=\"a\" Effect=\" deny \"><xacml:Condition /></xacml:Rule>",
            Rule("b", AnyOf(Action("read")))
        );

        var any = Parsed(document, 0);
        Assert.Equal((PolicyEffect.Deny, true), (any.Effect, any.HasCondition));
        Assert.True(any.IsFor(Attributes()));
        Assert.True(any.Covers(Attributes("urn:altinn:org", "ttd")));
        Assert.True(any.Grants("anything"));
        var reading = Parsed(document, 1);
        Assert.True(reading.IsFor(Attributes("urn:altinn:org", "ttd")));
        Assert.False(reading.Grants("write"));
    }

    [Theory]
    [InlineData("false", Equal, "T", "True")]
    [InlineData("false", Equal, "t", "False")]
    [InlineData("false", Equal, null, "False")]
    [InlineData("true", Equal, null, "")]
    [InlineData("false", "urn:oasis:names:tc:xacml:1.0:function:string-is-in", "T", "True")]
    [InlineData("false", "urn:oasis:names:tc:xacml:1.0:function:string-regexp-match", "T", "")]
    public void WhatCannotBeToldOfAMatchIsNeitherTrueNorFalse(
        string mustBePresent,
        string function,
        string? task,
        string holds
    )
    {
        var document = Policy(Rule("a", AnyOf(Match("urn:altinn:task", "T", Resource, function, mustBePresent))));
        var resource = task is null ? Attributes() : Attributes("urn:altinn:task", task);

        Assert.Equal(holds, Parsed(document, 0).Covers(resource)?.ToString() ?? "");
    }

    [Theory]
    [InlineData("<xacml:Rule Effect=\"Permit\" />", "Missing", "/Policy/Rule[2]/@RuleId")]
    [InlineData("<xacml:Rule RuleId=\"\" Effect=\"Permit\" />", "Missing", "/Policy/Rule[2]/@RuleId")]
    [InlineData("<xacml:Rule RuleId=\"b\" />", "Missing", "/Policy/Rule[2]/@Effect")]
    [InlineData("<xacml:Rule RuleId=\"b\" Effect=\"Allow\" />", "WrongType", "/Policy/Rule[2]/@Effect")]
    [InlineData(
        "<xacml:Rule RuleId=\"b\" Effect=\"Permit\"><xacml:Target /><xacml:Target /></xacml:Rule>",
        "Repeated",
        "/Policy/Rule[2]/Target"
    )]
    [InlineData(
        "<xacml:Rule RuleId=\"b\" Effect=\"Permit\"><xacml:Target><xacml:AnyOf /></xacml:Target></xacml:Rule>",
        "Missing",
        "/Policy/Rule[2]/Target/AnyOf[1]/AllOf"
    )]
    [InlineData(
        "<xacml:Rule RuleId=\"b\" Effect=\"Permit\"><xacml:Target><xacml:AnyOf><xacml:AllOf /></xacml:AnyOf></xacml:Target></xacml:Rule>",
        "Missing",
        "/Policy/Rule[2]/Target/AnyOf[1]/AllOf[1]/Match"
    )]
    [InlineData(
        "<xacml:Rule RuleId=\"b\" Effect=\"Permit\"><xacml:Target><xacml:AllOf /></xacml:Target></xacml:Rule>",
        "WrongType",
        "/Policy/Rule[2]/Target/AllOf"
    )]
    [InlineData(
        "<xacml:Rule RuleId=\"b\" Effect=\"Permit\"><xacml:Target><xacml:AnyOf><xacml:AllOf><xacml:Match MatchId=\"urn:x\" /></xacml:AllOf></xacml:AnyOf></xacml:Target></xacml:Rule>",
        "WrongType",
        "/Policy/Rule[2]/Target/AnyOf[1]/AllOf[1]/Match[1]/@MatchId"
    )]
    [InlineData(
        "<xacml:Rule RuleId=\"b\" Effect=\"Permit\"><xacml:Target><xacml:AnyOf><xacml:AllOf><xacml:Match MatchId=\"urn:oasis:names:tc:xacml:1.0:function:string-equal\"><xacml:AttributeValue DataType=\"s\">v</xacml:AttributeValue></xacml:Match></xacml:AllOf></xacml:AnyOf></xacml:Target></xacml:Rule>",
        "Missing",
        "/Policy/Rule[2]/Target/AnyOf[1]/AllOf[1]/Match[1]/AttributeDesignator"
    )]
    [InlineData(
        "<xacml:Rule RuleId=\"b\" Effect=\"Permit\"><xacml:Target><xacml:AnyOf><xacml:AllOf><xacml:Match MatchId=\"urn:oasis:names:tc:xacml:1.0:function:string-equal\"><xacml:AttributeValue DataType=\"s\">v</xacml:AttributeValue><xacml:AttributeDesignator AttributeId=\"a\" Category=\"c\" DataType=\"s\" MustBePresent=\"maybe\" /></xacml:Match></xacml:AllOf></xacml:AnyOf></xacml:Target></xacml:Rule>",
        "WrongType",
        "/Policy/Rule[2]/Target/AnyOf[1]/AllOf[1]/Match[1]/AttributeDesignator/@MustBePresent"
    )]
    public void ARuleThatDoesNotParseGivesAProblemAndDoesNotKeepTheOthersBack(string rule, string kind, string path)
    {
        var document = Policy(Rule("a"), "  " + rule, Rule("c"));
        var parser = new FormsPolicyParser(document);

        Assert.False(parser.TryParse(document.Rules[1], out _, out var problem));
        Assert.Equal((kind, path), (problem.Kind.ToString(), problem.Path));
        Assert.Equal(7, problem.Range.Start.Line);
        Assert.True(parser.TryParse(document.Rules[0], out _, out _));
        Assert.True(parser.TryParse(document.Rules[2], out _, out _));
    }

    [Fact]
    public void AParserParsesOnlyItsOwnDocument()
    {
        var (one, other) = (Policy(Rule("a")), Policy(Rule("a")));
        Assert.Throws<ArgumentException>(() => new FormsPolicyParser(one).TryParse(other.Rules[0], out _, out _));
    }

    [Fact]
    public void ARuleIsAddedAfterTheRulesBeforeTheObligationsAndNumberedAfterTheHighestNumber()
    {
        var document = Document(
            "<xacml:Policy xmlns:xacml=\"urn:oasis:names:tc:xacml:3.0:core:schema:wd-17\">\r\n"
                + "\t<xacml:Rule RuleId=\"urn:altinn:example:ruleid:2\" Effect=\"Permit\" />\r\n"
                + "\t<xacml:Rule RuleId=\"urn:altinn:custom:ruleid:7\" Effect=\"Permit\" />\r\n"
                + "\t<xacml:Rule RuleId=\"other:9\" Effect=\"Permit\" />\r\n"
                + "\t<xacml:ObligationExpressions />\r\n"
                + "</xacml:Policy>"
        );
        var edit = document.Edit();
        var writer = new FormsPolicyWriter(edit);

        var first = writer.AddRule(
            PolicyEffect.Permit,
            "For the service owner & no one else",
            [
                [PolicyAllOf.Of(PolicyMatch.EqualIgnoringCase("urn:altinn:org", "ttd"))],
            ],
            [],
            [PolicyAllOf.Of(PolicyMatch.EqualIgnoringCase(ActionId, "read"))]
        );
        var second = writer.AddRule(PolicyEffect.Deny, "Nothing", [], [], []);

        Assert.Equal(("urn:altinn:custom:ruleid:8", "urn:altinn:custom:ruleid:9"), (first, second));
        Assert.Equal(
            "<xacml:Policy xmlns:xacml=\"urn:oasis:names:tc:xacml:3.0:core:schema:wd-17\">\r\n"
                + "\t<xacml:Rule RuleId=\"urn:altinn:example:ruleid:2\" Effect=\"Permit\" />\r\n"
                + "\t<xacml:Rule RuleId=\"urn:altinn:custom:ruleid:7\" Effect=\"Permit\" />\r\n"
                + "\t<xacml:Rule RuleId=\"other:9\" Effect=\"Permit\" />\r\n"
                + "\t<xacml:Rule RuleId=\"urn:altinn:custom:ruleid:8\" Effect=\"Permit\">\r\n"
                + "\t\t<xacml:Description>For the service owner &amp; no one else</xacml:Description>\r\n"
                + "\t\t<xacml:Target>\r\n"
                + "\t\t\t<xacml:AnyOf>\r\n"
                + "\t\t\t\t<xacml:AllOf>\r\n"
                + "\t\t\t\t\t<xacml:Match MatchId=\"urn:oasis:names:tc:xacml:3.0:function:string-equal-ignore-case\">\r\n"
                + "\t\t\t\t\t\t<xacml:AttributeValue DataType=\"http://www.w3.org/2001/XMLSchema#string\">ttd</xacml:AttributeValue>\r\n"
                + "\t\t\t\t\t\t<xacml:AttributeDesignator AttributeId=\"urn:altinn:org\" Category=\"urn:oasis:names:tc:xacml:1.0:subject-category:access-subject\" DataType=\"http://www.w3.org/2001/XMLSchema#string\" MustBePresent=\"false\" />\r\n"
                + "\t\t\t\t\t</xacml:Match>\r\n"
                + "\t\t\t\t</xacml:AllOf>\r\n"
                + "\t\t\t</xacml:AnyOf>\r\n"
                + "\t\t\t<xacml:AnyOf>\r\n"
                + "\t\t\t\t<xacml:AllOf>\r\n"
                + "\t\t\t\t\t<xacml:Match MatchId=\"urn:oasis:names:tc:xacml:3.0:function:string-equal-ignore-case\">\r\n"
                + "\t\t\t\t\t\t<xacml:AttributeValue DataType=\"http://www.w3.org/2001/XMLSchema#string\">read</xacml:AttributeValue>\r\n"
                + "\t\t\t\t\t\t<xacml:AttributeDesignator AttributeId=\"urn:oasis:names:tc:xacml:1.0:action:action-id\" Category=\"urn:oasis:names:tc:xacml:3.0:attribute-category:action\" DataType=\"http://www.w3.org/2001/XMLSchema#string\" MustBePresent=\"false\" />\r\n"
                + "\t\t\t\t\t</xacml:Match>\r\n"
                + "\t\t\t\t</xacml:AllOf>\r\n"
                + "\t\t\t</xacml:AnyOf>\r\n"
                + "\t\t</xacml:Target>\r\n"
                + "\t</xacml:Rule>\r\n"
                + "\t<xacml:Rule RuleId=\"urn:altinn:custom:ruleid:9\" Effect=\"Deny\">\r\n"
                + "\t\t<xacml:Description>Nothing</xacml:Description>\r\n"
                + "\t\t<xacml:Target />\r\n"
                + "\t</xacml:Rule>\r\n"
                + "\t<xacml:ObligationExpressions />\r\n"
                + "</xacml:Policy>",
            edit.ToContent().Value
        );
    }

    [Fact]
    public void AnAddedRuleReadsBackAsWritten()
    {
        var document = Document($"<Policy xmlns=\"{Xacml}\">\n  <Rule RuleId=\"r\" Effect=\"Permit\" />\n</Policy>");
        var edit = document.Edit();
        ValueList<PolicyAllOf> subjects =
        [
            PolicyAllOf.Of(PolicyMatch.EqualIgnoringCase("urn:altinn:rolecode", "dagl")),
            PolicyAllOf.Of(PolicyMatch.EqualIgnoringCase("urn:altinn:org", "ttd")),
        ];
        ValueList<PolicyAllOf> resources =
        [
            PolicyAllOf.Of(
                PolicyMatch.Equal("urn:altinn:org", "ttd"),
                PolicyMatch.Equal("urn:altinn:app", "myapp"),
                PolicyMatch.Equal("urn:altinn:task", "Task_1")
            ),
        ];
        ValueList<PolicyAllOf> actions = [PolicyAllOf.Of(PolicyMatch.EqualIgnoringCase(ActionId, "write"))];

        var id = new FormsPolicyWriter(edit).AddRule(PolicyEffect.Permit, "d", [subjects], resources, actions);

        var after = Document(edit.ToContent().Value);
        Assert.Equal("urn:altinn:example:ruleid:1", id);
        Assert.StartsWith("  <Rule RuleId=\"urn:altinn:example:ruleid:1\"", edit.ToContent().Value.Split('\n')[2]);
        var rule = Parsed(after, 1);
        Assert.Equal((id, PolicyEffect.Permit, false), (rule.Id, rule.Effect, rule.HasCondition));
        Assert.Equal((subjects, resources, actions), (rule.Subjects, rule.Resources, rule.Actions));
    }

    [Fact]
    public void AnAllOfHasAtLeastOneMatch()
    {
        Assert.Throws<ArgumentException>(() => PolicyAllOf.Of());
    }

    [Theory]
    // Anyone with the role, and the rule names no action.
    [InlineData("role", "ttd", "myapp", null, true)]
    // The service owner alone, however its code is cased, and also by a placeholder.
    [InlineData("org:TTD", "ttd", "myapp", null, false)]
    [InlineData("org:[ORG]", "[ORG]", "[APP]", null, false)]
    // Another service owner.
    [InlineData("org:nav", "ttd", "myapp", null, true)]
    // Another app, or another action.
    [InlineData("role", "ttd", "other", null, false)]
    [InlineData("role", "nav", "myapp", null, false)]
    [InlineData("role", "ttd", "myapp", "write", false)]
    [InlineData("role", "ttd", "myapp", "READ", true)]
    public void ARuleCanGrantAnActionToOthersUnlessItsTargetRulesThatOut(
        string subject,
        string org,
        string app,
        string? action,
        bool canGrantOthers
    )
    {
        string who = subject == "role" ? Match("urn:altinn:rolecode", "dagl") : Match("urn:altinn:org", subject[4..]);
        string what = AnyOf(
            Match("urn:altinn:org", org, Resource, Equal) + Match("urn:altinn:app", app, Resource, Equal)
        );
        var document = action is null
            ? Policy(Rule("a", AnyOf(who), what))
            : Policy(Rule("a", AnyOf(who), what, AnyOf(Action(action))));

        Assert.Equal(
            canGrantOthers,
            V9ServiceOwnerPolicy.CanGrantOthers(Parsed(document, 0), ["ttd", "[ORG]"], ["myapp", "[APP]"], "read")
        );
    }

    [Fact]
    public void ARuleCanGrantOthersWhenEitherReadingOfItsTargetLetsIt()
    {
        // As XACML reads it, the AllOf with the role holds for anyone with the role. As Altinn authorization reads
        // it, one category at a time, the subjects are the service owner or the role, and the actions read or sign.
        var document = Policy(
            Rule(
                "mixed",
                AnyOf(
                    Match("urn:altinn:org", "ttd") + Action("sign"),
                    Match("urn:altinn:rolecode", "dagl") + Action("read")
                )
            ),
            Rule(
                "unknown",
                AnyOf(
                    Match("urn:altinn:org", "ttd", Subject, "urn:oasis:names:tc:xacml:1.0:function:string-regexp-match")
                )
            ),
            Rule("owner", AnyOf(Match("urn:altinn:org", "ttd")), AnyOf(Action("sign")))
        );

        Assert.True(V9ServiceOwnerPolicy.CanGrantOthers(Parsed(document, 0), ["ttd"], ["myapp"], "sign"));
        Assert.True(V9ServiceOwnerPolicy.CanGrantOthers(Parsed(document, 1), ["ttd"], ["myapp"], "sign"));
        Assert.False(V9ServiceOwnerPolicy.CanGrantOthers(Parsed(document, 2), ["ttd"], ["myapp"], "sign"));
    }
}
