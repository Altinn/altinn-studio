using System.Text.Json.Nodes;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9.RuleFunctions;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>
/// The conversion of the function of a conditional rule to an expression. A conversion gives the same answer as the
/// function for every value its inputs can have, or none.
/// </summary>
public sealed class RuleFunctionsTests
{
    private static readonly string[] s_yesNoOptions = ["yes", "no"];

    [Theory]
    [InlineData("function(values) { return values.answer === 'yes'; }")]
    [InlineData("values => values['answer'] === 'yes'")]
    [InlineData("function(values) { const { answer: chosen } = values; return chosen === 'yes'; }")]
    [InlineData("function(values) { const chosen = values.answer; return chosen === 'yes'; }")]
    public void ParameterNamesAndLocalAliases_PreserveTheConfiguredBinding(string function)
    {
        var converted = Convert(function);
        AssertExpression("[\"equals\",[\"dataModel\",\"choice\"],\"yes\"]", converted);
    }

    [Fact]
    public void ShowRule_InvertsTheCompletedPredicateOnce()
    {
        var converted = Convert("function(values) { if (values.answer === 'yes') return true; return false; }", "Show");
        AssertExpression("[\"not\",[\"equals\",[\"dataModel\",\"choice\"],\"yes\"]]", converted);
    }

    [Fact]
    public void LocalAssignments_AreNotSilentlyDiscarded()
    {
        var converted = Convert(
            "function(values) { let hidden = false; if (values.answer === 'yes') hidden = true; return hidden; }"
        );
        AssertExpression("[\"equals\",[\"dataModel\",\"choice\"],\"yes\"]", converted);
    }

    [Fact]
    public void BranchWithoutReturn_ContinuesWithTheRemainingStatements()
    {
        var converted = Convert(
            "function(values) { if (values.answer === 'yes') { if (values.answer === 'no') return false; } return true; }"
        );
        AssertExpression(
            "[\"if\",[\"equals\",[\"dataModel\",\"choice\"],\"yes\"],[\"not\",[\"equals\",[\"dataModel\",\"choice\"],\"no\"]],\"else\",true]",
            converted
        );
    }

    [Fact]
    public void AssigningAnInputProperty_ChangesSubsequentReads()
    {
        var converted = Convert("function(values) { values.answer = 'no'; return values.answer === 'no'; }");
        AssertExpression("[\"equals\",\"no\",\"no\"]", converted);
    }

    [Fact]
    public void ObjectAliases_ObserveWritesWhileScalarAliasesKeepTheirSnapshot()
    {
        AssertExpression(
            "[\"equals\",\"no\",\"no\"]",
            Convert("function(values) { const alias = values; values.answer = 'no'; return alias.answer === 'no'; }")
        );
        AssertExpression(
            "[\"equals\",[\"dataModel\",\"choice\"],\"yes\"]",
            Convert(
                "function(values) { const earlier = values.answer; values.answer = 'no'; return earlier === 'yes'; }"
            )
        );
    }

    [Fact]
    public void RepeatedSubstitution_DoesNotExpandAnUnboundedExpression()
    {
        var assignments = string.Concat(Enumerable.Repeat("result = result || result;", 30));
        var result = Convert("function(values) { let result = values.answer; " + assignments + " return result; }");
        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Equal(
            ConditionalSyntaxIssue.ExpansionLimit,
            Assert.IsType<ConditionalFailure.Syntax>(result.Failure).Issue
        );
    }

    [Theory]
    [InlineData("function(values) { let x = sideEffect(); return true; }")]
    [InlineData("function(values) { sideEffect(); return true; }")]
    [InlineData("function(values) { leaked = true; return leaked; }")]
    [InlineData("function(values) { while (values.answer) {} return true; }")]
    [InlineData("function(values) { let hidden; if (values.answer === 'yes') hidden = true; return hidden; }")]
    [InlineData("function(values) { return values[values.answer] === 'yes'; }")]
    [InlineData("async function(values) { return true; }")]
    [InlineData("function*(values) { return true; }")]
    [InlineData("function(values) { const flag = false; if (values.answer === 'yes') flag = true; return flag; }")]
    [InlineData("function(values) { { let flag = true; } return flag; }")]
    [InlineData("function(values) { const unused = delete values.answer; return values.answer === 'yes'; }")]
    [InlineData("function(values) { hidden = true; let hidden; return hidden; }")]
    [InlineData("function(undefined) { return undefined; }")]
    [InlineData(
        "function(values) { if (typeof ((delete values.answer) === true) === 'boolean') return values.answer === undefined; return false; }"
    )]
    public void UnsupportedEffectsOrControlFlow_DoNotBecomeSuccessfulConversions(string function)
    {
        Assert.Equal(ConversionStatus.Failed, Convert(function).Status);
    }

