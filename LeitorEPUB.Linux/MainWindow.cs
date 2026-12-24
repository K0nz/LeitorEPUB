using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;
using LeitorEPUB.Services;
using LeitorEPUB.Views;

namespace LeitorEPUB;

public partial class MainWindow : Window
{
    private readonly BookSession _book = new();
    private EpubService _epub => _book.Current;
    private readonly TtsService _tts = new();
    private readonly PlaybackCoordinator _playback;
    private readonly SettingsService _settings = new();
    private readonly Helpers.LanguageHelper _lang = new();
    private bool _tocOpen;
    private bool _suppressChapterSelection;
    private double _tocWidth = 280;
    private bool _ttsErrorShown;
    private bool _endDialogOpen;
    private bool _voiceMismatchNotified;
    private bool _closing;
    private bool _opened;
    private bool _opening;
    private string? _failedSavedVoice;
    private string _theme = "system";
    private double _currentSpeed = 1.0;
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _autosaveTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer _speedSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly AutosaveThrottle _autosave = new(TimeSpan.FromSeconds(30));
    private static readonly double[] Speeds = { 0.50, 0.75, 1.00, 1.25, 1.50, 1.75, 2.00 };

    private Chapter? _renderedChapter;
    private readonly List<Border> _renderedParagraphs = new();
    private readonly Dictionary<Border, SelectableTextBlock> _paragraphTextBlocks = new();
    private readonly Dictionary<Border, PhraseLayout> _phraseLayouts = new();
    private readonly Dictionary<Border, List<ParagraphLinkRange>> _paragraphLinks = new();
    private int _highlightedIndex = -1;
    private Border? _highlightedPhraseParagraph;
    private readonly List<Bookmark> _bookmarks = new();
    private int _noteReturnIndex = -1;

    // Controles da janela
    private MenuItem MenuFile = null!, MenuOpen = null!, MenuAssociateEpub = null!, MenuCloseEpub = null!,
        MenuDelete = null!, MenuExit = null!, MenuReading = null!, MenuSearch = null!, MenuAddBookmark = null!,
        MenuBookmarks = null!, MenuSleepTimer = null!, MenuSettings = null!, MenuLanguage = null!,
        MenuVoice = null!, MenuTheme = null!, MenuTypography = null!, MenuListening = null!,
        FollowReading = null!, MenuParagraphPause = null!, PauseNone = null!, PauseShort = null!,
        PauseMedium = null!, PauseLong = null!, MenuNotes = null!, NoteModeAuto = null!, NoteModeAsk = null!,
        MenuShortcuts = null!, MenuAbout = null!;
    private readonly Dictionary<string, MenuItem> _sleepItems = new();
    private readonly Dictionary<string, MenuItem> _langItems = new();
    private MenuItem ThemeLight = null!, ThemeDark = null!, ThemeSystem = null!;
    private Border BookHeader = null!, CoverFrame = null!, PlaybackBar = null!, ChapterPanel = null!;
    private TextBlock CoverInitials = null!, BookTitle = null!, BookAuthor = null!, BookProgressText = null!,
        StatusText = null!, SleepTimerText = null!, NoticeText = null!, SpeedLabel = null!,
        SpeedValue = null!, TocTitle = null!, EmptyTagline = null!;
    private Image CoverImage = null!;
    private StackPanel BookProgressPanel = null!, ReadingStack = null!;
    private ProgressBar BookProgressBar = null!;
    private Button TocButton = null!, EmptyOpenButton = null!, PrevButton = null!, PlayButton = null!,
        NextButton = null!, SpeedMinus = null!, SpeedPlus = null!;
    private Grid RootGrid = null!, EmptyState = null!;
    private ScrollViewer ReadingScroll = null!;
    private Border ReadingFrame = null!;
    private ColumnDefinition TocColumn = null!;
    private GridSplitter TocSplitter = null!;
    private ListBox ChapterList = null!;

