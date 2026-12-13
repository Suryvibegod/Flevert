# Add watermark… on pictures

Status: idea, not built (2026-12-14). Written by an idea review of six agents, three judges and a chooser; check it against the code before building.

**Status: new build.** `docs/specs/picture-tools.md` lists it under "Để sau"; this pick moves it up.

## How might we
How might we let someone write "Chỉ dùng để thuê phòng…" across a photo of their ID card, or a shop name on 50 product photos, and still get a picture to send? Today the README tells people to run `Combine into PDF` first, which is no use when Zalo or a shop page wants a JPG.

## Direction
The PDF watermark, for pictures: same label, same dialog, same text rules, same slanted repeated pattern. The text becomes part of the pixels.

## Menu
- Place: every readable picture type, Shift + right-click > `Flevert: more picture tools`, last entry. `Looks` already has this label (icon `draw_text`, group 2), so a separator appears before it.
- Exact label: `Add watermark…`
- Id: `image.watermark`
- The main picture menu is full (16 of 16). Moving `Convert to > TIFF` out to give this a place there is the maintainer's decision; do not do it in this task.

## Dialog
Reuse `WatermarkDialog.cs` and, on Linux, `ZenityWatermarkPrompt`. Only the heading changes for pictures: `Type the text to write across <name>, such as what the copy is for. It makes the picture harder to reuse; someone with an editor can still remove it.` Add a flag to `WatermarkQuestion` for this. Never promise that it protects the picture.

## Output
`<name> (watermarked).<ext>` beside the original.
- JPG, PNG and WebP keep their type. HEIC, HEIF, AVIF, BMP, TIFF and a still GIF give `.jpg`. A lossless WebP stays lossless.
- Upright, colour profile kept, GPS and camera details removed, since the copy is made for sharing.
- JPG quality 92, WebP 90, as `Convert to` uses.

## Drawing
- Follow `AddWatermark` in `src/Flevert.Pdf/PdfToolsWorker.cs`: 45 degrees, size about 1/14 of the shorter side, smaller when the text is long, alternate rows shifted by half a step, at most 300 copies.
- Different from the PDF: use light text with a thin dark outline, both see-through (start at about 40% opacity), because grey at 30% disappears on a dark or busy photo. Set the final values by looking at samples.
- Font: `SystemFont.Path` (Windows' Arial). Text check: `WatermarkPrompts.Problem`.

## First step: a half-day spike
No code draws text with Magick.NET yet, and `MagickSetup` refuses every coder not on its list. Prove, in this order:
1. Magick.NET's drawing API writes Vietnamese text from the Arial file under the current policy, WITHOUT loosening the policy.
2. The text is never interpreted: `%w`, `%[fx:1+1]`, `@C:\Windows\win.ini`, `\n`, quotes and braces come out as typed.

If either fails, draw one copy of the text with pdfium on a blank page that Flevert makes itself (the PDF watermark already loads Arial that way), then place that bitmap on the picture with Magick.NET. Do not change the policy.

## Where the code goes
The operation lives in `Flevert.Pdf`, as `ImagesToPdf` does, because the text check, font and prompt types are there and `Flevert.Image` cannot reference `Flevert.Pdf`. Do not move them. `ImageMetadata` is already visible to `Flevert.Pdf`.
- Ask for the text BEFORE taking a share of the memory budget: get the text, then run the drawing inside a `BudgetedOperation`. A dialog left open must not block other picture work.
- Add a small interface with `WithPrompt(IWatermarkPrompt)` that both watermark operations implement, and test for it in the two `Program.cs` files instead of `operation is PdfWatermarkMenu`.
- The README line that sends people through `Combine into PDF` must go.

## Assumptions to validate
- The text reads on a white page, a dark picture and a busy one, and still lets the name and number on a card be read. Look at 6 synthetic samples, including a made-up card. No real ID photo in the repository.

## MVP scope
In: 1 to 100 pictures, one text for all, one output each, a failed file does not stop the others.
Out: logo, corner position, colour, size or opacity choices, remembering the last text.

## Not doing
Finding and covering the ID number or QR code: one miss would leak what the user believes is hidden.

## Errors
- Animated GIF or WebP: `This picture is an animation: Flevert can write text only on still pictures.`
- TIFF with several pages: `This TIFF has several pages: use Combine into PDF, then Add watermark… on the PDF.`
- Arial missing: the PDF watermark's message. No window: each file fails at once, with picture wording.
- Any failure writes nothing.

## Acceptance

- [ ] Spike result written in docs/specs/picture-tools.md: which drawing route was taken, and that the ImageMagick policy is unchanged.
- [ ] 'photo.jpg' with the text 'Chỉ dùng để thuê phòng 12/2026' gives 'photo (watermarked).jpg' of the same upright size, with text visible in every cell of a 3 × 3 grid over the picture.
- [ ] The mark is visible on an all-white and on an all-black picture (a test measures the changed pixels on both).
- [ ] '%w', '%[fx:1+1]', '@C:\Windows\win.ini', a backslash, quotes and braces are drawn as typed: no file is read and nothing is expanded.
- [ ] JPG, PNG (transparency kept) and WebP keep their type; HEIC, HEIF, AVIF, BMP, still GIF and one-page TIFF give .jpg; a portrait phone photo comes out upright.
- [ ] No GPS, camera data, XMP or comment is left in the output; the colour profile is kept.
- [ ] Text with a letter Arial lacks, an empty text, two lines, an invisible character or more than 100 characters is refused in the dialog with the PDF watermark's reasons.
- [ ] One answer serves a batch; Cancel skips; FLEVERT_HEADLESS fails each file at once; an animation and a TIFF with several pages fail with their messages and write nothing.
- [ ] No share of the memory budget is held while the dialog is open (a test uses a prompt that never answers while another picture operation finishes).
- [ ] A very small picture (100 × 60) and a very wide one (8000 × 400) do not fail and draw no more than 300 copies.
- [ ] Every existing PDF watermark test passes, and the second picture menu stays at 16 entries or fewer.
