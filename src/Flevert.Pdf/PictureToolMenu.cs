using Flevert.Core;
using Flevert.Core.Menu;
using Flevert.Image;

namespace Flevert.Pdf;

/// <summary>
/// The second menu of a picture, <c>Flevert: more picture tools</c>, shown only with Shift + right-click
/// (docs/specs/picture-tools.md): the tools of <see cref="PictureTools"/> and the sheet of photos, which needs the PDF writer.
/// </summary>
public static class PictureToolMenu
{
    public static IReadOnlyList<IMenuOperation> All { get; } =
        [.. PictureTools.All.Select(op => new PlacedOperation(op, op.MenuPath, MenuCascade.PictureTools)), .. PhotoSheet.Create()];
}