    private static readonly Dictionary<string, string> LanguageToTtsCode = new()
    {
        ["ar"] = "ar", ["de"] = "de", ["en"] = "en", ["es"] = "es",
        ["fr"] = "fr", ["hi"] = "hi", ["it"] = "it", ["jp"] = "ja",
        ["ko"] = "ko", ["pt"] = "pt", ["ru"] = "ru", ["zh"] = "zh"
    };

    public MainWindow()
    {
        BuildUi();

        _playback = new PlaybackCoordinator(
            _tts,
            () => _epub.HasContent() ? _epub.AllParagraphs : null,
            () => _epub.GlobalIndex,
            SetPosition);
        _playback.StateChanged += UpdatePlayButton;

        _tts.ReadingUpdate += OnReadingUpdate;
        _tts.ReadingEnded += OnReadingEnded;
        _tts.PlaybackFailed += OnPlaybackFailed;
        _tts.NotePromptRequested += OnNotePromptRequested;
        _tts.SpeechProgress += OnSpeechProgress;
        _tts.SegmentProvider = index => _epub.GetSpeechSegments(index);

        AddHandler(KeyDownEvent, Window_PreviewKeyDown, RoutingStrategies.Tunnel);

        _noticeTimer.Tick += (_, _) => HideNotice();
        _autosaveTimer.Tick += (_, _) => SaveCurrentProgress();
        _speedSaveTimer.Tick += (_, _) => FlushPendingSpeedSave();
        _autosaveTimer.Start();

        Closing += (_, _) =>
        {
            _closing = true;
            _noticeTimer.Stop();
            _autosaveTimer.Stop();
            _sleepTimer.Stop();
            FlushPendingSpeedSave();
            _playback.Stop();
            SaveCurrentProgress(force: true);
            SaveTocPreferences();
            SaveWindowPlacement();
            _tts.Cleanup();
        };

        PositionChanged += (_, _) => CaptureNormalBounds();
        SizeChanged += (_, _) => CaptureNormalBounds();

        var savedTheme = _settings.Preferences["theme"]?.ToString();
        _theme = PreferenceHelper.NormalizeTheme(savedTheme);
        if (!string.IsNullOrWhiteSpace(savedTheme) &&
            !string.Equals(savedTheme, _theme, StringComparison.Ordinal))
        {
            _settings.Preferences["theme"] = _theme;
            _settings.SavePreferences();
        }

        ThemeService.ApplyTheme(_theme);

        var savedLanguage = _settings.Preferences["language"]?.ToString();
        var langCode = PreferenceHelper.NormalizeLanguage(savedLanguage);
        if (!string.IsNullOrWhiteSpace(savedLanguage) &&
            !string.Equals(savedLanguage, langCode, StringComparison.Ordinal))
        {
            _settings.Preferences["language"] = langCode;
            _settings.SavePreferences();
        }

        if (!_lang.LoadLanguage(langCode))
        {
            langCode = "pt";
            _lang.LoadLanguage(langCode);
            _settings.Preferences["language"] = langCode;
            _settings.SavePreferences();
        }
        Ui.CurrentLanguage = _lang.CurrentLanguage;

        var ttsLang = LanguageToTtsCode.TryGetValue(langCode, out var code) ? code : "pt";
        _tts.SelectVoiceForLanguage(ttsLang);

        _tocWidth = Math.Clamp(ReadPreferenceDouble("toc_width", 280), 200, 360);
        _tocOpen = ReadPreferenceBool("toc_open", false);
        _tts.StopAtNotes = ReadPreferenceBool("notes_stop", false);
        InitializeGuidedReading();
        LoadTypography();
        RestoreWindowPlacement();

        var savedVoice = _settings.Preferences["voice"]?.ToString();
        if (!string.IsNullOrEmpty(savedVoice) && !_tts.SetVoiceByDescription(savedVoice))
        {
            _failedSavedVoice = savedVoice;
            _settings.Preferences.Remove("voice");
            _settings.SavePreferences();
        }

        Opened += async (_, _) =>
        {
            _opened = true;
            CaptureNormalBounds();
            ThemeService.ApplyTitleBarTheme(this);
            InitSpeed();
            ApplyTypography();
            RefreshAllUI();
            ApplyTocVisibility();
            UpdateControlsState();

            if (!string.IsNullOrEmpty(_failedSavedVoice))
            {
                var failed = _failedSavedVoice;
                _failedSavedVoice = null;
                await MessageDialog.ShowAsync(
                    this,
                    string.Format(_lang.T("dialogs_voice_restore_failed"), failed),
                    _lang.T("error"),
                    error: true);
            }
        };
    }

