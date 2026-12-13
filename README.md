<p align="center"><img src="assets/icon-256.png" width="96" alt=""></p>

<h1 align="center">Flevert</h1>

<p align="center">
<b>Right-click a photo, a PDF, a video or a song, pick what you need, and the result appears next to it.</b><br>
iPhone photos to JPG, videos small enough to send, copies without GPS, photos into one PDF. Free, and your files stay on your PC.
</p>

<p align="center">
<a href="https://github.com/Suryvibegod/Flevert/releases/latest"><img alt="Download" src="https://img.shields.io/github/v/release/Suryvibegod/Flevert?label=download&color=0067c0"></a>
<a href="https://github.com/Suryvibegod/Flevert/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/Suryvibegod/Flevert/actions/workflows/ci.yml/badge.svg"></a>
<img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4">
<a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-blue"></a>
</p>

<p align="center">
<img src="assets/demo/convert.gif" width="720" alt="Four HEIC photos selected in Explorer; right-click, Flevert, Convert, JPG; four JPG copies appear beside them and a notification says Done: 4 files">
</p>

- **iPhone photos that open anywhere**: HEIC to JPG, the right way up.
- **Photos that fit**: compress them for chat and email, or to under 500 KB, 1 MB or 5 MB.
- **Six formats**: convert between JPG, PNG, WebP, AVIF, GIF and TIFF (BMP opens too). Animations stay animated in GIF and WebP.
- **Text from pictures and scans**: Vietnamese and English, read on your PC: a screenshot or a photo of a page to `.txt`, a scanned PDF to a PDF you can search and copy from.
- **No location in what you share**: remove GPS and camera details first.
- **Videos that fit**: compress to under 10, 25 or 100 MB, convert to MP4, MOV, WEBM or GIF, take the sound out as MP3, or remove where it was filmed.
- **Audio**: convert between MP3, M4A, WAV, FLAC, OGG and Opus.
- **PDF tools**: photos into one PDF, pages into pictures, merge, split, rotate, compress, add or remove a password; remove blank pages, add page numbers or a watermark, print 2 or 4 pages per sheet.
- **Up to 100 files at once**, with one notification at the end.
- **Originals untouched**: results are saved beside them and never overwrite a file.

## Install

