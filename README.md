# Leitor EPUB

A free and open source EPUB, MOBI, AZW3 (DRM-free), HTML and Markdown reader for Windows with text-to-speech using the voices installed in Windows.

## Features

- Opens EPUB 2 and EPUB 3 books, DRM-free MOBI (MOBI 6/PalmDOC) and AZW3 (KF8) books, HTML files (`.html`, `.htm`, `.xhtml`, `.xht`) and Markdown files (`.md`, `.markdown`), extracting chapters, paragraphs, notes and the table of contents. DRM-protected MOBI/AZW3 files are rejected with a specific message.
- Reads the book aloud with Windows SAPI voices, with play/pause and speed control.
- Optional neural voices **Kokoro** and **Piper** (more natural, including female and male Kokoro voices in Brazilian Portuguese), listed first in **Settings > Voice** with automatic fallback to Windows SAPI voices.
- Guided reading highlights the spoken phrase and keeps it in view; click any paragraph to start reading from that point.
- Per-book voice, a configurable pause between paragraphs, and a sleep timer that pauses after 5 to 60 minutes.
- Book identity uses the EPUB's ISBN/UUID (falling back to a content fingerprint), so moving or renaming the file keeps progress, bookmarks and voice.
- The header shows the book cover (or a generated monogram), title, author and reading progress.
- Footnotes and internal links: read the note and return automatically, or stop at the note and wait (`Enter` reads it, `Esc` continues, `Backspace` returns).
- Typography window with font, size, line spacing, text width, paragraph spacing and alignment, plus a live preview. It changes only the visual text; the audio stays the same.
- Search inside the book (`Ctrl+F`), with case- and accent-insensitive matching.
- Per-book bookmarks (`Ctrl+D` to add, `Ctrl+B` to manage), saved automatically.
- Remembers the reading position and speed for each book; progress is also saved periodically.
- 12 interface languages: Portuguese, English, Spanish, French, German, Italian, Arabic, Hindi, Chinese, Japanese, Korean and Russian.
- Right-to-left layout for Arabic: the interface mirrors and Arabic book text is aligned RTL. With an RTL voice, the horizontal arrows follow the reading direction.
- Light, dark and system themes.
- Resizable, closable chapter index; window size and position are remembered.
- Opens `.epub`, `.mobi`, `.azw3`, `.azw`, `.prc`, `.html`, `.htm`, `.xhtml`, `.xht`, `.md` and `.markdown` files by drag-and-drop, **File > Open book**, or the command line. Registering file associations in **File > Open books with a double-click...** applies only to book formats (EPUB, MOBI/AZW3 and Markdown); HTML files keep their existing default app.
- Runs as a single instance: opening another book while the reader is open loads it in the existing window.
- Keyboard shortcuts with an F1 help window, visible focus states and accessible button names.
- Voice selection with clear feedback when Windows refuses a voice; the previous voice is kept instead of silently switching.
- No account, telemetry or server component.

> There is intentionally no library/bookshelf: the app is a focused single-book reader. Use **File > Open book** to open a book and **File > Close book** to close it without exiting.

## Download