    // ============================================================
    // M(top-level construction)
    // ============================================================

    private MenuItem MenuItemFor(string header, Action? click = null, KeyGesture? gesture = null,
        bool checkable = false)
    {
        var item = new MenuItem { Header = header };
        if (click != null)
            item.Click += (_, _) => click();
        if (gesture != null)
            item.InputGesture = gesture;
        if (checkable)
            item.ToggleType = MenuItemToggleType.CheckBox;
        return item;
    }

    private static void AddMenu(MenuItem parent, params Control[] children)
    {
        foreach (var child in children)
        {
            if (child is MenuItem mi)
                parent.Items.Add(mi);
            else if (child is Separator sep)
                parent.Items.Add(sep);
        }
    }

    private void BuildUi()
    {
        Title = "Leitor EPUB";
        Width = 1000;
        Height = 700;
        MinWidth = 760;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        DragDrop.SetAllowDrop(this, true);
        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://LeitorEPUB/Assets/leitor.ico"));
            Icon = new WindowIcon(iconStream);
        }
        catch
        {
            // O ícone da janela é cosmético.
        }
        AddHandler(DragDrop.DragOverEvent, Window_DragOver);
        AddHandler(DragDrop.DropEvent, Window_Drop);

        var menu = new Menu();
        BuildMenus(menu);
        DockPanel.SetDock(menu, Dock.Top);

