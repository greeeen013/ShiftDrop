# ShiftDrop

**Drag a file, tap Shift, drop it on the wheel.** ShiftDrop converts files on your own PC, so nothing goes to an online converter.

*Česky: převodník souborů pro Windows. Táhni soubor, ťukni na Shift a pusť ho na formát v kole. Všechno se děje jen v tvém počítači a aplikaci jde přepnout do češtiny.*

## What it does

- **Converts** audio, video, pictures, documents, spreadsheets, e-books, archives and 3D models: M4A or MP4 to MP3, DOCX to PDF, STEP to STL and many more
- **Drop into app:** pick a format in the middle of a drag, keep dragging, and the other app gets the converted file as you let go
- **Works with web pages:** drag a picture out of the browser to save it, convert it or read its QR code
- **Tools:** crop, resize, compress, annotate, remove the background, trim video, merge and split PDFs, OCR, repair 3D models for printing
- **Speech to text** on your PC, including Czech
- **Paste pictures as files:** copy a picture, press Ctrl+V in an Explorer folder or on the desktop and it's saved there as a PNG (Settings > General)

## Install

Download `ShiftDrop-win-Setup.exe` from [Releases](https://github.com/greeeen013/ShiftDrop/releases) and run it (Windows 10 22H2 or 11, 64-bit).
The installer isn't signed, so Windows may warn you: choose **More info**, then **Run anyway**. It installs for your account only and updates itself.

Some formats need free programs (ffmpeg, LibreOffice, Pandoc, calibre, whisper.cpp, Mayo). Install them with one click in **Settings > Extra Formats**;
each download is checked before it is used.

## Privacy

Files are converted locally. ShiftDrop goes online only to check GitHub for updates and to download the extra programs and models you ask for.

## Credits

ShiftDrop is a modified version of [OpenShelf](https://github.com/Manan-Santoki/OpenShelf) by its contributors, used under the [MIT licence](LICENSE).
It isn't affiliated with or endorsed by that project. The macOS app in `Sources/` is the original's and isn't built here.

Changes and developer notes: [SHIFTDROP.md](SHIFTDROP.md), [windows/README.md](windows/README.md)