Download the latest self-contained build from the [Releases page](https://github.com/K0nz/LeitorEPUB/releases).

The Linux version (Avalonia, x64) shares the EPUB, MOBI/AZW3, HTML and Markdown reader core and is documented in [LeitorEPUB.Linux/README.md](LeitorEPUB.Linux/README.md).

Requirements:

- Windows 10 or 11 (64-bit)
- At least one Windows TTS voice (included by default)

The release zip is self-contained: you do **not** need to install the .NET runtime.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl+O` | Open book |
| `Ctrl+W` | Close the current book |
| `Ctrl+F` | Search in the book |
| `Ctrl+D` | Add a bookmark at the current paragraph |
| `Ctrl+B` | Manage bookmarks |
| `Space` | Play/pause |
| `Enter` / `Esc` | Read the current note / continue past the note |
| `Backspace` | Return from the note to the text |
| `PageUp` / `PageDown` | Previous / next paragraph |
| `Left` / `Right` | Previous / next paragraph; inverted with an RTL voice |
| `Home` / `End` | Beginning / end of the book |
| `Alt+Left` / `Alt+Right` | Previous / next chapter; inverted with an RTL voice |
| `T` | Show/hide the chapter index |
| `Esc` | Close the chapter index |
| `+` / `-` | Increase / decrease reading speed |
| `F1` | Show the keyboard shortcuts |

## How to use

1. Open **File > Open book** and select an EPUB, MOBI, AZW3, HTML or Markdown file, drag a supported file onto the window, or use **File > Open books with a double-click...** once to register the supported book formats (EPUB, MOBI/AZW3 and Markdown).
2. Press **Play** to start reading aloud.
3. Click any paragraph on screen to start reading from that point. The app highlights the spoken phrase and scrolls to keep it visible.
4. Use **Previous** and **Next** to move one paragraph at a time.
5. Open the chapter index with the **T** button; drag its edge to resize and press `Esc` to close it.
6. Choose a voice in **Settings > Voice**. The choice is remembered for the current book.
7. Adjust the pause between paragraphs and the text highlight in **Settings > Spoken reading**.
8. Open **Settings > Typography** to change the visual text without interrupting playback.
9. Change the speed with the **+** and **-** buttons in the bottom-right corner.
10. Change the interface language in **Settings > Language** and the theme in **Settings > Theme**.
11. Use **Reading > Search** or `Ctrl+F` to find a passage, and **Reading > Bookmarks** to manage saved positions.
12. Use **Reading > Stop after** to pause automatically after 5 to 60 minutes.
13. Press `F1` at any time to see the complete shortcut list.

For double-click opening, use **File > Open books with a double-click...**. Windows registers Leitor EPUB for the supported book formats (EPUB, MOBI/AZW3 and Markdown) for the current user; if another program remains the default for any of them, confirm **Leitor EPUB** in Windows Settings > Default apps. Existing defaults for HTML and `.txt` files are not changed. HTML files remain readable through **File > Open book**, drag-and-drop and the command line; `.txt` is not a supported format. No administrator rights are required.

Footnotes appear as links in the text. In **Settings > Notes**, choose whether the app reads each note and returns automatically, or stops and waits for `Enter` (read the note) or `Esc` (continue). `Backspace` returns from a note to the text.

More natural voices: Windows includes basic SAPI voices. For built-in neural voices, install Kokoro and/or Piper as described below. [NaturalVoiceSAPIAdapter](https://github.com/gexgd0419/NaturalVoiceSAPIAdapter) can also register modern Windows Natural Voices with the legacy SAPI system used by this app.

## Optional neural voices (Kokoro and Piper)

The app does not download models by itself. Optional neural voices are installed per user, without administrator rights, by `instalar-voz-neural.ps1` into `%LOCALAPPDATA%\LeitorEPUB\vozes` (or `$env:LEITOREPUB_VOZES_DIR`). The script is included in the release zip.

```powershell
.\instalar-voz-neural.ps1                       # Piper (pt and en) + Kokoro: about 700 MB
.\instalar-voz-neural.ps1 kokoro                # only Kokoro: models of about 354 MB
.\instalar-voz-neural.ps1 piper                 # only Piper, with pt and en voices
.\instalar-voz-neural.ps1 piper -Lang pt,en,es,fr,de,it,ja,zh,ko,ru,ar,hi
.\instalar-voz-neural.ps1 piper -Lang todos     # one Piper voice in each of the 12 languages
.\instalar-voz-neural.ps1 piper -Vozes pt_BR-cadu-medium,pt_BR-faber-medium
.\instalar-voz-neural.ps1 remover kokoro        # remove only Kokoro
.\instalar-voz-neural.ps1 remover piper         # remove only Piper
.\instalar-voz-neural.ps1 remover tudo          # remove all neural voices
```

Requirements: Windows 10 or 11, Python 3.10 to 3.13 and an internet connection. Each engine uses its own isolated Python virtual environment (`kokoro-onnx 0.6.1` or `piper-tts 1.9.2`), so no system Python packages are changed. Interrupted downloads are resumed.

- **Piper**: fast, light and available in the 12 app languages (medium quality voices). The Brazilian Portuguese voices (Cadu, Faber, Jeff) are male.
- **Kokoro**: usually more natural, with female and male voices, including **Dora** in pt-BR. It covers 7 languages (pt-BR, en-US, en-GB, es, fr, hi, it, ja) and is heavier: the model is 325 MB, the first sentence takes a few seconds to load and synthesis runs near real time. Its backend does not synthesize Chinese, so Kokoro voices are not offered for `zh`.

When both engines are installed, Kokoro voices appear first in the voice list (Dora is the default for pt-BR) followed by Piper voices; for German, Korean, Russian and Chinese the app automatically picks a Piper voice. Choose any voice in **Settings > Voice** (or the voice button); the choice is saved per book. If a language has no neural voice, or the neural voices are removed, the app falls back to the Windows SAPI voices.

The Python worker scripts live in `Resources/Neural/` and are shipped with the app. Use `$env:LEITOREPUB_VOZES_DIR` or `$env:LEITOREPUB_NEURAL_SCRIPTS` to point to another models or scripts folder.

## Build from source

Prerequisites: Windows and the .NET 10 SDK.

```powershell
git clone https://github.com/K0nz/LeitorEPUB.git
cd LeitorEPUB
dotnet build LeitorEPUB/LeitorEPUB.csproj
dotnet run --project LeitorEPUB/LeitorEPUB.csproj
```

Run the automated tests:

```powershell
dotnet test LeitorEPUB/tests/LeitorEPUB.Tests/LeitorEPUB.Tests.csproj
```

Create a self-contained single-file build:

```powershell
dotnet publish LeitorEPUB/LeitorEPUB.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64
```

The `Resources/Languages`, `Resources/Neural` folders and `instalar-voz-neural.ps1` must stay next to `LeitorEPUB.exe`; the publish command copies them automatically.

## Project structure

```text
LeitorEPUB/
  App.xaml
  MainWindow.xaml
  MainWindow.xaml.cs
  MainWindow.Book.cs
  MainWindow.Playback.cs
  MainWindow.Reading.cs
  MainWindow.GuidedReading.cs
  MainWindow.Typography.cs
  MainWindow.Dialogs.cs
  MainWindow.Localization.cs
  LeitorEPUB.csproj
  Models/
    BookInfo.cs
    TypographySettings.cs
  Services/
    BookOpenException.cs
    BookSession.cs
    EpubService.cs
    MobiBookLoader.cs
    NeuralTtsClient.cs
    NeuralVoices.cs
    PlaybackCoordinator.cs
    SearchService.cs
    SettingsService.cs
    SpeechTextSplitter.cs
    ThemeService.cs
    TtsService.cs
    VoiceInfo.cs
  Helpers/
    AppLog.cs
    AutosaveThrottle.cs
    BookIdentityHelper.cs
    FileAssociationHelper.cs
    FileDropHelper.cs
    FileHelper.cs
    LanguageHelper.cs
    PreferenceHelper.cs
    ShortcutHelper.cs
    SingleInstanceHelper.cs
    SpeechGuideHelper.cs
    TextDirectionHelper.cs
    TypographyHelper.cs
    VoiceHelper.cs
    WindowPlacementHelper.cs
  Resources/Brand/
    leitor.ico
    leitor-mark.png
  Resources/Neural/
    kokoro_worker.py
    piper_worker.py
  Views/
    VoiceSelectionDialog.xaml
    SearchDialog.xaml
    BookmarksDialog.xaml
    TypographyDialog.xaml
  Resources/Languages/
  tests/LeitorEPUB.Tests/
  instalar-voz-neural.ps1
```

## Design notes and limitations

- The reader is text-focused: images, cover art, audio, video and fixed-layout pages are not rendered.
- DRM-protected EPUBs, MOBI and AZW3 files are not supported. MOBI/AZW3 files with DRM show a dedicated message instead of a generic open error; KFX and Topaz files are also rejected as unsupported formats.
- Speech quality and available languages depend on the voices installed in Windows and on the optional neural voices. If Windows rejects a voice, the app shows an error and keeps the previous voice.
- Kokoro 0.6.1 does not synthesize Chinese through its espeak backend; for `zh` (and for `de`, `ko` and `ru`) the available neural voices are Piper's. The first synthesis of each engine loads its model (a few seconds, especially Kokoro) and the perceived speed varies with the CPU.
- The neural voices were validated with automated tests and real synthesis/playback on Windows; the quality of each voice was not evaluated by human listening.
- Right-to-left direction follows the active voice language; the EPUB language is used only when no voice is available. This keeps an Arabic book RTL even with a Portuguese interface.
- Typography changes the on-screen text only. The spoken text, playback position and reading voice are unchanged.
- Progress, bookmarks and per-book voices use the EPUB's ISBN/UUID (or a content fingerprint when there is no usable identifier). Moving or renaming the file keeps the reading record. Two copies with the same identifier are treated as the same book.
- The visual identity uses a warm paper-and-ink palette, a book-and-sound mark, and a generated monogram when an EPUB has no cover image.

## Technologies

- C# / .NET 10
- WPF (Windows Presentation Foundation)
- VersOne.Epub for EPUB parsing
- HtmlAgilityPack for HTML cleanup
- MOBI/AZW3 container and compression parsing adapted in part from [Filee](https://github.com/KnifeLemon/Filee) (MIT); see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)
- System.Speech (SAPI) for text-to-speech
- NAudio for neural voice playback with pause and resume
- Optional Kokoro (`kokoro-onnx`) and Piper (`piper-tts`) Python workers
- Newtonsoft.Json for persistence

## License

MIT License. See [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Author

K0nz
