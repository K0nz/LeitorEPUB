# Leitor EPUB

A free and open source EPUB reader for Windows with text-to-speech using the voices installed in Windows.

## Features

- Opens EPUB 2 and EPUB 3 books and extracts chapters, paragraphs and the table of contents.
- Reads the book aloud with Windows SAPI voices, with play/pause and speed control.
- Search inside the book (`Ctrl+F`), with case- and accent-insensitive matching.
- Per-book bookmarks (`Ctrl+D` to add, `Ctrl+B` to manage), saved automatically.
- Remembers the reading position and speed for each book; progress is also saved periodically.
- 12 interface languages: Portuguese, English, Spanish, French, German, Italian, Arabic, Hindi, Chinese, Japanese, Korean and Russian.
- Right-to-left layout for Arabic: the interface mirrors and Arabic book text is aligned RTL. With an RTL voice, the horizontal arrows follow the reading direction.
- Light, dark and system themes.
- Resizable, closable chapter index; window size and position are remembered.
- Opens `.epub` files by drag-and-drop or Windows "Open with".
- Keyboard shortcuts with an F1 help window, visible focus states and accessible button names.
- Voice selection with clear feedback when Windows refuses a voice; the previous voice is kept instead of silently switching.
- No account, telemetry or server component.

> There is intentionally no library/bookshelf: the app is a focused single-book reader. Use **File > Open EPUB** to open a book and **File > Close EPUB** to close it without exiting.

## Download

Download the latest self-contained build from the [Releases page](https://github.com/K0nz/LeitorEPUB/releases).

Requirements:

- Windows 10 or 11 (64-bit)
- At least one Windows TTS voice (included by default)

The release zip is self-contained: you do **not** need to install the .NET runtime.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl+O` | Open EPUB |
| `Ctrl+W` | Close the current EPUB |
| `Ctrl+F` | Search in the book |
| `Ctrl+D` | Add a bookmark at the current paragraph |
| `Ctrl+B` | Manage bookmarks |
| `Space` | Play/pause |
| `PageUp` / `PageDown` | Previous / next paragraph |
| `Left` / `Right` | Previous / next paragraph; inverted with an RTL voice |
| `Home` / `End` | Beginning / end of the book |
| `Alt+Left` / `Alt+Right` | Previous / next chapter; inverted with an RTL voice |
| `T` | Show/hide the chapter index |
| `Esc` | Close the chapter index |
| `+` / `-` | Increase / decrease reading speed |
| `F1` | Show the keyboard shortcuts |

## How to use

1. Open **File > Open EPUB** and select an `.epub` file, or drag an `.epub` onto the window.
2. Press **Play** to start reading aloud.
3. Use **Previous** and **Next** to move one paragraph at a time.
4. Open the chapter index with the **T** button; drag its edge to resize and press `Esc` to close it.
5. Choose a voice in **Settings > Voice**.
6. Change the speed with the **+** and **-** buttons in the bottom-right corner.
7. Change the interface language in **Settings > Language** and the theme in **Settings > Theme**.
8. Use **Reading > Search** or `Ctrl+F` to find a passage, and **Reading > Bookmarks** to manage saved positions.
9. Press `F1` at any time to see the complete shortcut list.

More natural voices: Windows includes basic SAPI voices. [NaturalVoiceSAPIAdapter](https://github.com/gexgd0419/NaturalVoiceSAPIAdapter) can register modern Windows Natural Voices with the legacy SAPI system used by this app.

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

The `Resources/Languages` folder must stay next to `LeitorEPUB.exe`; the publish command copies it automatically.

## Project structure

```text
LeitorEPUB/
  App.xaml
  MainWindow.xaml
  MainWindow.xaml.cs
  MainWindow.Book.cs
  MainWindow.Playback.cs
  MainWindow.Reading.cs
  MainWindow.Dialogs.cs
  MainWindow.Localization.cs
  LeitorEPUB.csproj
  Models/
  Services/
    BookSession.cs
    EpubService.cs
    PlaybackCoordinator.cs
    SearchService.cs
    SettingsService.cs
    ThemeService.cs
    TtsService.cs
  Helpers/
    AppLog.cs
    AutosaveThrottle.cs
    FileDropHelper.cs
    FileHelper.cs
    LanguageHelper.cs
    PreferenceHelper.cs
    ShortcutHelper.cs
    TextDirectionHelper.cs
    VoiceHelper.cs
    WindowPlacementHelper.cs
  Views/
    VoiceSelectionDialog.xaml
    SearchDialog.xaml
    BookmarksDialog.xaml
  Resources/Languages/
  tests/LeitorEPUB.Tests/
```

## Design notes and limitations

- The reader is text-focused: images, cover art, audio, video and fixed-layout pages are not rendered.
- DRM-protected EPUBs are not supported.
- Speech quality and available languages depend on the voices installed in Windows. If Windows rejects a voice, the app shows an error and keeps the previous voice.
- Right-to-left direction follows the active voice language; the EPUB language is used only when no voice is available. This keeps an Arabic book RTL even with a Portuguese interface.
- Progress and bookmarks are keyed by the EPUB file path. Moving or renaming the file starts a new reading record.

## Technologies

- C# / .NET 10
- WPF (Windows Presentation Foundation)
- VersOne.Epub for EPUB parsing
- HtmlAgilityPack for HTML cleanup
- System.Speech (SAPI) for text-to-speech
- Newtonsoft.Json for persistence

## License

MIT License. See [LICENSE](LICENSE).

## Author

K0nz
