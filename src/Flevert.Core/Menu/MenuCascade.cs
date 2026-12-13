namespace Flevert.Core.Menu;

/// <summary>
/// A top-level entry of the right-click menu that opens a cascade: Flevert itself, or the second one that PDFs (docs/specs/pdf.md,
/// v1.2.2 and v1.2.3) and videos have. Explorer shows at most 16 entries under a top-level entry, submenus
/// included (a submenu pointing at a key of its own gets no more), so each has 16 of its own.
/// </summary>
/// <param name="Verb">Its key under <c>SystemFileAssociations\&lt;ext&gt;\shell</c>, which uninstall removes (also the
/// installer's safety net, installer\Flevert.iss).</param>
/// <param name="Title">What the menu shows.</param>
/// <param name="KeySuffix">Added to <c>Flevert.Menu&lt;ext&gt;</c> for the key that holds its entries.</param>
/// <param name="Icon">A Fluent icon name in the icons folder; <c>null</c> for flevert.exe's own icon.</param>
/// <param name="ShiftOnly">Shown only with Shift + right-click (the verb's <c>Extended</c> value), so the usual menu has
/// one Flevert line.</param>
public sealed record MenuCascade(string Verb, string Title, string KeySuffix, string? Icon, bool ShiftOnly = false)
{
    public static MenuCascade Main { get; } = new(MenuInstaller.Title, MenuInstaller.Title, "", null);

    public static MenuCascade PdfTools { get; } = new(MenuInstaller.Title + ".Tools", "Flevert: more PDF tools", ".tools", "toolbox", ShiftOnly: true);

    /// <summary>The second menu of a video (docs/specs/media.md, v1.5.0): the first one has no room left for its tools.</summary>
    public static MenuCascade VideoTools { get; } = new(MenuInstaller.Title + ".VideoTools", "Flevert: more video tools", ".videotools", "toolbox", ShiftOnly: true);

    /// <summary>The second menu of a picture (docs/specs/picture-tools.md): its first one is full too.</summary>
    public static MenuCascade PictureTools { get; } = new(MenuInstaller.Title + ".PictureTools", "Flevert: more picture tools", ".picturetools", "toolbox", ShiftOnly: true);

    /// <summary>Every cascade Flevert writes, in the order Explorer shows them (by key name).</summary>
    public static IReadOnlyList<MenuCascade> All { get; } = [Main, PictureTools, PdfTools, VideoTools];
}

/// <summary>An operation in a cascade of its own rather than under Flevert, such as the PDF tools.</summary>
public interface IMenuPlacement
{
    MenuCascade Cascade { get; }
}