1. Download `Flevert-Setup-<version>.exe` from the [latest release](https://github.com/Suryvibegod/Flevert/releases/latest).
2. Run it (no administrator rights needed). Flevert is not code-signed yet, so Windows says **Windows protected your PC**: [check your download](docs/install.md#check-your-download) if you like, then click **More info** and **Run anyway**. No such button? See [Smart App Control](#smart-app-control).
3. Right-click a picture, a PDF, a video or an audio file and choose **Flevert**. On Windows 11 it is under **Show more options**, unless you chose the classic menu in setup.

For Windows 10 (1809 or later) and 11, 64-bit.

### On Linux (GNOME Files)

1. Download `Flevert-<version>-linux-x64.tar.gz` from the [latest release](https://github.com/Suryvibegod/Flevert/releases/latest), [check it](docs/install.md#check-your-download) if you like, and unpack it.
2. Run `./install.sh` in the folder it made (no root needed). It installs Flevert for you in `~/.local/share/Flevert` and adds it to the right-click menu of Files (Nautilus). If it asks for `nautilus-python`, install it (`sudo apt install python3-nautilus` on Ubuntu, Debian and Pop!_OS; `sudo dnf install nautilus-python` on Fedora) and run `./install.sh` again.
3. Restart Files (`nautilus -q`), then right-click a picture or a PDF and choose **Flevert**. The tools that Windows shows only with Shift are under **Flevert > More PDF tools**.

To remove it: `~/.local/share/Flevert/app/install.sh --uninstall`. For 64-bit x86 Linux with GNOME Files and glibc 2.34 or later (Ubuntu 22.04, Debian 12, Fedora 35 and later); other file managers, video and audio, and text from pictures and scans (OCR) are not supported there yet.

The installer records the files it owns. Uninstall keeps unrelated files; updates refuse unrecognized files inside the app folder. Linked installation paths and older preview copies without an installation manifest are refused. Move those copies to a backup location before installing again.

## The menu

**Pictures** (`.jpg .jpeg .png .webp .heic .heif .avif .gif .bmp .tif .tiff`):

| Flevert > | You get |
|---|---|
| **Convert to** > JPG, PNG, WebP, AVIF, GIF, TIFF | `photo.jpg`, upright (no GIF for HEIC and BMP pictures) |
| **Convert to** > Text | `photo.txt`, the Vietnamese or English text in the picture, read on your PC |
| **Compress** > Light (best quality), Balanced, Strong (smallest) | `photo (compressed).jpg` |
| **Compress** > Under 500 KB, 1 MB, 5 MB | `photo (under 1 MB).jpg`, the best quality that fits |
| **Remove hidden info** | `photo (no metadata).jpg`, without GPS location, camera details, XMP or comments |
| **Combine into PDF** | `photo (+3).pdf`: a page per picture, in name order, without GPS or camera details |

<p align="center">
<img src="assets/demo/combine.gif" width="720" alt="Four JPG photos, one of them in portrait, selected in Explorer; right-click, Flevert, Combine into PDF; one file IMG_2041 (+3).pdf appears beside them and a notification says Done: IMG_2041 (+3).pdf">
</p>

**PDFs**:

| Flevert > | You get |
|---|---|
| **Compress** > Smaller, same quality | `report (compressed).pdf`, smaller with the same quality; also rewrites a slightly damaged PDF so that it opens |
| **Compress** > Smallest, for sharing | `report (small).pdf`: pictures above 150 DPI brought down to 150 DPI, often a quarter to a half of the size, depending on the scan |
| **Merge PDFs** | `report (merged).pdf`, in name order |
| **Split into pages** | a folder `report (split)` with one PDF per page |
| **Convert to** > JPG images | a folder `report (pages)` with `report 001.jpg`, … |
| **Convert to** > Text | `report.txt`, the text of every page; scanned pages are read from their pictures (Vietnamese and English) |
| **Rotate** > Right 90°, Left 90°, 180° | `report (rotated).pdf` |
| **Add watermark…** | `report (watermarked).pdf` with your text across every page, such as what the copy is for; it asks for the text once for all the PDFs you selected. Anyone with a PDF editor can still remove it. The font goes into the PDF and adds about 1 MB to the file. To mark a photo, use **Combine into PDF** first |
| **Protect with password**, **Remove password** | `report (protected).pdf` (AES-256), `report (unlocked).pdf` |
| **Remove hidden info** | `report (no metadata).pdf`, without author, dates, XMP, attachments or scripts |

Less used PDF tools are one step away: hold **Shift** while you right-click a PDF, and a second entry appears, **Flevert: more PDF tools** (Explorer shows at most 16 entries in one menu, so they would not fit in the first):

| Shift + right-click > Flevert: more PDF tools > | You get |
|---|---|
| **Remove blank pages** | `report (no blank pages).pdf`, without the empty pages a two-sided scan leaves |
| **Add page numbers** | `report (numbered).pdf`, numbered "1 / 12" at the bottom centre |
| **Print layout** > 2 pages per sheet, 4 pages per sheet | `report (2 per sheet).pdf` or `report (4 per sheet).pdf` on A4, to print on less paper. Made for printing: bookmarks, links and fillable fields are not kept |
| **Fit pages to A4** | `report (A4).pdf`: Letter, A3 and odd sizes scaled to A4. Like Print layout, made for printing: bookmarks, links and fillable fields are not kept |
| **Lock filled forms** | `report (flattened).pdf`: the answers of a filled form, and comments, become part of the page, so nobody can change them |
| **Split by size** > Under 10 MB, Under 25 MB | a folder `report (parts)` with `report part 1.pdf`, …, in page order. **Under 10 MB** is the safe size for email (Gmail counts 25 MB after encoding, about 18 MB of file; Outlook takes 20 MB); **Under 25 MB** is for chat apps |
| **Convert to PNG images** | a folder `report (pages)` with `report 001.png`, …, lossless |
| **Extract images** | a folder `report (images)` with `report 001.jpg`, `report 002.png`, …: photos exactly as they are in the PDF, other pictures as PNG |
| **Make searchable (OCR)** | `report (searchable).pdf`: the same pages, with invisible text over the scanned ones, so Ctrl+F finds words and you can copy them with their Vietnamese accents; a page scanned sideways or upside down is turned the right way up |

**Videos** (`.mp4 .mov .m4v .mkv .webm .avi .wmv .3gp .mts .m2ts`):

| Flevert > | You get |
|---|---|
| **Compress** > Light (best quality), Balanced, Strong (smallest) | `clip (compressed).mp4` (H.264 and AAC); Strong also brings it down to 720p |
| **Compress** > Under 10 MB, 25 MB, 100 MB | `clip (under 25 MB).mp4`, always under that size, or a message that the video is too long to fit. **Under 10 MB** is the safe size for email |
| **Convert to** > MP4, MOV, WEBM | `clip.mp4`, upright; HDR videos from iPhones are converted to standard colours so they look right everywhere, and a video larger than 4K (8K) comes out at 4K |
| **Convert to** > GIF | `clip.gif`, at most 480 pixels and the first 30 seconds |
| **Extract audio** > MP3, M4A | `clip.mp3`, the video's first sound track |
| **Remove hidden info** | `clip (no metadata).mp4`, without where it was filmed, the camera or the software; picture and sound copied as they are, in seconds |

**Audio** (`.mp3 .wav .m4a .aac .flac .ogg .opus .wma .aiff .aif`): **Flevert > Convert to** > MP3, M4A, WAV, FLAC, OGG, Opus gives `song.mp3` beside it, with its title and artist.

Text in pictures is read by [Tesseract](https://github.com/tesseract-ocr/tesseract) (Apache-2.0), built for Flevert from source with permissive libraries only and included in the installer. A scanned page that already has more than 10 characters of real text on it (a typed header, a "Scanned with …" line, Bates numbers, a page stamp) counts as a text page and is not read by OCR, in **Convert to > Text** or **Make searchable (OCR)**. Video and audio are converted by [ffmpeg](https://ffmpeg.org/), included in the installer. It is free software under the GNU GPL, and each [release](https://github.com/Suryvibegod/Flevert/releases) has its complete source beside the setup (`ffmpeg-source-*.tar`).

PDFs, videos and songs are read in a separate process with a memory limit, so a damaged or hostile file fails on its own. For the text of a picture, Flevert decodes the picture itself, within its size limits, and only Tesseract runs as a separate process with a memory limit. If Flevert had to repair a PDF to read it, the notification says so: check that the pages look right; a signed PDF's signature is not valid in what Flevert writes, and the notification says that too. A batch that takes more than two seconds shows a progress window with **Cancel**.

<p align="center">
<img src="assets/screenshots/progress.png" width="420" alt="The Flevert progress window converting twelve photos to JPG: 8 of 12 done, with a Cancel button">
</p>

## Privacy

No account, no telemetry, no uploads. At most once a day, after a conversion, Flevert asks GitHub whether a new version is out (GitHub sees your IP address and Flevert version) but never downloads or installs anything by itself; turn this off in setup or with `flevert.exe update-check off`. The Linux version does not check.

## Coming next

**Version 1.5.0** adds tools for videos and audio. The video ones will be in a second entry, **Flevert: more video tools**, shown when you hold **Shift** while you right-click, like the PDF ones; the audio ones go in the usual **Flevert** menu.

| Coming in 1.5.0 | For | You will get |
|---|---|---|
| **Trim** > Keep the first 30 s, Keep the first 60 s, Choose start and end… | video, audio | `clip (trimmed).mp4`, cut at exactly the times you choose |
| **Rotate** > Right 90°, Left 90°, 180° | video | `clip (rotated).mp4`; MP4, MOV, M4V and 3GP without losing quality, other videos become MP4 |
| **Remove sound** | video | `clip (no sound).mp4`, with the picture untouched |
| **Make volume even** | video, audio | `clip (even volume).mp4`, brought to the same loudness as your other recordings |
| **Save a frame as JPG** | video | `clip (frame).jpg`, from the middle of the video |
| **Merge videos**, **Merge into one file** | video, audio | `clip (merged).mp4` or `song (merged).m4a`, in the order they were recorded, or by name if the files do not say when |
| **Send by** > Email (18 MB), WhatsApp (16 MB), Messenger (25 MB) | video | `clip (for email).mp4`, always under that size |
| **Cut silence at start and end** | audio | `talk (trimmed).mp3` |
| **Small file for voice** | audio | `talk (voice).mp3`, in mono, for speech |
| **Clean up page photo** | pictures | `page (clean).jpg`: white paper without shadows, stamps and coloured ink kept |
| **Resize** > Half size, 1920 px, 1280 px | pictures | `photo (resized).jpg`, never enlarged |
| **Make square** > White edges, Blurred edges | pictures | `photo (square).jpg`, nothing cut off |
| **Photos on one A4 page** > 2 per page, 4 per page | pictures | `card (A4 sheet).pdf`, such as both sides of an ID card |
| **Keep pages…** | PDF | `report (pages).pdf` with the pages you type, such as `1-3, 5, 8-`, in that order |
| The whole picture menu | `.jfif`, `.jpe` | The same as for `.jpg`, and **Convert to** > JPG without losing quality |

Ideas are welcome in [issues](https://github.com/Suryvibegod/Flevert/issues); changes are in the [CHANGELOG](CHANGELOG.md).

## Troubleshooting

### Smart App Control

With Smart App Control on, Windows 11 may block Flevert with no **Run anyway** button. **Keep it on**: turning it back on can mean resetting Windows. If Flevert got installed, uninstall it ([by hand](docs/install.md#remove-flevert-by-hand) if that is blocked too) and [watch the releases](https://github.com/Suryvibegod/Flevert/releases) for a signed one. On a work or school PC, a policy can also block setup: ask your IT department. If Smart App Control is off and setup still says Flevert stopped, [open an issue](https://github.com/Suryvibegod/Flevert/issues/new/choose) with its message.

### If the menu is missing

On Windows 11 it is under **Show more options** (Shift+F10), and Explorer shows it for at most 100 selected files. If setup reported a problem, run it again; if the problem comes back, [open an issue](https://github.com/Suryvibegod/Flevert/issues/new/choose) with its message. [Logs and other causes](docs/install.md#if-the-menu-is-missing).

### Setup refused the install folder

Setup installs only into `%LOCALAPPDATA%\Programs\Flevert`, and only if no other Windows account can change it: otherwise their code could run as you. If Flevert is already installed there, do not use its uninstaller: [remove it by hand](docs/install.md#remove-flevert-by-hand). [Causes and fixes](docs/install.md#setup-refused-the-install-folder).

### Uninstall

**Settings > Apps > Installed apps > Flevert > Uninstall** removes the program, its menu, logs and settings, and the classic menu if setup turned it on. Your converted files stay.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/) (applied for; until the first signed release, check your download with its hash and attestation). What is signed, who approves it and what Flevert sends over the network: [code signing policy](docs/code-signing-policy.md).

## Contributing and license

Bug reports, ideas and pull requests are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md), or [SECURITY.md](SECURITY.md) for security problems. [MIT license](LICENSE); bundled components' licences are in `THIRD-PARTY-NOTICES.txt` in the install folder (ffmpeg is GPL, see above).

## Contributors

- [tlong (@long89kev)](https://github.com/long89kev) — Linux port, GNOME Files menu, and Linux packaging and tests ([PR #5](https://github.com/Suryvibegod/Flevert/pull/5)).
