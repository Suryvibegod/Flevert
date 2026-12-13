using Flevert.Core;

namespace Flevert.Image;

/// <summary>
/// The picture tools of the second menu, Flevert: more picture tools (docs/specs/picture-tools.md), in menu order, each
/// waiting for its share of memory as <see cref="ImageOperations"/> does. Flevert.Pdf places them in the menu.
/// </summary>
public static class PictureTools
{
    public static IReadOnlyList<IOperation> All { get; } =
        [.. new IEnumerable<IOperation>[] { PictureCleanPage.Create(), PictureResize.Create(), PictureSquare.Create() }.SelectMany(ops => ops).Select(op => new BudgetedOperation(op))];
}