    [Theory]
    [InlineData("function(values) { return !values.answer; }")]
    [InlineData("function(values) { return values.answer == null; }")]
    [InlineData("function(values) { return values.answer === 'null'; }")]
    [InlineData("function(values) { return values.answer.includes('x'); }")]
    [InlineData("function(values) { return values.answer.length === 4; }")]
    public void UnrestrictedStrings_DoNotLoseReservedTextValues(string function)
    {
        Assert.Equal(ConversionStatus.Failed, Convert(function).Status);
    }

    [Fact]
    public void UnrestrictedStringNullCheck_IsNotSilentlyConverted()
    {
        Assert.Equal(ConversionStatus.Failed, Convert("function(values) { return values.answer === null; }").Status);
    }

    [Fact]
    public void ConfiguredInputs_AreNeverUndefinedAfterLegacyBinding()
    {
        AssertExpression("false", Convert("function(values) { return values.answer === undefined; }"));
        AssertExpression("false", Convert("function(values) { return typeof values.answer === 'undefined'; }"));
    }

    [Theory]
    [InlineData("typeof values.answer === 'number'", "[\"notEquals\",[\"dataModel\",\"choice\"],null]")]
    [InlineData("typeof values.answer === 'object'", "[\"equals\",[\"dataModel\",\"choice\"],null]")]
    [InlineData("typeof values.unmapped === 'undefined'", "true")]
    public void NumericTypeChecks_PreserveTheNullAndUnconfiguredCases(string predicate, string expected)
    {
        var converted = new Converter().Run(
            "function(values) { return " + predicate + "; }",
            new() { ["answer"] = "choice" },
            "Hide",
            new Dictionary<string, string> { ["answer"] = "number" }
        );
        AssertExpression(expected, converted);
    }

    [Fact]
    public void NumericEquality_UsesNumericComparisonAndPreservesZero()
    {
        var converter = new Converter();
        var converted = converter.Run(
            "function(values) { return values.answer == '01'; }",
            new() { ["answer"] = "choice" },
            "Hide",
            new Dictionary<string, string> { ["answer"] = "number" }
        );
        AssertExpression(
            "[\"and\",[\"greaterThanEq\",[\"dataModel\",\"choice\"],1],[\"lessThanEq\",[\"dataModel\",\"choice\"],1]]",
            converted
        );
    }

    [Theory]
    [InlineData("0x10")]
    [InlineData("0b10")]
    [InlineData("0o10")]
    [InlineData("Infinity")]
    public void UnsupportedNumericStringCoercion_DoesNotBecomeConstantFalse(string literal)
    {
        var converted = new Converter().Run(
            "function(values) { return values.answer == '" + literal + "'; }",
            new() { ["answer"] = "choice" },
            "Hide",
            new Dictionary<string, string> { ["answer"] = "number" }
        );
        Assert.Equal(ConversionStatus.Failed, converted.Status);
    }

    [Fact]
    public void StrictMixedTypes_RemainUnequal()
    {
        var converter = new Converter();
        var converted = converter.Run(
            "function(values) { return values.answer === '1'; }",
            new() { ["answer"] = "choice" },
            "Hide",
            new Dictionary<string, string> { ["answer"] = "number" }
        );
        AssertExpression("false", converted);
    }

    [Theory]
    [InlineData(
        "function(values) { return values.answer.indexOf('yes') > -1; }",
        "[\"contains\",[\"dataModel\",\"choice\"],\"yes\"]"
    )]
    [InlineData(
        "function(values) { return -1 < values.answer.indexOf('yes'); }",
        "[\"contains\",[\"dataModel\",\"choice\"],\"yes\"]"
    )]
    [InlineData("function(values) { return -1 > values.answer.indexOf('yes'); }", "false")]
    [InlineData(
        "function(values) { return values.answer.indexOf('yes') <= -1; }",
        "[\"not\",[\"contains\",[\"dataModel\",\"choice\"],\"yes\"]]"
    )]
    [InlineData("function(values) { return values.answer.indexOf('yes') >= -1; }", "true")]
    public void IndexOfComparison_PreservesTheOperatorAndOperandOrder(string function, string expected)
    {
        var converted = new Converter().Run(
            function,
            new() { ["answer"] = "choice" },
            "Hide",
            new Dictionary<string, string> { ["answer"] = "string" },
            new Dictionary<string, IReadOnlyList<string>> { ["answer"] = s_yesNoOptions }
        );
        AssertExpression(expected, converted);
    }

