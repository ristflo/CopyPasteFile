# CopyPasteFile

CopyPasteFile saves what you copied as a new file: press Ctrl+V in a folder in Windows Explorer or on the desktop. The file is named, for example, `Rhino <date> <time>.3dm` and selected with its name ready to be edited. You can choose how new files are named. If you like, it also adds **Paste as file** to the menu of folders.

| Copied | File |
|---|---|
| Objects in Rhino 8 or 9 | .3dm, .svg, .pdf, .dwg, .png or .jpg |
| Components in Grasshopper | .gh, .ghx |
| Artwork in Illustrator | .svg, .pdf, .png or .jpg |
| Cells in Excel | .csv, .tsv, .png, .jpg, .txt or .md; also .xml with formulas and .tex |
| Text in a browser, Word, Outlook or OneNote | .txt, .md, .html or .rtf (Word and Outlook); also as .csv if it is mainly a table |
| Equation in Word, PowerPoint or OneNote | .mml |
| Image, also as text such as `data:image/png;base64,…` | .png or .jpg; also .tif |
| Chart or shape in Office or Visio | .png or .jpg; also .emf |
| JSON, the output of `git diff`, a selection in KiCad's board editor, a web address | .json, .patch, .kicad_pcb, .url |
| Text | .txt |

The formats after "also" are off at first, so that the popup stays short. Turn them on in the settings.

It also works in the other direction: copy a file in Explorer and paste its contents into another program, such as an .svg file into Rhino or a .csv file into Excel.

## Requirements

- Windows 10 or 11 with .NET Framework 4.8, which Windows 11 and current versions of Windows 10 include
- To build it: nothing else, because Windows includes the C# compiler

## Install

