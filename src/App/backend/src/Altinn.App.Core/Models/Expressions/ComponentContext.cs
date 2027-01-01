using System.Diagnostics;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Expressions;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Layout.Components.Base;

namespace Altinn.App.Core.Models.Expressions;

/// <summary>
/// Simple class for holding the context for <see cref="ExpressionEvaluator"/>
/// </summary>
[DebuggerDisplay("{_debuggerDisplay}", Name = "{_debuggerName}")]
[DebuggerTypeProxy(typeof(DebuggerProxy))]
public sealed class ComponentContext
{
    /// <summary>
    /// Constructor for ComponentContext
    /// </summary>
    public ComponentContext(
        IInstanceDataAccessor dataAccessor,
        BaseComponent? component,
        int[]? rowIndices,
        DataElementIdentifier? dataElementIdentifier,
        List<ComponentContext>? childContexts = null
    )
    {
        DataAccessor = dataAccessor;
        DataElementIdentifier = dataElementIdentifier;
        Component = component;
        RowIndices = rowIndices;
        if (childContexts is null)
        {
            HasChildContexts = false;
            ChildContexts = [];
        }
        else
        {
            HasChildContexts = true;
            ChildContexts = childContexts;
            foreach (var child in ChildContexts)
            {
                child.Parent = this;
            }
        }
    }

    /// <summary>
    /// The component from <see cref="LayoutModel"/> that should be used as context
    /// Might be null when evaluating expressions not tied to a specific component
    /// (eg Gateway conditions)
    /// </summary>
    public BaseComponent? Component { get; }

    /// <summary>
    /// The indexes for this context (in case the component is part of a repeating group)
    /// </summary>
    public int[]? RowIndices { get; }

    /// <summary>
    /// Memoization for evaluation of hidden
    /// </summary>
    private bool? _isHidden;

    /// <summary>
    /// Memoization for evaluation of removeWhenHidden
    /// </summary>
    private bool? _removeWhenHidden;

    /// <summary>
    /// Memoized way to check if the component is hidden
    /// </summary>
    public async Task<bool> IsHidden(bool evaluateRemoveWhenHidden)
    {
        if (evaluateRemoveWhenHidden)
        {
            // We will check parent removeWhenHidden when we check parent hidden
            var removeWhenHidden = await GetMemoizedRemoveWhenHidden();
            if (!removeWhenHidden)
            {
                return false;
            }
        }

        // If the parent is hidden, this is also hidden
        if (Parent is not null && await Parent.IsHidden(evaluateRemoveWhenHidden))
        {
            return true;
        }

        return await GetMemoizedIsHidden();
    }

    /// <summary>
    /// Whether the component's own condition hides it, whatever it is in
    /// </summary>
    internal async Task<bool> GetMemoizedIsHidden()
    {
        if (_isHidden.HasValue)
        {
            return _isHidden.Value;
        }
        ArgumentNullException.ThrowIfNull(Component, "To get the hidden status, the Context needs a component.");

        if (IsHiddenBeingEvaluated())
        {
            // Where a condition comes back to a component, the form reads the component as shown too
            return false;
        }

        var evaluation = new HiddenEvaluation(this, _hiddenEvaluation.Value);
        _hiddenEvaluation.Value = evaluation;
        var isHidden = await Component.IsHidden(this);
        if (!evaluation.IsInCircle)
        {
            _isHidden = isHidden;
        }
        return isHidden;
    }

    /// <summary>
    /// The hidden conditions that are being evaluated, one because of the other. Validators evaluate the same contexts
    /// at the same time, so it belongs to the async flow and not to the context.
    /// </summary>
    private static readonly AsyncLocal<HiddenEvaluation?> _hiddenEvaluation = new();

    private sealed class HiddenEvaluation(ComponentContext context, HiddenEvaluation? outer)
    {
        public ComponentContext Context { get; } = context;

        public HiddenEvaluation? Outer { get; } = outer;

        /// <summary>
        /// The answer must then not be remembered: the others in the circle would get another answer, depending on
        /// which of them was asked for first.
        /// </summary>
        public bool IsInCircle { get; set; }
    }

    /// <summary>
    /// Every <see cref="LayoutEvaluatorState"/> has contexts of its own, and one evaluation can go through two of them.
    /// </summary>
    private bool IsSamePlace(ComponentContext other) =>
        Component == other.Component
        && DataElementIdentifier == other.DataElementIdentifier
        && (RowIndices ?? []).AsSpan().SequenceEqual(other.RowIndices);