    [Theory]
    [InlineData("return values.answer.includes('yes', 2);")]
    [InlineData("return values.answer.indexOf('yes', 2) !== -1;")]
    public void StringSearchStartingPositions_RequireManualConversion(string body)
    {
        Assert.Equal(ConversionStatus.Failed, Convert("function(values) { " + body + " }").Status);
    }

    [Theory]
    [InlineData("values.answer.includes('Null')")]
    [InlineData("values.answer.includes(true)")]
    [InlineData("values.answer.indexOf('True') !== -1")]
    public void SearchArguments_DoNotSilentlyChangeTypeOrReservedValueCasing(string predicate)
    {
        var converted = new Converter().Run(
            "function(values) { return " + predicate + "; }",
            new() { ["answer"] = "choice" },
            "Hide",
            new Dictionary<string, string> { ["answer"] = "string" },
            new Dictionary<string, IReadOnlyList<string>> { ["answer"] = s_yesNoOptions }
        );
        Assert.Equal(ConversionStatus.Failed, converted.Status);
    }

    [Fact]
    public void HelperBody_IsParsedAndItsParameterIsRebound()
    {
        var parser = Handler(
            "var conditionalRuleHandlerObject = { nested: function(other) { let result = false; if(other.answer === 'yes') result = true; return result; }, outer: function(values) { return conditionalRuleHandlerObject.nested(values); } };"
        );
        var converter = new Converter(parser);
        var converted = converter.Run(
            "function(values) { return conditionalRuleHandlerObject.nested(values); }",
            new() { ["answer"] = "choice" },
            "Hide",
            new Dictionary<string, string> { ["answer"] = "string" }
        );
        AssertExpression("[\"equals\",[\"dataModel\",\"choice\"],\"yes\"]", converted);
        Assert.Equal(
            ConversionStatus.Failed,
            converter
                .Run(
                    "function(values) { return conditionalRuleHandlerObject.nested(values.answer); }",
                    new() { ["answer"] = "choice" },
                    "Hide"
                )
                .Status
        );
    }

    [Theory]
    [InlineData("values.amount >= 301 && values.amount <= 700")]
    [InlineData("301 <= values.amount && values.amount <= 700")]
    public void NumericLowerBound_ProvesTheUpperBoundCannotReadANull(string predicate)
    {
        var result = new Converter().Run(
            "function(values) { return " + predicate + "; }",
            new() { ["amount"] = "amount" },
            "Hide",
            new Dictionary<string, string> { ["amount"] = "number" }
        );
        Assert.Equal(ConversionStatus.Success, result.Status);
    }

    [Fact]
    public void GlobalNull_IsPreservedAndMutableGlobalsAreNotInlined()
    {
        var parser = Handler(
            "var absent = null; var changing = 1; var stable = 2; var conditionalRuleHandlerObject = { first: function(values) { changing = 3; return true; }, second: function(values) { return changing === 1; } };"
        );
        Assert.Null(parser.Constants["absent"]);
        Assert.Equal(2d, parser.Constants["stable"]);
        Assert.False(parser.Constants.ContainsKey("changing"));
        var converter = new Converter(parser);
        AssertExpression("false", converter.Run("function(values) { return absent; }", new(), "Hide"));
        Assert.Equal(
            ConversionStatus.Failed,
            converter.Run("function(values) { return changing === 1; }", new(), "Hide").Status
        );
    }

    [Fact]
    public void TruthinessGuard_ImpliedByStringEquality_IsRemoved()
    {
        AssertExpression(
            "[\"equals\",[\"dataModel\",\"choice\"],\"yes\"]",
            Convert("function(values) { return values.answer && values.answer === 'yes'; }")
        );
        AssertExpression(
            "[\"equals\",[\"dataModel\",\"choice\"],\"yes\"]",
            Convert("function(values) { return values.answer != null && values.answer === 'yes'; }")
        );
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("Null")]
    public void ReservedStringEquality_PreservesCaseWithJmespath(string literal)
    {
        var expected = new JsonArray("jmespath", new JsonArray("dataModel", "choice"), "@ == '" + literal + "'");
        AssertExpression(
            expected.ToJsonString(),
            Convert("function(values) { return values.answer === '" + literal + "'; }")
        );
    }

    [Theory]
    [InlineData("0.1 * 1 > 0")]
    [InlineData("1e-28 * 1 > 0")]
    public void RepresentableLiteralIdentities_RemainConvertible(string predicate)
    {
        var result = new Converter().Run("function(values) { return " + predicate + "; }", new(), "Hide");
        Assert.Equal(ConversionStatus.Success, result.Status);
    }