Download `CopyPasteFile-<version>-win-portable.zip` from the [releases](https://github.com/ristflo/CopyPasteFile/releases), unpack it anywhere and run `CopyPasteFile.exe`. The program is not signed, so Windows may warn before the first start; choose **More info** and then **Run anyway**.

On the first start CopyPasteFile asks how to run:

- **Install (recommended)** copies the program and its documents to `%LOCALAPPDATA%\Programs\CopyPasteFile`, adds a Start-menu entry and an entry in Windows Settings > Apps > Installed apps, and needs no administrator rights. It then offers to delete the copy you started, and opens the settings. If the box about Ctrl+V is ticked, the background program starts now and at every sign-in. Installing over an older version keeps its settings. If the installation fails, the previous version is put back.
- **Run from this folder** is remembered. The background program can be turned on then, but not the menu entry **Paste as file**. **Install for this user** on the page App of the settings installs it later.

### Update

While the background program runs, CopyPasteFile checks GitHub for a new version two minutes after it starts and then once a day; so does the settings window when it opens and a check is due (**Check for updates once a day** on the page App, on by default). **Check for updates** on the same page checks at once.

When there is a new version, a small window in the corner of the screen offers **Download and install**, **Skip this version** and **Remind me later**. It waits until no program fills the screen and doesn't take the keyboard focus. **Remind me later**, or closing the window, asks again at the next daily check. A skipped version is not offered again, but a newer one is. The page App shows the new version with **Install now**, **Release notes** and **Skip this version**.

With **Install updates automatically** (off by default, and only together with the daily check) a new version is installed without asking, as soon as nothing is being pasted and the settings are closed.

An update downloads the release's zip into the folder `updates` next to the program and checks it against the release's `.sha256` file and that the program in it is CopyPasteFile in the release's version. Only then is the program replaced: the running one is renamed to `CopyPasteFile.exe.old`, the new one starts and deletes the old one and the download. If anything doesn't match, nothing is installed. If the new version can't be started, the previous one is put back.

Version 1.8 and older don't check for updates. Install the new version over them once.

### Uninstall

Remove an installed copy in Windows Settings > Apps > Installed apps, or with **Uninstall…** on the page App. A copy that runs from its own folder has **Delete this copy…** there instead. Both ask first, and whether to delete your settings, too. Only CopyPasteFile's own files are deleted, each by its name, and a folder only if it is CopyPasteFile's own and nothing else is left in it. When you delete a copy that runs from its own folder, a README, license or `conversions.ini` there that seems to belong to another program stays.

## Build

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
powershell -ExecutionPolicy Bypass -File .\tests\run.ps1
powershell -ExecutionPolicy Bypass -File .\tools\make-portable.ps1
```

`build.ps1` compiles `build\CopyPasteFile.exe`. The tests leave the clipboard, the installed program and its settings alone. `tools\make-portable.ps1` runs the tests and packs the program with this README and the license into `dist\CopyPasteFile-<version>-win-portable.zip`. Next to it, it writes `<zip>.sha256`. A release needs both files: the program installs no update without the checksum.

`install.ps1` builds the program and installs it for the current user. Add `-CtrlV` to turn on the background program, or `-Uninstall` to uninstall. Without `-CtrlV`, a first installation turns on neither Ctrl+V nor the menu entry; choose in the settings, under **App**.

## Use

### Paste with Ctrl+V

Copy something, open a folder in Explorer or go to the desktop, and press Ctrl+V. This needs the background program, which you can turn on when you install, or on the page **App** of the settings.

The program takes over Ctrl+V only while Explorer or the desktop is active and the clipboard holds something it can save, but no files. If it holds text, as after copying in Word, Excel or a browser, the list of files must also have the keyboard focus: click a file or an empty area first. Copying files, and pasting text into a rename box, the address bar or the search box, work as usual.

### Paste as file in the menu

This entry is off at first. Turn it on in the settings of the installed program: **Show "Paste as file" in the menu of folders** on the page **App**. It works without the background program. If you update from a version before 1.14, which always had the entry, it stays until you turn it off.

Right-click an empty area in a folder or on the desktop and choose **Paste as file**. Or right-click a folder itself: the file is then saved in it, and the folder opens to show the new file. With the default Windows 11 menu, the entry is under **Show more options** (or Shift+F10).

### Choose the format

If the copied data can be saved in several formats, the file is first saved in the first one, and a small popup below the file name shows all of them. There are two ways to choose another:

- Click its button. The name typed so far is kept, and you can go on typing.
- Type its extension at the end of the name, for example `plan.svg`, and press Enter.

The file is then replaced by one with the right contents, not just renamed. The popup disappears when you finish the name. The order of the conversions in the settings decides which format comes first. At first, text is saved as .txt, except for special kinds such as tables, JSON or a web address.

Finish choosing before copying something else. If the clipboard changes between choices or the saved file has been edited, the program keeps the existing contents. On file systems where Windows cannot provide a file identifier, only the first format is saved.

### Names of new files

New files are called `<type> <date> <time>`, for example `Image 2026-12-31 23-59-59.png`. To change that, open the page **Paste to file** of the settings and edit **File name**. **Insert** lists the parts that are replaced when you paste, and an example shows the result:

| Part | Replaced by |
|---|---|
| `{type}` | the kind of content, such as Image, Table or Rhino |
| `{date}`, `{time}` | the date and time of pasting, as `2026-12-31` and `23-59-59` |
| `{program}` | the program in which it was copied, with its name in the settings |
| `{text}` | the beginning of the copied text, up to 50 characters of its first line with words, without list marks and most code |
| `{folder}` | the name of the folder in which the file is saved |
| `{n}` | the lowest number for which the folder has no file with this name, whatever its type |

For example, `{date:yyMMdd} {text}` gives `261231 Meeting notes.md`, and `{folder} {n:000}` gives `Site 001.png`, `Site 002.png` and so on. The date and the time take the [custom formats of .NET](https://learn.microsoft.com/dotnet/standard/base-types/custom-date-and-time-format-strings), and `{n}` zeros for its length.

A part that is not known, such as the text of a copied picture, is left out together with the separator before it. Characters that a file name can't contain become spaces. If nothing is left, the default name is used. A name that is too long for Windows is cut off at the end. If a file with the same name and type exists, the new one gets a number, such as `(2)`.

### Paste files into other programs

With the background program running, copy a single file in Explorer, switch to the other program and paste.

| File | Program | Result |
|---|---|---|
| .png, .jpg, .bmp, .gif, .tif, .webp, .heic, .avif, .jxr, .ico | Rhino 8 and 9, Word | Picture |
| .3dm, up to 500 MB | Rhino 8 and 9 | Objects |
| .gh, .ghx | Grasshopper in Rhino 8 and 9 | Components and wires |
| .svg | Rhino 8 and 9 | Curves |
| .pdf | Illustrator, InDesign, Photoshop | Artwork |
| .csv, .tsv | Excel | Cells |
| .csv, .tsv | Word, PowerPoint, OneNote, Outlook | Formatted table |
| .md, .html, .htm | Word, PowerPoint, OneNote, Outlook | Formatted text |
| .rtf | Word, Outlook | Formatted text |
| .mml | Word, PowerPoint, OneNote | Equation |
| .url | Edge, Chrome, Firefox, Brave, Teams | Web address |
| .3dm, .blend, .stl, videos | Word, PowerPoint, Outlook, OneNote | The preview shown in Explorer |
| .txt, .md, .json, source code, KiCad files and others | Word, Notepad, Notepad++, KiCad | Text |

When one of these programs becomes active, the contents are added to the clipboard next to the copied file. The file can therefore still be pasted in Explorer afterwards. Programs that accept both a file and its contents may then choose the contents until something else is copied. You can choose other programs in the settings.

Pictures with transparent areas are offered in two forms: as PNG, which keeps the transparency, and as a plain bitmap on white for programs that do not read PNG from the clipboard. The program you paste into chooses. Reading .webp, .heic and .avif files needs the free image extensions from the Microsoft Store, which Windows 11 usually includes; .heic files also need the HEVC extension.

To paste a Grasshopper file, press Ctrl+V in the Grasshopper window, not in the model. The components are added to the open definition. Definitions of Grasshopper 2 are not supported.

In a .csv file, the separator can be a comma, a semicolon or a tab. Decimal commas, as in `1,5;2,5`, are recognized. A .tsv file uses tabs. An explicit `sep=` line takes precedence. Text files, including .csv and .html, are read in the encoding that a mark at their start tells, or else as UTF-8 or, if they are not valid UTF-8, in the encoding of Windows. An .html file can also name its encoding itself. Numbers with leading zeros and numbers with more than 15 digits stay text when pasted into Excel. Exporting up to one million cells to CSV preserves the displayed values. When opening a CSV, spreadsheet programs may interpret values beginning with `=` as formulas.

### Pause or exit

Click the icon in the notification area to open the settings. Right-click it to pause CopyPasteFile or to exit. While it is paused, the arrows of the icon are gray, Ctrl+V works as it does without CopyPasteFile, and copied files are not prepared for other programs. Both last until the next sign-in. To start it again sooner after exiting, turn it on under **App** in the settings.

## Settings

Open **CopyPasteFile** from the Start menu, or click the icon in the notification area. The sidebar lists the pages.

- **Paste to file** lists the conversions that save the clipboard as a file, **Copy from file** those that paste the contents of a copied file into a program. Turn each one on or off with its check box. Select a conversion to see below the list what it does, its limits and its programs; **Change…** chooses those.
  - **File name** on **Paste to file** is how all new files are named; see [Names of new files](#names-of-new-files).
  - On **Paste to file**, the first format that fits is saved, so the order matters: drag a row, or press Alt+Up or Alt+Down. Escape cancels the dragging.
  - **Copy from file** is grouped by the kind of content. Its order makes no difference.
- **A page for each program** shows the conversions that are ticked or usual for it: which save something copied in it, and which paste a file into it. Explorer's page starts with the files saved and copied there. Conversions chosen for **Every program** are named below and changed on that page. Everything else is under **More conversions**. A conversion that is ticked but off has a link to turn it on, for all its programs.
- **Executables**, on the page of a program, lists the program files the name stands for. Each can be turned on or off:
  - **Add file…** opens the Windows file dialog, where you can choose several programs or shortcuts. **Add running…** lists the programs that have a window open.
  - **Find similar…** looks for the same file in neighboring folders, the Start menu, the registered programs and the running ones, and for other programs of the same product. You choose which of them to add. After adding programs, it is offered by itself if files with the same name are found.
  - An executable stands for one file or, with **In any folder**, for every file with its name. It can be limited to a main version. Programs that move to a new folder with each update are added for any folder.
- **Add program** below the sidebar lets you choose a program that is running, or its file with **Browse…**. The buttons beside its name duplicate or delete it.
- **App** turns the menu entry **Paste as file** and the background program on or off, and has the updates, the installation and the settings file. What you change there applies at once, without saving, except for **Restore defaults**. It also shows the last problem, such as a copied file that could not be converted.
- **About** shows the version, the license and a link to the project page.

The sidebar lists only the programs that Windows finds on this computer. The others stay in the settings; the link above **Add program** shows them.

Changes apply as soon as you save. The window stays open. They are stored in `conversions.ini` next to the program, for an installed copy in `%LOCALAPPDATA%\Programs\CopyPasteFile`. The page App shows the path. You can also edit the file by hand:

```ini
[File names]
template = {type} {date} {time}

[Programs]
Explorer = explorer.exe
Rhino 9 = Rhino.exe, version 9
Photo editors = C:\Program Files\Example\Editor.exe
Photo editors = paint.exe, off

[Image file to picture]
active = yes
from = Explorer
to = Rhino 9, Photo editors
```

Under `[Programs]`, each line is one executable, given by its file name or full path. Lines with the same name belong to the same program, and `off` turns one of them off.

`*` stands for every program. `Unknown` in a `from` list stands for programs that Windows cannot name, for example because they have been closed since. The settings window reports a mistake with its line, and saving there replaces the whole file, including comments. Conversions that are not in the file use the defaults.

- Files can only be pasted in Explorer, so that is the only possible program for pasting with conversions that create a file.
- If a clipboard tool replaces what another program has copied, Windows reports that tool as the source. Add it to the programs and choose it under **Copied in** in that case.

## Supported formats

The complete lists, with the programs of the default settings.

### Files that can be pasted into programs

| File types | Pasted as | Into |
|---|---|---|
| .png, .jpg, .jpeg, .bmp, .gif, .tif, .tiff, .webp, .heic, .heif, .avif, .jxr, .wdp, .ico | Picture | Rhino 8 and 9, Word |
| .3dm | Rhino objects (Rhino 6 or later) | Rhino 8 and 9 |
| .gh, .ghx | Grasshopper components | Rhino 8 and 9, in the Grasshopper window |
| .svg | Drawing | Rhino 8 and 9 |
| .pdf | Artwork | Illustrator, InDesign, Photoshop |
| .csv, .tsv | Cells | Excel |
| .csv, .tsv | Table | Word, PowerPoint, OneNote, Outlook |
| .html, .htm | Formatted text | Word, PowerPoint, OneNote, Outlook |
| .md, .markdown | Formatted text | Word, PowerPoint, OneNote, Outlook |
| .rtf | Formatted text | Word, Outlook |
| .mml | Equation | Word, PowerPoint, OneNote |
| .url (http and https only) | Web address | Edge, Chrome, Firefox, Brave, Teams |
| Text files, see below | Text | Word, Notepad, Notepad++, KiCad |
| .3dm, .blend, .stl, .mp4, .m4v, .mov, .avi, .wmv, .mkv | The preview shown in Explorer | Word, PowerPoint, Outlook, OneNote |

Text files are those with the extensions .txt, .md, .log, .csv, .tsv, .json, .xml, .yaml, .yml, .ini, .cfg, .toml, .svg, .html, .htm, .css, .js, .ts, .py, .cs, .xaml, .cpp, .c, .h, .hpp, .java, .sql, .ps1, .psm1, .bat, .cmd, .sh, .tex, .mod, .ino, .patch, .diff, .rs, .go, .kt, .kts, .swift, .rb, .php, .lua, .r, .m, .vb, .fs, .bib, .sty, .scad, .gcode, .nc, .kicad_mod, .kicad_pcb, .text, .rst, .adoc, .srt, .vtt, .ics, .vcf, .jsonl, .geojson, .gpx, .kml, .xsd, .xsl, .xslt, .jsx, .tsx, .mjs, .vue, .scss, .less, .ipynb, .cc, .cxx, .hh, .hxx, .pl, .jl, .dart, .scala, .gradle, .hs, .f90, .pas, .asm, .vbs, .ahk, .bash, .zsh, .conf, .config, .properties, .env, .reg, .inf, .csproj, .sln, .props, .targets, .resx, .gitignore, .gitattributes and .editorconfig, and files named README, LICENSE, COPYING, AUTHORS, CHANGELOG, NOTICE, Makefile or Dockerfile without an extension.

### Files that can be created in Explorer

| New file | Made from |
|---|---|
| .3dm | Rhino objects |
| .gh, .ghx | Components copied in Grasshopper, or their text copied from a web page |
| .svg, .pdf | A drawing copied in Rhino or Illustrator |
| .dwg | A drawing copied in Rhino |
| .emf ¹ | A drawing copied in Excel, PowerPoint, Word or Visio |
| .csv | Excel cells, or a table copied in a browser, Word or OneNote, if at least 80% of the copied text is in it |
| .tsv | Excel cells |
| .xml ¹ (spreadsheet), .tex ¹ (table) | Excel cells |
| .mml | An equation copied in Word, PowerPoint or OneNote |
| .png, .jpg | A picture copied in any program, a picture as text (`data:image/…`), or a drawing if the program copies neither a picture nor text |
| .tif ¹ | A picture copied in any program |
| .txt | Any text |
| .md | Formatted text copied in a browser, Word, Outlook, OneNote or Excel |
| .html | Formatted text copied in a browser, Word, Outlook or OneNote |
| .rtf | Formatted text copied in Word or Outlook |
| .json | Text that is a complete JSON object or list |
| .patch | Text that starts like the output of `git diff` |
| .kicad_pcb | A board copied in KiCad |
| .url | Text that is one http or https address |

¹ Off at first. Turn it on in the settings.

### Clipboard formats

"Written" means the format is put on the clipboard when a copied file is pasted into a program. "Read" means the format is used to create a new file in Explorer.

| Clipboard format | Written for | Read for |
|---|---|---|
| `CF_HDROP` (15, the copied files) | — | Every conversion from a file |
| `CF_UNICODETEXT` (13) | Text files, .url files, .gh and .ghx files | .txt, .json, .patch, .kicad_pcb, .gh, .ghx, .url, SVG code and pictures copied as text; Excel cells together with `Csv` |
| `Csv` | — | Recognizing Excel cells for .csv, .tsv, .tex and .md; the contents come from the Unicode text |
| `XML Spreadsheet` | .csv and .tsv files pasted into Excel | .xml spreadsheet |
| `HTML Format` | .csv, .tsv, .html and .md files | .md, .html, and .csv from a copied table |
| `Rich Text Format` | .rtf files | .rtf |
| `MathML` | .mml files | .mml |
| `MathML Presentation` | — | .mml |
| `CF_DIB` (8) | Picture files, Explorer previews | .png, .jpg, .tif |
| `PNG` | Picture files with transparent areas | .png, .jpg, .tif |
| `CF_BITMAP` (2), `CF_DIBV5` (17), `image/png`, `image/webp`, `image/tiff`, `image/bmp`, `image/gif`, `GIF` | — | .png, .jpg, .tif |
| `image/jpeg`, `image/jpg`, `JFIF` | — | .jpg without a further loss of quality; .png, .tif |
| `CF_ENHMETAFILE` (14) | — | .emf; .png, .jpg and .tif if there is neither a picture nor text |
| `image/x-inkscape-svg` | .svg files pasted into Rhino | .svg |
| `image/svg+xml` | .svg files pasted into other programs | .svg |
| `Scalable Vector Graphics` | — | .svg |
| `Portable Document Format` | .pdf files | .pdf |
| `Rhino <version> 3DM Geometry` | .3dm files, for the Rhino version that is pasted into | .3dm |
| `AutoCAD.r15` to `AutoCAD.r30` | — | .dwg, from the temporary file whose path the format holds |

The conversions to .json, .patch, .kicad_pcb, .gh, .ghx and .url have no clipboard format of their own: they check what the copied text contains.

## Limits

- The conversions to Office programs, Adobe programs, browsers and KiCad have only been tested without these programs. If a program ignores the added contents, it pastes as before.
- Large files can take a moment to prepare. The background program skips images above 256 MB or 64 megapixels and tables above 20 MB, one million cells or 64 million characters of spreadsheet XML. JPEG export also has a 64 megapixel limit. DWG export reads up to 500 MB from a drive-letter path supplied by the drawing program.
- Copied data is skipped if it is larger than 500 MB, or 256 MB for a picture file, 128 MB for spreadsheet XML, 100 MB for a drawing or .rtf, 50 MB for formatted text, 200 million characters for a .txt file, and 20 million for other files made from text. A table with more than one million cells, and formatted text that is too large for Markdown, are not saved, instead of saving only a part.
- Grasshopper files are converted with the library `GH_IO.dll` of the Rhino version installed on this computer. Without Rhino, only .ghx files can be used and created. Tested with the copy and paste functions of Grasshopper in Rhino 8 and 9, but not yet by hand in its window.
- Transparency is kept in a new file if the source program puts PNG data on the clipboard, as browsers usually do.
- A .jpg file is smaller than a .png file, but has no transparency, and text and lines get slightly blurred.
- Existing files are never overwritten.

## Privacy

- What you copy and paste stays on your computer. CopyPasteFile keeps no log.
- The update check is one request to `api.github.com` for the latest release, with the generic User-Agent `CopyPasteFile-Updater` and nothing about you or your settings. Updates are downloaded only over HTTPS from GitHub (`github.com` and its download hosts). Turn off **Check for updates once a day** to stop the check.

| File | Path |
|---|---|
| Conversions and programs | `conversions.ini` next to the program |
| Updates and the choice to run from a folder | `CopyPasteFile.state.ini` next to the program |
| Updates | `updates\` next to the program, only while an update is installed |
| Installed program | `%LOCALAPPDATA%\Programs\CopyPasteFile`, with `CopyPasteFile.lnk` in the Start menu |
| Registry | under `HKCU\Software`: `Classes\Directory\Background\shell\CopyPasteFile` and `Classes\Directory\shell\CopyPasteFile` (the menu entries, if they are turned on), and under `Microsoft\Windows\CurrentVersion`: `Uninstall\CopyPasteFile` and, if the background program is on, the value `CopyPasteFile` in `Run` |

## Troubleshooting

| Problem | What to do |
|---|---|
| **Paste as file** is missing in the menu | Turn it on in the settings, on the page App. Only an installed copy has that switch. In Windows 11, look under **Show more options**. |
| Ctrl+V does nothing in Explorer | Check that the background program is on, on the page App. If you copied text or cells, click a file or an empty area in the folder first. If another program has reserved Ctrl+V, the page App says so. |
| A copied file is not pasted into a program | The page App names the last file that could not be converted and the likely reason. Otherwise, check on the program's page that the conversion is ticked. |
| Illustrator copies the wrong format | Illustrator decides what it copies: see **Preferences > Clipboard Handling**, where PDF and **Include SVG Code** can be turned on. |
| The settings report a mistake in `conversions.ini` | Correct the line it names, or save in the settings to replace the file. |
| An update failed | The page App says why. The previous version goes on working. Try again, or download the new version from the release page, start it and choose **Install**. If the message names a `CopyPasteFile.exe.old`, that is the previous version; see the next row. |
| CopyPasteFile doesn't start after an update | Rename `CopyPasteFile.exe.old` back to `CopyPasteFile.exe`, if it is still there, or install the release again. |

## Development

| Folder | Contents |
|---|---|
| `src` | `Program.cs` starts the application and holds the version. |
| `src\clipboard` | The background program: watching the clipboard, Ctrl+V and the icon in the notification area. |
| `src\conversions` | The conversions, one class each. |
| `src\explorer` | Creating and naming the file, and the popup with the formats. |
| `src\settings` | The settings file, finding programs and the settings window. |
| `src\setup` | Installing, updating and removing. |
| `ui` | The window layouts and colors, embedded in the program. |
| `icons` | The icons as SVG files. After changing one, run `icons\make-icons.ps1` to create the `.ico` files. |
| `tests` | The regression tests, a program of their own. |
| `tools` | The script that makes a release. |

To add a conversion:

1. In `src\conversions`, derive a class from `FileToClipboard` or `ClipboardToFile`. See `TextConversions.cs` for both directions. Use C# 5, which the compiler in Windows supports.
2. Register the class in `Conversion.CreateAll` in `Conversion.cs`. Give it a unique, stable name and add the matching section to `conversions.ini`. File outputs need distinct extensions for the popup.
3. Add regression cases in `tests` and run them. The settings window reads the details from the class.

The version is major.minor.patch and set in `src\Program.cs`; `app.manifest` repeats it. Raise the patch number for fixes, the minor number for new features and the major one for changes that break settings or habits. A release is tagged `v<version>` and carries the portable zip and its `.sha256` file; the program compares the tag with its own version. Attach the `.sha256` file before the zip.

Command-line arguments: a folder (paste as a file there), `/into <folder>` (the same, and open the folder), `/settings`, `/hotkey` (the background program) and `/uninstall`. The program itself also uses `/install`, `/install-hotkey`, `/update` and `/after-update`. A build of the source code (with `src\Program.cs` in the program's folder or up to five folders above it) never updates or deletes itself. The tests of the setup use temporary folders and a registry key of their own.

## License

Copyright © 2026 [ristflo](https://github.com/ristflo). CopyPasteFile is free software under the MIT License; see [LICENSE](LICENSE). It contains no third-party libraries.
