# Compress under a size… (PDF)

Status: idea, not built (2026-12-14). Written by an idea review of six agents, three judges and a chooser; check it against the code before building.

**Status: new build, start here.** `docs/specs/picture-tools.md` (v1.5.0, on `feat/media-tools`) puts it under "Để sau"; this pick moves it up. It also reopens decision 2 of P1 in `docs/specs/pdf.md` ("For sharing một mức… Không thêm mức thấp hơn"). Record the change: the user now names a limit, and below the readable floor Flevert refuses instead of writing a blurred file.

## How might we
How might we get a scanned PDF under the number an upload form gives (2, 3 or 5 MB), in one step, without sending ID papers to a web compressor?

## Direction
One entry that asks for a size. Try the gentlest method first, then step down, and write the first result that fits. Typed, not presets: the limits we found differ (3 MB for a university enrolment, about 5 MB for social insurance).

## Menu
- Place: PDF, Shift + right-click > `Flevert: more PDF tools`, directly before `Split by size`.
- Exact label: `Compress under a size…`
- Id: `pdf.compress-under-size`
- Look: `["Compress under a size…"] = new("arrow_minimize", 5)`. The icon exists.
- Windows only for now, as `Keep pages…` does it (`OperatingSystem.IsWindows() ? [...] : []`), because Linux has no dialog for it.

## Dialog
Copy the structure of `src/Flevert.Cli/WatermarkDialog.cs`, including `EnterGuard`, screen-reader names and opening later questions without taking the focus.
- Title: `Flevert — Compress under a size`
- Text: `Make <name> (12.4 MB) smaller than:`
- A number box, prefilled `3`, and a `KB` / `MB` choice, default `MB`.
- `Use this size for all N files`, ticked, shown only when N > 1.
- Buttons: `Compress`, `Cancel`.
- Accept digits with one `.` or `,` as the decimal mark (Vietnamese users type `2,5`). Allowed range: 50 KB to 1000 MB. Anything else shows the reason in the dialog.
- 1 MB = 1,000,000 bytes, as everywhere in Flevert. The last value is not remembered in this version.
- Cancel skips the file. With `FLEVERT_HEADLESS` each file fails at once and says why.

## Output
`<name> (under 3 MB).pdf` beside the original. Write the number with `.` and no trailing zeros: `(under 2.5 MB)`, `(under 800 KB)`. The original is untouched. The notification shows both sizes (`OutputNote.AddSizes`).

## Method
1. File already below the limit: skip with `This PDF is already under 3 MB.`
2. Lossless pass: the options `PdfCompress` uses. If it fits, stop: no picture lost quality. If it runs out of time or memory, go on.
3. Picture steps, each made from the ORIGINAL, never from the previous result: 150 DPI / quality 80, 150 / 65, 120 / 60, 100 / 50. Keep the first result strictly below the limit.
4. Nothing fits: write nothing and fail with `This PDF cannot go under 3 MB and stay readable: the smallest Flevert reached is 4.1 MB, for 62 pages. Send fewer pages, or split it.`

What the code needs:
- `SharingJpegQuality = 80` in `PdfRenderWorker.cs` is a constant. The quality must travel in the worker request. Add a new task word (for example `shrink-to`) with the quality in the options field, so requests for the existing `shrink` task stay byte for byte as they are.
- Trap: the worker only touches pictures drawn ABOVE the target DPI (`entry.Value.Dpi > request.Dpi`). For the new task it must also re-encode pictures at or below it, at their own pixel size (scale never above 1). Otherwise lowering the quality does nothing to a 120 DPI scan. `ImageReplacement.WriteUpdate` already drops any JPEG that is not smaller than what it replaces.
- Run `DescribeWithStreamDataAsync` once. Run the worker, `WriteUpdate` and `UpdateFromJsonAsync` once per step, each step in its own empty subfolder, deleted before the next.
- Share code with `PdfCompressSharing` (scratch folder, disk-space check, error wording) instead of copying it. `Smallest, for sharing` must behave exactly as before. Its rule "not 5% smaller, so skip" does not apply here.
- `MaxParallel` is 1, as for sharing.
- Keep the note for signed PDFs and the `PdfRepair` check.

## Assumptions to validate, first
- **The floor (100 DPI, quality 50) is readable.** Make synthetic A4 scans with the `TestOcr` helper: Vietnamese text at 9 and 11 pt, a red stamp, a blue signature. Look at them at 100% zoom. If 9 pt text or the stamp is not clear, raise the floor (110 / 55) and write the final numbers in the spec. Use no real personal papers.
- Five passes on a 100-page scan stay under about 2 minutes on a 4-core PC. If not, try the floor earlier and stop at once when it does not fit.

## MVP scope
In: one or many PDFs, each on its own, one answer for the batch.
Out: pictures with the same dialog (second slice: `ImageCompressUnder` already takes any limit); joining files; 1-bit fax scans, pictures inside forms, and text or fonts, which stay as they are.

## Not doing
Fixed presets, a quality slider, turning pages into pictures, a "write it anyway" button.

## Errors
Password-protected, damaged, more than 2,000 pages, or disk full: the same messages as `Smallest, for sharing`. In a batch, one file that cannot fit fails alone.

## Shared files
`Program.cs`, `MenuOperations.cs`, `PdfToolMenu.cs` and the menu tests get a few added lines, which other branches also do. Keep both sides when merging.

## Acceptance

- [ ] A synthetic colour scan of at least 10 MB with a typed limit of 3 MB gives '<name> (under 3 MB).pdf', strictly smaller than 3,000,000 bytes, with the same page count and page sizes, and qpdf --check passes.
- [ ] A scan whose pictures are drawn at 120 DPI with high JPEG quality still shrinks below a limit that only a lower quality can reach (proves pictures at or below the target DPI are re-encoded).
- [ ] The gentlest step that fits is used: a PDF that fits after the lossless pass has every image stream with unchanged pixels.
- [ ] A PDF that cannot fit at the floor writes nothing, leaves no temporary file or folder, and the message gives the limit, the smallest size reached and the page count.
- [ ] A PDF already below the limit is skipped with a message.
- [ ] '3', '2.5' and '2,5' are accepted whatever the Windows language; empty, 0, negative, letters, '1.000,5' and values outside 50 KB to 1000 MB are refused in the dialog with a reason; the output name always uses '.'.
- [ ] One answer serves a batch of three PDFs; one that cannot fit fails alone and the others are written; Cancel skips; FLEVERT_HEADLESS fails at once without waiting.
- [ ] A signed PDF gets the existing 'signature not valid' note; a password-protected PDF fails with the existing message.
- [ ] Every existing 'Smallest, for sharing' test passes unchanged, and requests for the old shrink task are byte for byte as before.
- [ ] A file name with '%' and Vietnamese letters works; cancelling during any step stops the worker and qpdf and leaves nothing behind.
- [ ] The floor was checked by eye on synthetic Vietnamese scans (9 and 11 pt text, red stamp, blue signature) and the final DPI and quality are written in docs/specs/pdf.md.