    [Fact]
    public void MissingIndexOfNeedle_DoesNotLoseJavaScriptNullCoercion()
    {
        var result = new Converter().Run(
            "function(values) { return values.answer.indexOf(values.needle) > -1; }",
            new() { ["answer"] = "choice", ["needle"] = "needle" },
            "Hide",
            new Dictionary<string, string> { ["answer"] = "string", ["needle"] = "string" },
            new Dictionary<string, IReadOnlyList<string>> { ["answer"] = ["nullable"], ["needle"] = ["yes"] }
        );
        Assert.Equal(ConversionStatus.Failed, result.Status);
    }

    [Fact]
    public void UnknownMappedLength_IsNotInferredAsAStringLength()
    {
        var result = new Converter().Run(
            "function(values) { return values.length === 'long'; }",
            new() { ["length"] = "choice" },
            "Hide"
        );
        AssertExpression("[\"equals\",[\"dataModel\",\"choice\"],\"long\"]", result);
    }

    [Fact]
    public void ZeroParameterHelper_ResolvesItsGlobalInsteadOfASyntheticInput()
    {
        var parser = Handler("const obj = false; var conditionalRuleHandlerObject = { check: () => obj };");
        var converter = new Converter(parser);
        AssertExpression(
            "false",
            converter.Run(
                "function(values) { return conditionalRuleHandlerObject.check(values); }",
                new() { ["answer"] = "choice" },
                "Hide"
            )
        );
    }

    [Fact]
    public void HelperNamedIncludes_DoesNotBecomeABooleanTypeCheck()
    {
        var parser = Handler("var conditionalRuleHandlerObject = { includes: obj => 'yes' };");
        var converter = new Converter(parser);
        Assert.Equal(
            ConversionStatus.Failed,
            converter
                .Run(
                    "function(values) { return typeof conditionalRuleHandlerObject.includes(values) === 'string'; }",
                    new() { ["answer"] = "choice" },
                    "Hide"
                )
                .Status
        );
    }

    [Theory]
    [InlineData("let flag = false; flag = true;", true)]
    [InlineData("flag = false; var flag;", true)]
    [InlineData("{ let flag = false; flag = true; } flag = false;", false)]
    [InlineData("flag = false;", false)]
    [InlineData("try { throw 0; } catch (flag) { flag = false; }", true)]
    [InlineData("try { throw 0; } catch (flag) { flag = false; } flag = false;", false)]
    public void GlobalConstants_IgnoreOnlyWritesToShadowingBindings(string body, bool keepGlobal)
    {
        var parser = Handler(
            "var flag = true; var conditionalRuleHandlerObject = { original: obj => flag, other: function(obj) { "
                + body
                + " return flag; } };"
        );
        Assert.Equal(keepGlobal, parser.Constants.ContainsKey("flag"));
    }

    [Fact(Timeout = 20000)]
    public void RepeatedHelperExpansion_HasOneBudgetAcrossTheRule()
    {
        var helpers = new List<string> { "h0: values => values.answer === 'yes'" };
        for (var index = 1; index <= 26; index++)
            helpers.Add(
                $"h{index}: function(values) {{ if (conditionalRuleHandlerObject.h{index - 1}(values) || conditionalRuleHandlerObject.h{index - 1}(values)) return true; return false; }}"
            );
        var parser = Handler("var conditionalRuleHandlerObject = { " + string.Join(",", helpers) + " };");
        var converter = new Converter(parser);
        var result = converter.Run(
            "function(values) { return conditionalRuleHandlerObject.h26(values); }",
            new() { ["answer"] = "choice" },
            "Hide"
        );
        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Equal(
            ConditionalExpressionIssue.ExpansionLimit,
            Assert.IsType<ConditionalFailure.Expression>(result.Failure).Issue
        );
    }

    [Fact]
    public void InitializedLet_CanBeAssignedAfterItsDeclaration()
    {
        AssertExpression("true", Convert("function(values) { let hidden; hidden = true; return hidden; }"));
    }

    [Fact]
    public void NumericStringCoercion_DoesNotAcceptTrailingNullCharacters()
    {
        var result = new Converter().Run(
            "function(values) { return values.amount == '1\\u0000'; }",
            new() { ["amount"] = "amount" },
            "Hide",
            new Dictionary<string, string> { ["amount"] = "number" }
        );
        Assert.True(result.Status == ConversionStatus.Failed || Json(result) == "false");
    }

