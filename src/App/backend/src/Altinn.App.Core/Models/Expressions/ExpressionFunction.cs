using System.Text.Json.Serialization;

// ReSharper disable InconsistentNaming

namespace Altinn.App.Core.Models.Expressions;

/// <summary>
/// Enumeration for valid functions in Layout Expressions
///
/// Note that capitalization follows the JavaScript convention of camelCase for function names
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ExpressionFunction
{
    /// <summary>
    /// Expressions that hold a literal value have this as function
    /// </summary>
#pragma warning disable CA1707 // Identifiers should not contain underscores
    LITERAL_VALUE = -1,
#pragma warning restore CA1707 // Identifiers should not contain underscores

    /// <summary>
    /// Value for all unknown functions.
    /// </summary>
    INVALID,

    /// <summary>
    /// Lookup in datamodel (respect current context for missing indexes for repeating groups)
    /// </summary>
    dataModel,

    /// <summary>
    /// Lookup data in simpleBinding for a component with this ID
    /// </summary>
    component,

    /// <summary>
    ///  Lookup and count the number of data elements for a given data type
    /// </summary>
    countDataElements,

    /// <summary>
    /// Lookup a few properties from the instance
    /// </summary>
    instanceContext,

    /// <summary>
    /// Parse a date string to a date object, and format it to a string (possibly given a format)
    /// </summary>
    formatDate,

    /// <summary>
    /// Conditional
    /// </summary>
    @if,

    /// <summary>
    /// Lookup settings from the `frontendSettings` key in appsettings.json (or any environment overrides)
    /// </summary>
    frontendSettings,

    /// <summary>
    /// Concat strings
    /// </summary>
    concat,

    /// <summary>
    /// Turn characters to upper case
    /// </summary>
    upperCase,

    /// <summary>
    /// Turn characters to lower case
    /// </summary>
    lowerCase,

    /// <summary>
    /// Capitalize the first letter of a string
    /// </summary>
    upperCaseFirst,

    /// <summary>
    /// Lowercase the first letter of a string
    /// </summary>
    lowerCaseFirst,

    /// <summary>
    /// Compare two values using an operator (and possibly 'not' before it), return a boolean
    /// </summary>
    compare,

    /// <summary>
    /// Check if a string contains another string
    /// </summary>
    contains,

    /// <summary>
    /// Check if a string does not contain another string
    /// </summary>
    notContains,

    /// <summary>
    /// Check if a comma separated string contains a value
    /// </summary>
    commaContains,

    /// <summary>
    /// Check if a string ends with another string
    /// </summary>
    endsWith,

    /// <summary>
    /// Check if a string starts with another string
    /// </summary>
    startsWith,

    /// <summary>
    /// Check if values are equal
    /// </summary>
    equals,

    /// <summary>
    /// <see cref="equals" />
    /// </summary>
    notEquals,

    /// <summary>
    /// Compare numerically
    /// </summary>
    greaterThanEq,

    /// <summary>
    /// Compare numerically
    /// </summary>
    lessThan,

    /// <summary>
    /// Compare numerically
    /// </summary>
    lessThanEq,

    /// <summary>
    /// Compare numerically
    /// </summary>
    greaterThan,

    /// <summary>
    ///  Return the length of a string
    /// </summary>
    stringLength,

    /// <summary>
    ///  Return the position of a substring in a string
    /// </summary>
    stringIndexOf,

    /// <summary>
    ///  Replace a substring in a string with another string
    /// </summary>
    stringReplace,

    /// <summary>
    ///  Return a substring of a string
    /// </summary>
    stringSlice,

    /// <summary>
    /// Rounds a number to an integer, or optionally a decimal with a configurable amount of decimal points
    /// </summary>
    round,

    /// <summary>
    /// Return true if all the expressions evaluate to true
    /// </summary>
    and,

    /// <summary>
    /// Return true if any of the expressions evaluate to true
    /// </summary>
    or,

    /// <summary>
    /// Return true if the single argument evaluate to false, otherwise return false
    /// </summary>
    not,

    /// <summary>
    /// Returns a positional argument
    /// </summary>
    argv,

    /// <summary>
    /// Get the action performed in task prior to bpmn gateway
    /// </summary>
    gatewayAction,

    /// <summary>
    /// Gets the currently selected language (or "nb" if not in a context where language is available)
    /// </summary>
    language,

    /// <summary>
    /// Lookup the text key in the app's text resources and return the translated value or the key if not found
    ///
    /// If no translations exist for the current language, we will use the resources for "nb"
    /// </summary>
    text,

    /// <summary>
    /// Adding numbers. Must be numeric values.
    /// </summary>
    plus,

    /// <summary>
    /// Subtracting all preceding values from the first. Must be numeric values.
    /// </summary>
    minus,

    /// <summary>
    /// Multiplying numbers. Must be numeric values.
    /// </summary>
    multiply,

    /// <summary>
    /// Divide numbers. Must be numeric values.
    /// </summary>
    divide,

    /// <summary>Create a list from the arguments.</summary>
    list,

    /// <summary>
    /// Create a dictionary from the arguments, which must be alternating keys and values.
    /// </summary>
#pragma warning disable CA1720
    @object,
#pragma warning restore CA1720

    /// <summary>
    /// Run a Jmespath query on the arguments
    /// </summary>
    jmespath,

    /// <summary>
    /// Adding numbers. Must be numeric values in a list.
    /// </summary>
    sum,

    /// <summary>
    /// Calculate the average of the numeric values in a list (first argument).
    /// The mandatory second argument is the value (a number or null) returned when the list is empty.
    /// </summary>
    average,

    /// <summary>
    /// Counts the number of elements in a list
    /// </summary>
    count,

    /// <summary>
    /// The label of an option in a code list. Only in PDFs.
    /// </summary>
    optionLabel,

    /// <summary>
    /// The answer in a component as the user sees it. Only in PDFs.
    /// </summary>
    displayValue,

    /// <summary>
    /// A value from an external API. Only in PDFs.
    /// </summary>
    externalApi,

    /// <summary>
    /// Whether the user may do an action in the current task. Only in PDFs.
    /// </summary>
    authContext,

    /// <summary>
    /// A link to a page in the app
    /// </summary>
    linkToPage,

    /// <summary>
    /// A link to a component in the app
    /// </summary>
    linkToComponent,
}