    private bool IsHiddenBeingEvaluated()
    {
        var evaluation = _hiddenEvaluation.Value;
        while (evaluation is not null && !IsSamePlace(evaluation.Context))
        {
            evaluation = evaluation.Outer;
        }
        if (evaluation is null)
        {
            return false;
        }

        evaluation.IsInCircle = true;
        for (var inner = _hiddenEvaluation.Value; inner is not null && inner != evaluation; inner = inner.Outer)
        {
            inner.IsInCircle = true;
        }
        return true;
    }

    private async Task<bool> GetMemoizedRemoveWhenHidden()
    {
        if (_removeWhenHidden.HasValue)
        {
            return _removeWhenHidden.Value;
        }
        ArgumentNullException.ThrowIfNull(
            Component,
            "To get the removeWhenHidden status, the Context needs a component."
        );

        _removeWhenHidden = await Component.ShouldRemoveWhenHidden(this);
        return _removeWhenHidden.Value;
    }

    /// <summary>
    /// Evaluates whether the associated component is required based on the "required" expression.
    /// </summary>
    public async Task<bool> IsRequired()
    {
        ArgumentNullException.ThrowIfNull(Component, "To get the required status, the Context needs a component.");
        return await Component.IsRequired(this);
    }

    internal async Task<DataReference> AddIndexes(ModelBinding binding) => await State.AddInidicies(binding, this);

    /// <summary>
    /// Indicates whether this context was initialized with child contexts
    /// </summary>
    public bool HasChildContexts { get; }

    /// <summary>
    /// Contexts that logically belongs under this context (eg cell => row => group=> page)
    /// </summary>
    public List<ComponentContext> ChildContexts { get; }

    /// <summary>
    /// Parent context or null, if this is a root context, or a context created without setting parent
    /// </summary>
    public ComponentContext? Parent { get; internal set; }

    /// <summary>
    /// The LayoutEvaluatorState that this context is part of.
    /// </summary>
    public LayoutEvaluatorState State =>
        DataAccessor.GetLayoutEvaluatorState()
        ?? throw new InvalidOperationException("DataAccessor is not initialized to create a LayoutEvaluatorState");

    /// <summary>
    /// Provides access to the current <see cref="IInstanceDataAccessor"/> .
    /// </summary>
    public IInstanceDataAccessor DataAccessor { get; }

    /// <summary>
    /// The Id of the default data element in this context
    /// </summary>
    public DataElementIdentifier? DataElementIdentifier { get; }

    /// <summary>
    /// Get all children and children of children of this componentContext (not including this)
    /// </summary>
    public IEnumerable<ComponentContext> Descendants
    {
        get
        {
            var stack = new Stack<ComponentContext>(ChildContexts);
            while (stack.Count != 0)
            {
                var node = stack.Pop();
                yield return node;
                foreach (var child in node.ChildContexts)
                    stack.Push(child);
            }
        }
    }

    /// <summary>
    /// Evaluate the given expression in the context of this component context
    /// </summary>
    public async Task<ExpressionValue> EvaluateExpression(Expression expression)
    {
        return await ExpressionEvaluator.EvaluateExpression_internal(State, expression, this);
    }

    private string _debuggerName =>
        $"{Component?.Type}" + (RowIndices is not null ? $"[{string.Join(',', RowIndices)}]" : "");
    private string _debuggerDisplay =>
        $"id:\"{Component?.Id}\"" + (HasChildContexts ? $" ({ChildContexts.Count} children)" : "");

    private class DebuggerProxy
    {
        private readonly ComponentContext _context;

        public DebuggerProxy(ComponentContext context)
        {
            _context = context;
        }

        [DebuggerBrowsable(DebuggerBrowsableState.RootHidden)]
        public List<ComponentContext> ChildContexts => _context.ChildContexts;
        public BaseComponent? Component => _context.Component;
        public ComponentContext? Parent => _context.Parent;
        public bool? IsHidden => _context._isHidden;
        public Guid? DataElementId => _context.DataElementIdentifier?.Guid;
        public int[]? RowIndices => _context.RowIndices;

        public DebuggerEvaluatedExpression HiddenExpression =>
            new(_context.Component?.Hidden ?? new Expression("COMPONENT WAS NULL"), _context);

        public class DebuggerEvaluatedExpression
        {
            private readonly ComponentContext _context;
            private readonly Expression _expression;

            public DebuggerEvaluatedExpression(Expression expression, ComponentContext context)
            {
                _context = context;
                _expression = expression;
            }

            public ExpressionFunction Function => _expression.Function;
            public IEnumerable<DebuggerEvaluatedExpression>? Args =>
                _expression.Args?.Select(e => new DebuggerEvaluatedExpression(e, _context));
            public Task<ExpressionValue> EvaluationResult =>
                _expression.IsLiteralValue
                    ? Task.FromResult(_expression.ValueUnion)
                    : _context.EvaluateExpression(_expression);

            public override string ToString()
            {
                return _expression.ToString();
            }
        }
    }
}