    [Fact]
    public void GuardImplication_UsesTheSameWhitespaceAsNumericEquality()
    {
        var converter = new Converter();
        var types = new Dictionary<string, string> { ["amount"] = "number" };
        var plain = converter.Run(
            "function(values) { return values.amount && values.amount == '0'; }",
            new() { ["amount"] = "amount" },
            "Hide",
            types
        );
        var bom = converter.Run(
            "function(values) { return values.amount && values.amount == '\\uFEFF0'; }",
            new() { ["amount"] = "amount" },
            "Hide",
            types
        );
        AssertExpression(Json(plain), bom);
    }

    [Fact]
    public void DifferentlyTypedInputs_CanBothBeNullInAStrictComparison()
    {
        var result = new Converter().Run(
            "function(values) { return values.amount === values.flag; }",
            new() { ["amount"] = "amount", ["flag"] = "flag" },
            "Hide",
            new Dictionary<string, string> { ["amount"] = "number", ["flag"] = "boolean" }
        );
        AssertExpression(
            "[\"and\",[\"equals\",[\"dataModel\",\"amount\"],null],[\"equals\",[\"dataModel\",\"flag\"],null]]",
            result
        );
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("conditionalRuleHandlerObject.check = () => false;", false)]
    [InlineData("conditionalRuleHandlerObject = { check: () => false };", false)]
    [InlineData("({ replacement: conditionalRuleHandlerObject.check } = { replacement: () => false });", false)]
    [InlineData("[conditionalRuleHandlerObject.check] = [() => false];", false)]
    [InlineData(
        "function local() { var conditionalRuleHandlerObject = {}; ({ replacement: conditionalRuleHandlerObject.check } = { replacement: () => false }); }",
        true
    )]
    public void HelperInlining_RequiresAStableHandlerDefinition(string mutation, bool succeeds)
    {
        var parser = Handler("var conditionalRuleHandlerObject = { check: values => true };" + mutation);
        var result = new Converter(parser).Run(
            "function(values) { return conditionalRuleHandlerObject.check(values); }",
            new() { ["answer"] = "choice" },
            "Hide"
        );
        Assert.Equal(succeeds ? ConversionStatus.Success : ConversionStatus.Failed, result.Status);
    }

    [Theory]
    [InlineData(4, true)]
    // Seventy negations of a comparison are the comparison.
    [InlineData(70, true)]
    [InlineData(70, false, " === 1")]
    public void HelperNesting_RejectsOnlyTheUnrepresentableRule(int depth, bool succeeds, string comparison = "")
    {
        var helpers = new List<string> { "h0: values => values.answer === 'yes'" };
        for (var i = 1; i <= depth; i++)
            helpers.Add($"h{i}: values => !conditionalRuleHandlerObject.h{i - 1}(values)");
        var parser = Handler("var conditionalRuleHandlerObject = { " + string.Join(",", helpers) + " };");
        var result = new Converter(parser).Run(
            $"function(values) {{ return conditionalRuleHandlerObject.h{depth}(values){comparison}; }}",
            new() { ["answer"] = "choice" },
            "Hide"
        );
        Assert.Equal(succeeds ? ConversionStatus.Success : ConversionStatus.Failed, result.Status);
    }

    private static Conversion Convert(string function, string action = "Hide") =>
        new Converter().Run(
            function,
            new() { ["answer"] = "choice" },
            action,
            new Dictionary<string, string> { ["answer"] = "string" }
        );

    private static void AssertExpression(string expected, Conversion result)
    {
        Assert.Equal(ConversionStatus.Success, result.Status);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(Json(result))), Json(result));
    }

    private static RuleHandler Handler(string script) =>
        RuleHandler.Read(script, out var error) ?? throw new InvalidOperationException(error);

    private static string Json(Conversion result) => result.Hidden is { } hidden ? ExpressionJson.Of(hidden) : "";

    // The conversion of a function as a rule gives it, as the old tests called it.
    private sealed class Converter(RuleHandler? handler = null)
    {
        public Conversion Run(
            string function,
            Dictionary<string, string> inputs,
            string action,
            IReadOnlyDictionary<string, string>? types = null,
            IReadOnlyDictionary<string, IReadOnlyList<string>>? options = null
        ) =>
            new ExpressionConverter(handler ?? Handler("")).Convert(
                new ConditionalFunction("rule", function),
                [.. inputs.Select(input => (input.Key, input.Value))],
                action == "Show",
                types ?? new Dictionary<string, string>(),
                options ?? new Dictionary<string, IReadOnlyList<string>>()
            );
    }
}

internal enum ConversionStatus
{
    Success,
    Failed,
}

internal static class ConversionStatusOf
{
    extension(Conversion conversion)
    {
        public ConversionStatus Status =>
            conversion.Failure is null ? ConversionStatus.Success : ConversionStatus.Failed;
    }
}