        RootGrid = new Grid();
        RootGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star) { MinWidth = 360 });
        RootGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        TocColumn = new ColumnDefinition(new GridLength(0));
        RootGrid.ColumnDefinitions.Add(TocColumn);

        var readerArea = BuildReaderArea();
        Grid.SetColumn(readerArea, 0);
        RootGrid.Children.Add(readerArea);

        TocSplitter = new GridSplitter
        {
            Width = 5,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ResizeDirection = GridResizeDirection.Columns,
            ShowsPreview = false,
            IsVisible = false
        };
        TocSplitter.Classes.Add("splitter");
        TocSplitter.PointerReleased += (_, _) =>
        {
            CaptureTocWidth();
            SaveTocPreferences();
        };
        Grid.SetColumn(TocSplitter, 1);
        RootGrid.Children.Add(TocSplitter);

        ChapterPanel = BuildTocPanel();
        Grid.SetColumn(ChapterPanel, 2);
        RootGrid.Children.Add(ChapterPanel);

        var dock = new DockPanel();
        dock.Children.Add(menu);
        dock.Children.Add(RootGrid);
        Content = dock;
    }

    private void BuildMenus(Menu menu)
    {
        // Arquivo
        MenuOpen = MenuItemFor("Abrir livro", () => _ = OpenEpubWithDialogAsync(), new KeyGesture(Key.O, KeyModifiers.Control));
        MenuAssociateEpub = MenuItemFor("Abrir livros com duplo clique...", () => _ = AssociateEpubAsync());
        MenuCloseEpub = MenuItemFor("Fechar livro", CloseCurrentBook, new KeyGesture(Key.W, KeyModifiers.Control));
        MenuCloseEpub.IsEnabled = false;
        MenuDelete = MenuItemFor("Apagar Dados", () => _ = DeleteDataAsync());
        MenuExit = MenuItemFor("Sair", Close);
        MenuFile = MenuItemFor("Arquivo");
        AddMenu(MenuFile, MenuOpen, MenuAssociateEpub, new Separator(), MenuCloseEpub, new Separator(), MenuDelete, new Separator(), MenuExit);

        // Leitura
        MenuSearch = MenuItemFor("Buscar...", () => _ = ShowSearchDialogAsync(), new KeyGesture(Key.F, KeyModifiers.Control));
        MenuAddBookmark = MenuItemFor("Adicionar marcador", () => _ = AddBookmarkAsync(), new KeyGesture(Key.D, KeyModifiers.Control));
        MenuBookmarks = MenuItemFor("Marcadores...", () => _ = ShowBookmarksDialogAsync(), new KeyGesture(Key.B, KeyModifiers.Control));
        MenuSleepTimer = MenuItemFor("Parar depois de");
        foreach (var minutes in new[] { 0, 5, 10, 15, 30, 45, 60 })
        {
            var value = minutes;
            var item = MenuItemFor(minutes == 0 ? "Desligado" : minutes + " min", () => SetSleepTimer(value), checkable: true);
            item.StaysOpenOnClick = true;
            _sleepItems[minutes.ToString()] = item;
            if (minutes == 0)
                AddMenu(MenuSleepTimer, item, new Separator());
            else
                AddMenu(MenuSleepTimer, item);
        }
        MenuReading = MenuItemFor("Leitura");
        AddMenu(MenuReading, MenuSearch, new Separator(), MenuAddBookmark, MenuBookmarks, new Separator(), MenuSleepTimer);

        // Configurações
        MenuLanguage = MenuItemFor("Idioma");
        foreach (var (code, label) in new[]
                 {
                     ("pt", "Português"), ("en", "English"), ("es", "Español"), ("fr", "Français"),
                     ("de", "Deutsch"), ("it", "Italiano"), ("ar", "العربية"), ("hi", "हिन्दी"),
                     ("zh", "中文"), ("jp", "日本語"), ("ko", "한국어"), ("ru", "Русский")
                 })
        {
            var value = code;
            var item = MenuItemFor(label, () => ChangeLanguage(value), checkable: true);
            _langItems[code] = item;
            AddMenu(MenuLanguage, item);
        }

        MenuVoice = MenuItemFor("Voz", () => _ = ShowVoiceDialogAsync());
        ThemeLight = MenuItemFor("Claro", () => ChangeTheme("light"), checkable: true);
        ThemeDark = MenuItemFor("Escuro", () => ChangeTheme("dark"), checkable: true);
        ThemeSystem = MenuItemFor("Sistema", () => ChangeTheme("system"), checkable: true);
        MenuTheme = MenuItemFor("Tema");
        AddMenu(MenuTheme, ThemeLight, ThemeDark, ThemeSystem);
        MenuTypography = MenuItemFor("Tipografia", () => _ = ShowTypographyDialogAsync());

        FollowReading = MenuItemFor("Acompanhar o texto falado", () => ToggleFollowReading(), checkable: true);
        FollowReading.StaysOpenOnClick = true;
        PauseNone = MenuItemFor("Sem pausa", () => SetParagraphPause(0), checkable: true);
        PauseShort = MenuItemFor("Curta (0,4 s)", () => SetParagraphPause(400), checkable: true);
        PauseMedium = MenuItemFor("Média (0,8 s)", () => SetParagraphPause(800), checkable: true);
        PauseLong = MenuItemFor("Longa (1,5 s)", () => SetParagraphPause(1500), checkable: true);
        foreach (var pause in new[] { PauseNone, PauseShort, PauseMedium, PauseLong })
            pause.StaysOpenOnClick = true;
        MenuParagraphPause = MenuItemFor("Pausa entre parágrafos");
        AddMenu(MenuParagraphPause, PauseNone, PauseShort, PauseMedium, PauseLong);
        MenuListening = MenuItemFor("Leitura em voz");
        AddMenu(MenuListening, FollowReading, new Separator(), MenuParagraphPause);

        NoteModeAuto = MenuItemFor("Ler a nota e voltar sozinho", () => SetNoteMode(false), checkable: true);
        NoteModeAsk = MenuItemFor("Parar na nota e esperar comando", () => SetNoteMode(true), checkable: true);
        NoteModeAuto.StaysOpenOnClick = true;
        NoteModeAsk.StaysOpenOnClick = true;
        MenuNotes = MenuItemFor("Notas");
        AddMenu(MenuNotes, NoteModeAuto, NoteModeAsk);

        MenuSettings = MenuItemFor("Configuracoes");
        AddMenu(MenuSettings, MenuLanguage, MenuVoice, MenuTheme, MenuTypography, MenuListening, MenuNotes);

        // Ajuda
        MenuShortcuts = MenuItemFor("Atalhos de teclado", () => _ = ShowShortcutsHelpAsync(), new KeyGesture(Key.F1));
        MenuAbout = MenuItemFor("Sobre", () => _ = ShowAboutAsync());

        menu.Items.Add(MenuFile);
        menu.Items.Add(MenuReading);
        menu.Items.Add(MenuSettings);
        menu.Items.Add(MenuShortcuts);
        menu.Items.Add(MenuAbout);
    }

    private Control BuildReaderArea()
    {
        var area = new Grid();
        area.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        area.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        area.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        // Cabeçalho do livro
        BookHeader = new Border
        {
            Padding = new Thickness(12, 9),
            IsVisible = false,
            Child = BuildBookHeaderContent()
        };
        BookHeader.Classes.Add("header");
        Grid.SetRow(BookHeader, 0);
        area.Children.Add(BookHeader);

        // Área de leitura + estado vazio
        var contentGrid = new Grid();
        ReadingFrame = new Border
        {
            Margin = new Thickness(15, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Stretch,
            MaxWidth = 648,
            CornerRadius = new CornerRadius(4),
            Child = BuildReadingScroll()
        };
        ReadingFrame.Classes.Add("textbg");
        contentGrid.Children.Add(ReadingFrame);

        EmptyState = new Grid();
        EmptyState.Classes.Add("emptybg");
        EmptyState.Children.Add(BuildEmptyStateContent());
        contentGrid.Children.Add(EmptyState);

        Grid.SetRow(contentGrid, 1);
        area.Children.Add(contentGrid);

        PlaybackBar = new Border
        {
            Padding = new Thickness(12, 8),
            IsVisible = false,
            Child = BuildPlaybackBarContent()
        };
        PlaybackBar.Classes.Add("playbar");
        Grid.SetRow(PlaybackBar, 2);
        area.Children.Add(PlaybackBar);

        return area;
    }

    private Control BuildBookHeaderContent()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto) { Width = new GridLength(46) });
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

        CoverInitials = new TextBlock
        {
            Text = "",
            FontSize = 19,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        CoverImage = new Image { Stretch = Stretch.UniformToFill };
        var coverGrid = new Grid();
        coverGrid.Children.Add(CoverInitials);
        coverGrid.Children.Add(CoverImage);
        CoverFrame = new Border
        {
            Width = 46,
            Height = 62,
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            IsVisible = false,
            Child = coverGrid
        };
        CoverFrame.Classes.Add("bordered");
        Grid.SetColumn(CoverFrame, 0);
        grid.Children.Add(CoverFrame);

        BookTitle = new TextBlock
        {
            Text = "Nenhum livro aberto",
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        BookAuthor = new TextBlock
        {
            Text = "",
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsVisible = false
        };
        BookAuthor.Classes.Add("muted");
        BookProgressBar = new ProgressBar { Width = 92, Height = 4, Minimum = 0, Maximum = 100, Value = 0 };
        BookProgressBar.Classes.Add("bookprogress");
        BookProgressText = new TextBlock { Text = "0%", FontSize = 11, Margin = new Thickness(8, 0, 0, 0) };
        BookProgressText.Classes.Add("muted");
        BookProgressPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 5, 0, 0),
            IsVisible = false
        };
        BookProgressPanel.Children.Add(BookProgressBar);
        BookProgressPanel.Children.Add(BookProgressText);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(BookTitle);
        titles.Children.Add(BookAuthor);
        titles.Children.Add(BookProgressPanel);
        Grid.SetColumn(titles, 1);
        grid.Children.Add(titles);

        TocButton = Ui.Button("☰", () => SetTocOpen(!_tocOpen, persist: true), "control", width: 32, height: 32);
        TocButton.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(TocButton, 2);
        grid.Children.Add(TocButton);
        return grid;
    }

    private Control BuildReadingScroll()
    {
        ReadingStack = new StackPanel
        {
            Margin = new Thickness(24, 16, 24, 24),
            Orientation = Orientation.Vertical
        };
        ReadingScroll = new ScrollViewer
        {
            Content = ReadingStack,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        return ReadingScroll;
    }

    private Control BuildEmptyStateContent()
    {
        var panel = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 440,
            Margin = new Thickness(30, 20),
            Spacing = 0
        };

        try
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(new Uri("avares://LeitorEPUB/Assets/leitor-mark.png"));
            var logo = new Image
            {
                Source = new Bitmap(stream),
                Width = 104,
                Height = 104,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            panel.Children.Add(logo);
        }
        catch
        {
            // Sem o recurso de marca, a tela inicial continua funcional.
        }

        var appTitle = new TextBlock
        {
            Text = "Leitor EPUB",
            FontFamily = new FontFamily("Georgia, Cambria"),
            FontSize = 32,
            FontWeight = FontWeight.SemiBold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 14, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        EmptyTagline = new TextBlock
        {
            Text = "Seus livros, em voz alta.",
            FontSize = 15,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 20),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        EmptyTagline.Classes.Add("muted");
        EmptyOpenButton = Ui.Button("Abrir livro", () => _ = OpenEpubWithDialogAsync(), "control",
            minWidth: 180, height: 42);
        EmptyOpenButton.HorizontalAlignment = HorizontalAlignment.Center;
        EmptyOpenButton.FontSize = 14;
        panel.Children.Add(appTitle);
        panel.Children.Add(EmptyTagline);
        panel.Children.Add(EmptyOpenButton);
        return panel;
    }

    private Control BuildPlaybackBarContent()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

        StatusText = new TextBlock
        {
            Text = "Pronto",
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        SleepTimerText = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
            IsVisible = false
        };
        SleepTimerText.Classes.Add("focus");
        NoticeText = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
            IsVisible = false
        };

        PrevButton = Ui.Button("Anterior", () => _playback.MoveTo(Math.Clamp(_epub.GlobalIndex - 1, 0, Math.Max(0, _epub.GetTotalParagraphs() - 1))),
            "control", height: 38, minWidth: 50, fontSize: 13);
        PlayButton = Ui.Button("Play", TogglePlayPause, "control", width: 90, height: 38, fontSize: 13);
        PlayButton.Margin = new Thickness(8, 0);
        NextButton = Ui.Button("Próximo", () => _playback.MoveTo(Math.Clamp(_epub.GlobalIndex + 1, 0, Math.Max(0, _epub.GetTotalParagraphs() - 1))),
            "control", height: 38, minWidth: 50, fontSize: 13);
        var nav = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        nav.Children.Add(PrevButton);
        nav.Children.Add(PlayButton);
        nav.Children.Add(NextButton);

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(StatusText);
        left.Children.Add(SleepTimerText);
        left.Children.Add(NoticeText);
        left.Children.Add(nav);
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        SpeedLabel = Ui.Text("Velocidade:", 13);
        SpeedLabel.Margin = new Thickness(0, 0, 6, 0);
        SpeedMinus = Ui.Button("-", () => SpeedMinusStep(), "control", width: 26, height: 26, fontSize: 14);
        SpeedMinus.FontWeight = FontWeight.Bold;
        SpeedMinus.Padding = new Thickness(0);
        SpeedValue = new TextBlock
        {
            Text = "1.00x",
            FontSize = 14,
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(6, 0),
            MinWidth = 40,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        SpeedPlus = Ui.Button("+", () => SpeedPlusStep(), "control", width: 26, height: 26, fontSize: 14);
        SpeedPlus.FontWeight = FontWeight.Bold;
        SpeedPlus.Padding = new Thickness(0);
        var speedPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(30, 0, 10, 0)
        };
        speedPanel.Children.Add(SpeedLabel);
        speedPanel.Children.Add(SpeedMinus);
        speedPanel.Children.Add(SpeedValue);
        speedPanel.Children.Add(SpeedPlus);
        Grid.SetColumn(speedPanel, 1);
        grid.Children.Add(speedPanel);
        return grid;
    }

    private Border BuildTocPanel()
    {
        TocTitle = new TextBlock
        {
            Text = "Índice",
            FontSize = 15,
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(0, 0, 0, 8)
        };
        var separator = new Border
        {
            Height = 1,
            Margin = new Thickness(0, 0, 0, 10)
        };
        separator.Bind(Border.BackgroundProperty, new DynamicResourceExtension("BorderBrush"));
        ChapterList = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        ChapterList.SelectionChanged += ChapterList_SelectionChanged;
        ChapterList.AddHandler(InputElement.PointerPressedEvent, ChapterList_PointerPressed, RoutingStrategies.Tunnel);

        var grid = new Grid { Margin = new Thickness(12, 10) };
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        grid.Children.Add(TocTitle);
        Grid.SetRow(separator, 1);
        grid.Children.Add(separator);
        Grid.SetRow(ChapterList, 2);
        grid.Children.Add(ChapterList);

        var panel = new Border
        {
            MinWidth = 200,
            MaxWidth = 360,
            IsVisible = false,
            Child = grid
        };
        panel.Classes.Add("chapterpanel");
        return panel;
    }

    // ============================================================
    // EVENTOS DO TTS
    // ============================================================

    private void OnReadingUpdate(int index) => SetPosition(index);

    private async void OnReadingEnded()
    {
        UpdatePlayButton();
        ClearPhraseHighlight();
        StopSleepTimer();

        if (_closing || !_opened || _endDialogOpen)
            return;

        _endDialogOpen = true;
        try
        {
            await MessageDialog.ShowAsync(this, _lang.T("end_of_book"), _lang.T("end_title"));
        }
        finally
        {
            _endDialogOpen = false;
        }
    }

    private async void OnPlaybackFailed(string message)
    {
        UpdatePlayButton();
        ClearPhraseHighlight();
        StopSleepTimer();

        if (_closing || !_opened || _ttsErrorShown)
            return;

        _ttsErrorShown = true;
        await MessageDialog.ShowAsync(this, message, _lang.T("error"), error: true);
    }

    private void OnNotePromptRequested(NotePromptEventArgs e)
    {
        if (_closing || !_opened)
            return;

        _noticeTimer.Stop();
        NoticeText.Text = _lang.T("note_prompt");
        NoticeText.IsVisible = true;
        UpdatePlayButton();
    }

    private void ResolveNotePrompt(bool readNote)
    {
        if (!_tts.IsAwaitingNote)
            return;

        _tts.ResolveNotePrompt(readNote);
        HideNotice();
        UpdatePlayButton();
    }

    // ============================================================
    // ATALHOS DE TECLADO
    // ============================================================

    private void Window_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var key = e.Key;
        var modifiers = e.KeyModifiers;

        if (_tts.IsAwaitingNote)
        {
            if (key == Key.Enter)
            {
                ResolveNotePrompt(true);
                e.Handled = true;
                return;
            }

            if (key == Key.Escape)
            {
                ResolveNotePrompt(false);
                e.Handled = true;
                return;
            }
        }

        if (key == Key.Back && _noteReturnIndex >= 0 && _epub.HasContent())
        {
            var target = Math.Clamp(_noteReturnIndex, 0, Math.Max(0, _epub.GetTotalParagraphs() - 1));
            _noteReturnIndex = -1;
            _playback.MoveTo(target);
            ShowNotice(_lang.T("note_back"));
            e.Handled = true;
            return;
        }

        if (key == Key.Escape && _tocOpen)
        {
            SetTocOpen(false, persist: true);
            e.Handled = true;
            return;
        }

        var command = ShortcutHelper.Resolve(key, modifiers, GetShortcutFocus(), ReadingIsRightToLeft);
        if (command == ShortcutHelper.ShortcutCommand.None)
            return;

        e.Handled = true;

        switch (command)
        {
            case ShortcutHelper.ShortcutCommand.OpenBook:
                _ = OpenEpubWithDialogAsync();
                break;
            case ShortcutHelper.ShortcutCommand.CloseBook:
                CloseCurrentBook();
                break;
            case ShortcutHelper.ShortcutCommand.Search:
                _ = ShowSearchDialogAsync();
                break;
            case ShortcutHelper.ShortcutCommand.AddBookmark:
                _ = AddBookmarkAsync();
                break;
            case ShortcutHelper.ShortcutCommand.ShowBookmarks:
                _ = ShowBookmarksDialogAsync();
                break;
            case ShortcutHelper.ShortcutCommand.PlayPause:
                TogglePlayPause();
                break;
            case ShortcutHelper.ShortcutCommand.PreviousParagraph:
                MoveParagraph(-1);
                break;
            case ShortcutHelper.ShortcutCommand.NextParagraph:
                MoveParagraph(1);
                break;
            case ShortcutHelper.ShortcutCommand.FirstParagraph:
                if (_epub.HasContent()) _playback.MoveTo(0);
                break;
            case ShortcutHelper.ShortcutCommand.LastParagraph:
                if (_epub.HasContent()) _playback.MoveTo(_epub.GetTotalParagraphs() - 1);
                break;
            case ShortcutHelper.ShortcutCommand.PreviousChapter:
                MoveChapter(-1);
                break;
            case ShortcutHelper.ShortcutCommand.NextChapter:
                MoveChapter(1);
                break;
            case ShortcutHelper.ShortcutCommand.ToggleToc:
                if (_epub.HasContent()) SetTocOpen(!_tocOpen, persist: true);
                break;
            case ShortcutHelper.ShortcutCommand.SpeedDown:
                if (_epub.HasContent()) SpeedMinusStep();
                break;
            case ShortcutHelper.ShortcutCommand.SpeedUp:
                if (_epub.HasContent()) SpeedPlusStep();
                break;
            case ShortcutHelper.ShortcutCommand.Help:
                _ = ShowShortcutsHelpAsync();
                break;
        }
    }

    private ShortcutHelper.FocusKind GetShortcutFocus()
    {
        var focused = FocusManager?.GetFocusedElement();
        return focused switch
        {
            TextBox textBox when !textBox.IsReadOnly => ShortcutHelper.FocusKind.EditableText,
            ListBox or ListBoxItem => ShortcutHelper.FocusKind.List,
            MenuItem => ShortcutHelper.FocusKind.Menu,
            Button or ToggleButton or RepeatButton => ShortcutHelper.FocusKind.Button,
            _ => ShortcutHelper.FocusKind.Normal
        };
    }

    private async Task ShowAboutAsync()
    {
        await MessageDialog.ShowAsync(this, _lang.T("messages_about_text"), _lang.T("menu_about"));
    }
}
