using System.Text.Json.Nodes;
using Flevert.Core;

namespace Flevert.Pdf;

/// <summary>
/// A copy of a PDF without its form, for a tool that takes pages out of it: qpdf copies a kept page's field with its whole
/// group (<c>/Parent</c>, and every field under it), so the answers of a page left out would stay in the file, unseen.
/// The answers become part of the pages, as <see cref="PdfFlatten"/> does it, and what is left of the fields goes.
/// </summary>
internal static class FormRemoval
{
    /// <summary>When a field would be left in the result, whatever the reason: nothing is written rather than that.</summary>
    internal const string FieldLeftMessage =
        "This form is built in a way Flevert cannot take pages out of without leaving answers of the other pages in the file: " +
        "print it to a PDF first, then keep pages of that.";

    // An annotation's /F: neither shown nor printed.
    private const int HiddenFlag = 2;

    /// <summary>The path of the copy in <paramref name="scratch"/>, or <c>null</c> when the PDF has no form fields.</summary>
    /// <param name="scratch">A folder only this user can change.</param>
    /// <exception cref="PdfException">An answer cannot be drawn as it is (<see cref="PdfFlatten.CannotRedrawMessage"/>).</exception>
    public static async Task<string?> CopyWithoutFormAsync(Qpdf qpdf, string inputPath, string scratch, CancellationToken ct)
    {
        if (!(await DescribeAsync(qpdf, inputPath, scratch, ct).ConfigureAwait(false)).Any)
            return null;

        var copy = Path.Combine(scratch, "form.pdf");
        var input = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (input.ConfigureAwait(false))
        {
            var to = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
            await using (to.ConfigureAwait(false))
                await input.CopyToAsync(to, ct).ConfigureAwait(false);
        }

        string flat;
        try
        {
            flat = await new PdfFlatten(qpdf) { ScratchRoot = scratch }.RunAsync(copy, ct).ConfigureAwait(false);
        }
        catch (OperationSkippedException)
        {
            flat = copy; // a group without fields: nothing to draw, but still to take out
        }

        // A field with no answer and no drawing stays, and its group with it. A group becomes null; a widget, which a page
        // lists, becomes an annotation that shows and does nothing (qpdf takes a null there for damage it repaired).
        var left = await DescribeAsync(qpdf, flat, scratch, ct).ConfigureAwait(false);
        if (left.Fields.Count == 0)
            return flat;
        var update = Path.Combine(scratch, "fields.json");
        var objects = new JsonObject();
        foreach (var (key, widget) in left.Fields)
        {
            objects[key] = new JsonObject
            {
                ["value"] = widget
                    ? new JsonObject { ["/Type"] = "/Annot", ["/Subtype"] = "/Link", ["/F"] = HiddenFlag, ["/Rect"] = new JsonArray(0, 0, 0, 0) }
                    : null,
            };
        }

        await File.WriteAllTextAsync(update, new JsonObject { ["qpdf"] = new JsonArray(left.Header, objects) }.ToJsonString(), ct).ConfigureAwait(false);
        var bare = Path.Combine(scratch, "bare.pdf");
        await qpdf.UpdateFromJsonAsync(flat, update, bare, ct).ConfigureAwait(false);
        return bare;
    }

    /// <summary>Fails when anything of a form is in the PDF at <paramref name="outputPath"/>, not yet handed over.</summary>
    public static async Task RequireNoneAsync(Qpdf qpdf, string outputPath, string scratch, CancellationToken ct)
    {
        if ((await DescribeAsync(qpdf, outputPath, scratch, ct).ConfigureAwait(false)).Any)
            throw new PdfException(PdfError.CannotRedrawForm, FieldLeftMessage);
    }

    /// <param name="Any">Whether there is a field anywhere, also inside another object.</param>
    /// <param name="Fields">The objects that are fields themselves, as qpdf names them (<c>obj:N G R</c>), and whether a page lists them.</param>
    private sealed record Description(bool Any, List<(string Key, bool Widget)> Fields, JsonObject Header);

    private static async Task<Description> DescribeAsync(Qpdf qpdf, string path, string scratch, CancellationToken ct)
    {
        var described = Path.Combine(scratch, $"{Guid.NewGuid():N}.json");
        await qpdf.TransformAsync(path, described, ["--json-output=2", "--json-stream-data=none"], ct).ConfigureAwait(false);
        var any = false;
        var fields = new List<(string Key, bool Widget)>();
        var header = new JsonObject();
        try
        {
            await Task.Run(() => QpdfJsonFile.Read(described, (element, key, value) =>
            {
                if (element == QpdfJsonFile.Header)
                    header[key] = value?.DeepClone();
                if (element != QpdfJsonFile.Objects || !key.StartsWith("obj:", StringComparison.Ordinal) || value is not JsonObject entry)
                    return;
                if (entry["value"] is JsonObject dictionary && IsField(dictionary))
                    fields.Add((key, IsWidget(dictionary)));
                any = any || HasField(entry);
            }, ct), ct).ConfigureAwait(false);
        }
        catch (InvalidDataException e)
        {
            throw new PdfException(PdfError.NotPdf, PdfDocument.NotPdfMessage, e);
        }

        return new Description(any, fields, header);
    }

    // A field has a type; a group of fields, a name and what is under it; a widget shows a field; an answer may stand in a
    // group. A comment has a name too (/T, who wrote it), but none of these.
    private static bool IsField(JsonObject dictionary) =>
        dictionary.ContainsKey("/FT")
        || (dictionary.ContainsKey("/T") && (dictionary.ContainsKey("/Kids") || dictionary.ContainsKey("/V")))
        || IsWidget(dictionary);

    private static bool IsWidget(JsonObject dictionary) =>
        dictionary["/Subtype"] is JsonValue subtype && subtype.TryGetValue<string>(out var name) && name == "/Widget";

    // At most QpdfJsonFile.MaxDepth deep: the reader refuses more.
    private static bool HasField(JsonNode? node) => node switch
    {
        JsonObject dictionary => IsField(dictionary) || dictionary.Any(entry => HasField(entry.Value)),
        JsonArray array => array.Any(HasField),
        _ => false,
    };
}
