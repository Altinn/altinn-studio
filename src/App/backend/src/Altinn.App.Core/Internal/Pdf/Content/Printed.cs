namespace Altinn.App.Core.Internal.Pdf.Content;

/// <summary>
/// What a component became: the block to show, or null when it shows nothing, and whether it holds an answer.
/// A hidden component still counts, since a container is empty when all its answers are.
/// </summary>
internal readonly record struct Printed(Block? Block, PrintedContent Content)
{
    public static readonly Printed Hidden = new(null, PrintedContent.Empty);

    public static readonly Printed Nothing = new(null, PrintedContent.Presentational);

    public static Printed Presentational(Block block) => new(block, PrintedContent.Presentational);

    /// <summary>A block made of others. It is empty when it has places for answers and none of them has one.</summary>
    public static Printed Container(IReadOnlyCollection<Printed> children, Func<List<Block>, Block> create)
    {
        bool isEmpty =
            children.Any(child => child.Content is PrintedContent.Empty)
            && !children.Any(child => child.Content is PrintedContent.Answered);
        Block block = create(Blocks(children));
        return new Printed(
            block is Group { Title: null, Description: null, Blocks: [] } ? null : block,
            isEmpty ? PrintedContent.Empty : PrintedContent.Answered
        );
    }

    /// <summary>The blocks to show, which there are none of when all of them are empty texts.</summary>
    public static List<Block> Blocks(IEnumerable<Printed> printed)
    {
        List<Block> blocks = [.. printed.Select(p => p.Block).OfType<Block>()];
        return blocks.TrueForAll(block => block is Text { Content: "" }) ? [] : blocks;
    }
}

internal enum PrintedContent
{
    /// <summary>Content that is not an answer, such as a heading.</summary>
    Presentational,

    /// <summary>No answer, and none is required.</summary>
    Empty,

    /// <summary>An answer, or a required one that is missing.</summary>
    Answered,
}
