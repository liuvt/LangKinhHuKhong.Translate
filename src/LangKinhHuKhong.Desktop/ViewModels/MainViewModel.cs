using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using LangKinhHuKhong.Desktop.Engine.AiClient;
using LangKinhHuKhong.Desktop.Engine.Memory;
using LangKinhHuKhong.Desktop.Engine.Models;
using LangKinhHuKhong.Desktop.Engine.Pipeline;
using LangKinhHuKhong.Desktop.Engine.PostProcessing;
using LangKinhHuKhong.Desktop.Engine.Preprocessing;

namespace LangKinhHuKhong.Desktop.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly string _workspaceRoot;
    private readonly string _configPath;
    private CancellationTokenSource? _cts;

    private string _dnaFilePath = string.Empty;
    private string _characterRegistryFilePath = string.Empty;
    private string _storylineFilePath = string.Empty;
    private string _outputDirectory = string.Empty;
    private string _novelOutputName = $"Truyen_Viet_{DateTime.Now:yyyyMMdd_HHmm}";
    private SeriesProfile _selectedSeries = SeriesProfile.Generic;
    private TranslationMode _selectedMode = TranslationMode.DichTruyenChu;
    private int _chaptersPerRequest = 5;
    private int _maxCharsPerChunk = 5500;
    private int _startChapterFilter;
    private int _endChapterFilter;
    private string _targetChaptersInput = string.Empty;
    private bool _mergeIntoSingleNovelFile = true;
    private bool _skipTranslatedChapters = true;
    private bool _useLightweightTagMode = true;
    private bool _useCompactDnaKernel = true;
    private bool _autoCascadeSiblingModelsOnSameKey = true;
    private bool _enableLivingMemory = true;
    private bool _enableWebSearch;
    private bool _isDryRunMode;
    private bool _isBusy;
    private double _progressPercent;
    private string _statusText = "Sẵn sàng. Kéo file truyện tiếng Trung (.txt / .md) vào để xem trạng thái chương, Sổ Nhân Vật & Mạch Truyện.";

    // Ô khóa tay nhân vật & xưng hô trước khi dịch
    private string _manualCnInput = string.Empty;
    private string _manualViInput = string.Empty;
    private string _manualPronounNoteInput = string.Empty;

    // Thống kê Dashboard
    private string _chaptersProcessedMetric = "0 chương";
    private string _highlightQuotesMetric = "0 câu đắt";
    private string _charactersCountMetric = "0 nhân vật";
    private string _activeModelMetric = "Pool sẵn sàng";
    private string _qaStatusMetric = "Chưa chạy";
    private string _qaStatusColorHex = "#64748B";

    // Quản lý chương & Kiểm mạch
    private string _chapterWorkspaceSummary = "Chưa nạp file chương nào.";
    private ChapterFilterKind _selectedChapterFilter = ChapterFilterKind.TatCa;
    private string _chapterSearchQuery = string.Empty;
    private ChapterWorkspaceRow? _selectedWorkspaceChapter;

    // Kết quả hiển thị
    private string _finalNovelPreview = string.Empty;
    private string _lastOutputNovelPath = string.Empty;
    private string _highlightSearchQuery = string.Empty;
    private bool _onlyHighScoreQuotes;
    private QueuedFileItem? _selectedQueueFile;
    private ProviderSlotViewModel? _selectedProviderSlot;
    private int _activeResultTabIndex;
    private int _liveChapterCounter;

    private readonly List<HighlightQuoteRow> _allHighlightQuotes = [];
    private readonly List<TranslatedChapter> _liveAccumulatedChapters = [];
    private readonly List<ChapterWorkspaceRow> _allWorkspaceChapters = [];
    private readonly Dictionary<string, ChapterWorkspaceRow> _workspaceRowByHash = new(StringComparer.Ordinal);
    private List<SourceChapter> _cachedParsedSourceChapters = [];

    public ObservableCollection<QueuedFileItem> FileQueue { get; } = [];
    public ObservableCollection<ChapterWorkspaceRow> FilteredWorkspaceChapters { get; } = [];
    public ObservableCollection<CharacterRegistryRow> CharacterRegistryRows { get; } = [];
    public ObservableCollection<ChapterStorylineEntry> StorylineEntries { get; } = [];
    public ObservableCollection<ProviderSlotViewModel> ProviderSlots { get; } = [];
    public ObservableCollection<KeyRuntimeStatusSnapshot> AccountHealthStatuses { get; } = [];
    public ObservableCollection<HighlightQuoteRow> FilteredHighlightQuotes { get; } = [];
    public ObservableCollection<QaIssueRow> QaIssues { get; } = [];
    public ObservableCollection<DetectedEntity> DetectedEntities { get; } = [];
    public ObservableCollection<string> LiveLogs { get; } = [];

    public IReadOnlyList<SeriesProfile> AvailableSeries { get; } = Enum.GetValues<SeriesProfile>();
    public IReadOnlyList<TranslationMode> AvailableModes { get; } = Enum.GetValues<TranslationMode>();
    public IReadOnlyList<ChapterFilterKind> AvailableChapterFilters { get; } = Enum.GetValues<ChapterFilterKind>();
    public IReadOnlyList<int> AvailableChaptersPerRequest { get; } = [1, 2, 3, 4, 5, 6, 8];

    public string DnaFilePath
    {
        get => _dnaFilePath;
        set => SetProperty(ref _dnaFilePath, value);
    }

    public string CharacterRegistryFilePath
    {
        get => _characterRegistryFilePath;
        set
        {
            if (SetProperty(ref _characterRegistryFilePath, value))
                ReloadCharacterAndStorylineStores();
        }
    }

    public string StorylineFilePath
    {
        get => _storylineFilePath;
        set
        {
            if (SetProperty(ref _storylineFilePath, value))
                ReloadCharacterAndStorylineStores();
        }
    }

    public string OutputDirectory
    {
        get => _outputDirectory;
        set => SetProperty(ref _outputDirectory, value);
    }

    public string NovelOutputName
    {
        get => _novelOutputName;
        set => SetProperty(ref _novelOutputName, value);
    }

    public SeriesProfile SelectedSeries
    {
        get => _selectedSeries;
        set
        {
            if (SetProperty(ref _selectedSeries, value) && FileQueue.Count > 0 && !IsBusy)
            {
                _ = RefreshChapterWorkspaceAsync();
            }
        }
    }

    public TranslationMode SelectedMode
    {
        get => _selectedMode;
        set => SetProperty(ref _selectedMode, value);
    }

    public int ChaptersPerRequest
    {
        get => _chaptersPerRequest;
        set => SetProperty(ref _chaptersPerRequest, Math.Clamp(value, 1, 8));
    }

    public int MaxCharsPerChunk
    {
        get => _maxCharsPerChunk;
        set => SetProperty(ref _maxCharsPerChunk, Math.Clamp(value, 1000, 12000));
    }

    public int StartChapterFilter
    {
        get => _startChapterFilter;
        set => SetProperty(ref _startChapterFilter, Math.Max(0, value));
    }

    public int EndChapterFilter
    {
        get => _endChapterFilter;
        set => SetProperty(ref _endChapterFilter, Math.Max(0, value));
    }

    public string TargetChaptersInput
    {
        get => _targetChaptersInput;
        set => SetProperty(ref _targetChaptersInput, value ?? string.Empty);
    }

    public bool MergeIntoSingleNovelFile
    {
        get => _mergeIntoSingleNovelFile;
        set => SetProperty(ref _mergeIntoSingleNovelFile, value);
    }

    public bool SkipTranslatedChapters
    {
        get => _skipTranslatedChapters;
        set => SetProperty(ref _skipTranslatedChapters, value);
    }

    public bool UseLightweightTagMode
    {
        get => _useLightweightTagMode;
        set => SetProperty(ref _useLightweightTagMode, value);
    }

    public bool UseCompactDnaKernel
    {
        get => _useCompactDnaKernel;
        set => SetProperty(ref _useCompactDnaKernel, value);
    }

    public bool AutoCascadeSiblingModelsOnSameKey
    {
        get => _autoCascadeSiblingModelsOnSameKey;
        set => SetProperty(ref _autoCascadeSiblingModelsOnSameKey, value);
    }

    public bool EnableLivingMemory
    {
        get => _enableLivingMemory;
        set => SetProperty(ref _enableLivingMemory, value);
    }

    public bool EnableWebSearch
    {
        get => _enableWebSearch;
        set => SetProperty(ref _enableWebSearch, value);
    }

    public bool IsDryRunMode
    {
        get => _isDryRunMode;
        set => SetProperty(ref _isDryRunMode, value);
    }

    public string ManualCnInput
    {
        get => _manualCnInput;
        set => SetProperty(ref _manualCnInput, value);
    }

    public string ManualViInput
    {
        get => _manualViInput;
        set => SetProperty(ref _manualViInput, value);
    }

    public string ManualPronounNoteInput
    {
        get => _manualPronounNoteInput;
        set => SetProperty(ref _manualPronounNoteInput, value);
    }

    public string ChapterWorkspaceSummary
    {
        get => _chapterWorkspaceSummary;
        private set => SetProperty(ref _chapterWorkspaceSummary, value);
    }

    public ChapterFilterKind SelectedChapterFilter
    {
        get => _selectedChapterFilter;
        set
        {
            if (SetProperty(ref _selectedChapterFilter, value))
                ApplyWorkspaceChapterFilter();
        }
    }

    public string ChapterSearchQuery
    {
        get => _chapterSearchQuery;
        set
        {
            if (SetProperty(ref _chapterSearchQuery, value))
                ApplyWorkspaceChapterFilter();
        }
    }

    public ChapterWorkspaceRow? SelectedWorkspaceChapter
    {
        get => _selectedWorkspaceChapter;
        set => SetProperty(ref _selectedWorkspaceChapter, value);
    }

    public string PoolSummaryBadge
    {
        get
        {
            var active = ProviderSlots.Where(s => s.Enabled && (s.ParsedKeyCount > 0 || s.Provider == AiProviderKind.CustomColabOrLocal)).ToList();
            int totalKeys = active.Sum(s => Math.Max(s.ParsedKeyCount, s.Provider == AiProviderKind.CustomColabOrLocal ? 1 : 0));
            return active.Count == 0
                ? "Chưa có Key nào trong Pool"
                : $"{active.Count} nguồn AI • Tổng {totalKeys} Tài khoản (Round-Robin)";
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsNotBusy));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsNotBusy => !IsBusy;

    public double ProgressPercent
    {
        get => _progressPercent;
        private set => SetProperty(ref _progressPercent, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string ChaptersProcessedMetric
    {
        get => _chaptersProcessedMetric;
        private set => SetProperty(ref _chaptersProcessedMetric, value);
    }

    public string HighlightQuotesMetric
    {
        get => _highlightQuotesMetric;
        private set => SetProperty(ref _highlightQuotesMetric, value);
    }

    public string CharactersCountMetric
    {
        get => _charactersCountMetric;
        private set => SetProperty(ref _charactersCountMetric, value);
    }

    public string ActiveModelMetric
    {
        get => _activeModelMetric;
        private set => SetProperty(ref _activeModelMetric, value);
    }

    public string QaStatusMetric
    {
        get => _qaStatusMetric;
        private set => SetProperty(ref _qaStatusMetric, value);
    }

    public string QaStatusColorHex
    {
        get => _qaStatusColorHex;
        private set => SetProperty(ref _qaStatusColorHex, value);
    }

    public string FinalNovelPreview
    {
        get => _finalNovelPreview;
        private set => SetProperty(ref _finalNovelPreview, value);
    }

    public string HighlightSearchQuery
    {
        get => _highlightSearchQuery;
        set
        {
            if (SetProperty(ref _highlightSearchQuery, value))
                RefreshHighlightFilter();
        }
    }

    public bool OnlyHighScoreQuotes
    {
        get => _onlyHighScoreQuotes;
        set
        {
            if (SetProperty(ref _onlyHighScoreQuotes, value))
                RefreshHighlightFilter();
        }
    }

    public QueuedFileItem? SelectedQueueFile
    {
        get => _selectedQueueFile;
        set => SetProperty(ref _selectedQueueFile, value);
    }

    public ProviderSlotViewModel? SelectedProviderSlot
    {
        get => _selectedProviderSlot;
        set => SetProperty(ref _selectedProviderSlot, value);
    }

    public int ActiveResultTabIndex
    {
        get => _activeResultTabIndex;
        set => SetProperty(ref _activeResultTabIndex, value);
    }

    public RelayCommand LoadSampleCommand { get; }
    public RelayCommand RemoveSelectedFileCommand { get; }
    public RelayCommand MoveFileUpCommand { get; }
    public RelayCommand MoveFileDownCommand { get; }
    public RelayCommand ClearQueueCommand { get; }
    public RelayCommand OpenPoolTabCommand { get; }
    public RelayCommand MoveProviderUpCommand { get; }
    public RelayCommand MoveProviderDownCommand { get; }
    public RelayCommand ScanSlotModelsCommand { get; }
    public RelayCommand PasteBulkKeysCommand { get; }
    public RelayCommand FocusHighQualityProvidersCommand { get; }
    public RelayCommand CloneGeminiSiblingSlotCommand { get; }
    public RelayCommand ResetDefaultPoolCommand { get; }
    public RelayCommand AddManualCharacterCommand { get; }
    public RelayCommand ResetCharacterAndStorylineCommand { get; }
    public RelayCommand SaveSettingsCommand { get; }
    public RelayCommand StartTranslationCommand { get; }
    public RelayCommand RetranslateCommand { get; }
    public RelayCommand AuditAllContinuityCommand { get; }
    public RelayCommand SelectFilteredChaptersCommand { get; }
    public RelayCommand UnselectAllChaptersCommand { get; }
    public RelayCommand RefreshWorkspaceCommand { get; }
    public RelayCommand CancelTranslationCommand { get; }
    public RelayCommand CopyQuoteCommand { get; }
    public RelayCommand CopyAllNovelCommand { get; }
    public RelayCommand OpenOutputFolderCommand { get; }
    public RelayCommand OpenStyleDnaFileCommand { get; }
    public RelayCommand OpenCharacterMdFileCommand { get; }
    public RelayCommand OpenStorylineMdFileCommand { get; }

    public MainViewModel()
    {
        _workspaceRoot = ResolveWorkspaceRoot();
        _configPath = Path.Combine(_workspaceRoot, "appsettings.json");

        LoadSettings();
        ReloadCharacterAndStorylineStores();

        LoadSampleCommand = new RelayCommand(async _ => await LoadSampleFileAsync(), _ => !IsBusy);
        RemoveSelectedFileCommand = new RelayCommand(async _ => await RemoveSelectedFileAsync(), _ => !IsBusy && SelectedQueueFile is not null);
        MoveFileUpCommand = new RelayCommand(async _ => await MoveSelectedFileAsync(-1), _ => !IsBusy && SelectedQueueFile is not null);
        MoveFileDownCommand = new RelayCommand(async _ => await MoveSelectedFileAsync(1), _ => !IsBusy && SelectedQueueFile is not null);
        ClearQueueCommand = new RelayCommand(_ => ClearQueue(), _ => !IsBusy && FileQueue.Count > 0);

        OpenPoolTabCommand = new RelayCommand(_ => ActiveResultTabIndex = 2);
        MoveProviderUpCommand = new RelayCommand(param => MoveProviderSlot(param as ProviderSlotViewModel, -1), _ => !IsBusy);
        MoveProviderDownCommand = new RelayCommand(param => MoveProviderSlot(param as ProviderSlotViewModel, 1), _ => !IsBusy);
        ScanSlotModelsCommand = new RelayCommand(async param => await ScanModelsForSlotAsync(param as ProviderSlotViewModel), _ => !IsBusy);
        PasteBulkKeysCommand = new RelayCommand(param => PasteAndDeduplicateKeys(param as ProviderSlotViewModel), _ => !IsBusy);
        FocusHighQualityProvidersCommand = new RelayCommand(_ => FocusHighQualityProvidersOnly(), _ => !IsBusy);
        CloneGeminiSiblingSlotCommand = new RelayCommand(_ => CloneGeminiSiblingSlot(), _ => !IsBusy);
        ResetDefaultPoolCommand = new RelayCommand(_ => ResetDefaultPool(), _ => !IsBusy);
        AddManualCharacterCommand = new RelayCommand(_ => AddManualCharacterEntry(), _ => !IsBusy);
        ResetCharacterAndStorylineCommand = new RelayCommand(_ => ResetCharacterAndStorylineMemory(), _ => !IsBusy);

        SaveSettingsCommand = new RelayCommand(_ => SaveSettings(), _ => !IsBusy);
        StartTranslationCommand = new RelayCommand(async _ => await RunBatchTranslationAsync(targetedHashes: null, forceFreshRetranslate: false), _ => !IsBusy && FileQueue.Count > 0);
        RetranslateCommand = new RelayCommand(async _ => await RunRetranslateAsync(), _ => !IsBusy && FileQueue.Count > 0);
        AuditAllContinuityCommand = new RelayCommand(async _ => await RunContinuityAuditOnlyAsync(), _ => !IsBusy && _allWorkspaceChapters.Count > 0);
        SelectFilteredChaptersCommand = new RelayCommand(_ =>
        {
            foreach (var row in FilteredWorkspaceChapters) row.IsSelected = true;
            StatusText = $"Đã tích chọn {FilteredWorkspaceChapters.Count} chương trong danh sách đang lọc.";
        }, _ => !IsBusy);
        UnselectAllChaptersCommand = new RelayCommand(_ =>
        {
            foreach (var row in _allWorkspaceChapters) row.IsSelected = false;
            StatusText = "Đã bỏ tích chọn tất cả chương.";
        }, _ => !IsBusy);
        RefreshWorkspaceCommand = new RelayCommand(async _ => await RefreshChapterWorkspaceAsync(), _ => !IsBusy && FileQueue.Count > 0);

        CancelTranslationCommand = new RelayCommand(_ => _cts?.Cancel(), _ => IsBusy);
        CopyQuoteCommand = new RelayCommand(param =>
        {
            if (param is HighlightQuoteRow row && !string.IsNullOrWhiteSpace(row.QuoteVi))
            {
                Clipboard.SetText(row.QuoteVi);
                StatusText = $"Đã copy câu thoại/đoạn văn của {row.Speaker} vào Clipboard!";
            }
        });
        CopyAllNovelCommand = new RelayCommand(_ =>
        {
            if (!string.IsNullOrWhiteSpace(FinalNovelPreview))
            {
                Clipboard.SetText(FinalNovelPreview);
                StatusText = $"Đã copy toàn bộ bản dịch truyện ({FinalNovelPreview.Length:N0} ký tự) vào Clipboard!";
            }
        });
        OpenOutputFolderCommand = new RelayCommand(_ => OpenOutputFolder());
        OpenStyleDnaFileCommand = new RelayCommand(_ =>
        {
            if (string.IsNullOrWhiteSpace(DnaFilePath))
                DnaFilePath = Path.Combine(_workspaceRoot, "dna", "DNA_STYLE_DOC_SI_V1.2.md");
            StoryStyleDnaStore.EnsureStyleFileReady(DnaFilePath);
            OpenExternalFileOrCreate(DnaFilePath);
        });
        OpenCharacterMdFileCommand = new RelayCommand(_ => OpenExternalFileOrCreate(GetEffectiveCharacterMdPath()));
        OpenStorylineMdFileCommand = new RelayCommand(_ => OpenExternalFileOrCreate(GetEffectiveStorylineMdPath()));
    }

    private string GetEffectiveCharacterMdPath()
    {
        if (!string.IsNullOrWhiteSpace(CharacterRegistryFilePath))
            return CharacterRegistryFilePath;
        string safeBase = SanitizeFileName(string.IsNullOrWhiteSpace(NovelOutputName) ? "Bo_Truyen" : NovelOutputName);
        return Path.Combine(OutputDirectory, $"{safeBase}.characters.md");
    }

    private string GetEffectiveStorylineMdPath()
    {
        if (!string.IsNullOrWhiteSpace(StorylineFilePath))
            return StorylineFilePath;
        string safeBase = SanitizeFileName(string.IsNullOrWhiteSpace(NovelOutputName) ? "Bo_Truyen" : NovelOutputName);
        return Path.Combine(OutputDirectory, $"{safeBase}.storyline.md");
    }

    public void ReloadCharacterAndStorylineStores()
    {
        try
        {
            CharacterRegistryRows.Clear();
            var charPath = GetEffectiveCharacterMdPath();
            if (File.Exists(charPath) || File.Exists(charPath + ".state.json"))
            {
                var charStore = new CharacterRegistryStore(charPath);
                foreach (var c in charStore.GetRankedCharacters())
                {
                    string cnDisplay = c.AuthorTypoVariantsCn.Count > 0
                        ? $"{c.SourceCn} (nhầm: {string.Join(", ", c.AuthorTypoVariantsCn)})"
                        : c.SourceCn;
                    string span = string.IsNullOrWhiteSpace(c.FirstSeenChapter)
                        ? "—"
                        : c.FirstSeenChapter == c.LastSeenChapter ? c.FirstSeenChapter : $"{c.FirstSeenChapter} → {c.LastSeenChapter}";

                    CharacterRegistryRows.Add(new CharacterRegistryRow
                    {
                        SourceCnDisplay = cnDisplay,
                        LockedVi = c.LockedVi,
                        TotalMentions = c.TotalMentions,
                        ChapterSpan = span,
                        RoleAndPronounNote = c.RoleAndPronounNote,
                        TypoWarningNote = c.AuthorTypoWarningNote
                    });
                }
            }

            StorylineEntries.Clear();
            var storyPath = GetEffectiveStorylineMdPath();
            if (File.Exists(storyPath) || File.Exists(storyPath + ".state.json"))
            {
                var storyStore = new StorylineChronicleStore(storyPath);
                foreach (var entry in storyStore.GetOrderedEntries().Reverse())
                    StorylineEntries.Add(entry);
            }

            CharactersCountMetric = $"{CharacterRegistryRows.Count:N0} nhân vật";
        }
        catch
        {
            // Bỏ qua nếu file đang được ghi ở luồng nền
        }
    }

    private void OpenExternalFileOrCreate(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        if (!File.Exists(path))
        {
            if (path.EndsWith(".characters.md", StringComparison.OrdinalIgnoreCase))
                new CharacterRegistryStore(path).Save();
            else if (path.EndsWith(".storyline.md", StringComparison.OrdinalIgnoreCase))
                new StorylineChronicleStore(path).Save();
            else
                File.WriteAllText(path, string.Empty, Encoding.UTF8);
        }

        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Path.GetFullPath(path)}\"")
        {
            UseShellExecute = true
        });
    }

    private string GetCacheDirectory() => Path.Combine(OutputDirectory, "chapters_cache");

    public async Task RefreshChapterWorkspaceAsync()
    {
        if (FileQueue.Count == 0)
        {
            _allWorkspaceChapters.Clear();
            _workspaceRowByHash.Clear();
            _cachedParsedSourceChapters.Clear();
            FilteredWorkspaceChapters.Clear();
            ChapterWorkspaceSummary = "Chưa nạp file chương nào.";
            return;
        }

        var filePaths = FileQueue.Select(f => f.FilePath).ToList();
        var series = SelectedSeries;
        var cacheDir = GetCacheDirectory();
        var charMdPath = GetEffectiveCharacterMdPath();

        var (rows, parsedSources, completedChapters) = await Task.Run(() =>
        {
            var merged = new StringBuilder();
            foreach (var fp in filePaths)
            {
                if (File.Exists(fp))
                {
                    merged.AppendLine(File.ReadAllText(fp, Encoding.UTF8));
                    merged.AppendLine();
                }
            }

            var (chapters, _) = SourceCleanerAndParser.ParseAndMergeChapters(merged.ToString());
            var store = new ChapterWorkspaceStore(cacheDir);
            CharacterRegistryStore? charStore = (File.Exists(charMdPath) || File.Exists(charMdPath + ".state.json"))
                ? new CharacterRegistryStore(charMdPath)
                : null;

            var checkpoints = chapters.Select(ch => store.InspectChapterState(ch, series)).ToArray();

            for (int i = 0; i < chapters.Count; i++)
            {
                var cp = checkpoints[i];
                if (cp.FinalChapter is { Paragraphs.Count: > 0 } currFin)
                {
                    currFin.ChapterTitleVi = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(
                        currFin.ChapterTitleVi,
                        series,
                        out _,
                        enforceZeroEllipsis: true,
                        stripResidualChinese: true);
                    currFin.Paragraphs = NovelTextNormalizer.NormalizeNovelParagraphs(
                        currFin.Paragraphs,
                        series,
                        charStore,
                        out _,
                        stripResidualChinese: true);

                    var prevFin = i > 0 ? checkpoints[i - 1].FinalChapter : null;
                    var nextFin = i + 1 < checkpoints.Length ? checkpoints[i + 1].FinalChapter : null;
                    var audit = StoryContinuityInspector.InspectChapterContinuity(chapters[i], currFin, prevFin, nextFin, charStore);
                    cp.ContinuityNote = audit.IsCoherent
                        ? audit.SummaryBadge
                        : $"{audit.SummaryBadge}: {string.Join(" | ", audit.Warnings)}";
                    cp.HasContinuityWarning = !audit.IsCoherent;
                }
            }

            var builtRows = new List<ChapterWorkspaceRow>(chapters.Count);
            var existingDone = new List<TranslatedChapter>();

            for (int i = 0; i < chapters.Count; i++)
            {
                var src = chapters[i];
                var cp = checkpoints[i];
                var row = new ChapterWorkspaceRow
                {
                    SequenceOrder = i + 1,
                    ChapterNumber = src.ChapterNumber,
                    RawHeader = src.RawHeader,
                    SourceContentHash = src.ContentHash,
                    SourceCharCount = src.CleanedBody.Length
                };
                row.ApplyCheckpoint(cp);
                builtRows.Add(row);

                if (cp.FinalChapter is { Paragraphs.Count: > 0 } fin)
                    existingDone.Add(fin);
            }

            return (builtRows, chapters, existingDone);
        });

        _cachedParsedSourceChapters = parsedSources;
        _allWorkspaceChapters.Clear();
        _workspaceRowByHash.Clear();
        foreach (var r in rows)
        {
            _allWorkspaceChapters.Add(r);
            _workspaceRowByHash[r.SourceContentHash] = r;
        }

        ApplyWorkspaceChapterFilter();
        UpdateWorkspaceSummaryCounts();
        SelectedWorkspaceChapter = FilteredWorkspaceChapters.FirstOrDefault();

        if (completedChapters.Count > 0 && _liveAccumulatedChapters.Count == 0)
        {
            _allHighlightQuotes.Clear();
            _liveAccumulatedChapters.Clear();
            _liveChapterCounter = 0;

            foreach (var ch in completedChapters)
                AppendChapterToLiveCollections(ch);

            FinalNovelPreview = NovelTranslationPipeline.ComposeCleanNovelMarkdown(_liveAccumulatedChapters);
            ChaptersProcessedMetric = $"{completedChapters.Count}/{_allWorkspaceChapters.Count} chương";
            HighlightQuotesMetric = $"{_allHighlightQuotes.Count} câu đắt";
        }
    }

    private void UpdateWorkspaceSummaryCounts()
    {
        int total = _allWorkspaceChapters.Count;
        int done = _allWorkspaceChapters.Count(c => c.Status == ChapterTranslationStatus.Completed && !c.HasContinuityWarning);
        int partial = _allWorkspaceChapters.Count(c => c.Status == ChapterTranslationStatus.PartialDraft);
        int failedOrWarn = _allWorkspaceChapters.Count(c => c.Status == ChapterTranslationStatus.FailedOrSuspect || c.HasContinuityWarning);
        int untranslated = _allWorkspaceChapters.Count(c => c.Status == ChapterTranslationStatus.Untranslated);

        ChapterWorkspaceSummary =
            $"Tổng: {total:N0} chương  •  🟢 Hoàn thành sạch: {done:N0}  •  🟡 Lưu tạm (dở phần): {partial:N0}  •  🔴 Lỗi / Cảnh báo mạch: {failedOrWarn:N0}  •  ⚪ Chưa dịch: {untranslated:N0}";
    }

    private void ApplyWorkspaceChapterFilter()
    {
        FilteredWorkspaceChapters.Clear();
        IEnumerable<ChapterWorkspaceRow> query = _allWorkspaceChapters;

        query = SelectedChapterFilter switch
        {
            ChapterFilterKind.DaHoanThanh => query.Where(c => c.Status == ChapterTranslationStatus.Completed),
            ChapterFilterKind.LuuTamDangDo => query.Where(c => c.Status == ChapterTranslationStatus.PartialDraft),
            ChapterFilterKind.LoiHoacCanhBaoMach => query.Where(c => c.Status == ChapterTranslationStatus.FailedOrSuspect || c.HasContinuityWarning),
            ChapterFilterKind.ChuaHoanThanh => query.Where(c => c.Status != ChapterTranslationStatus.Completed),
            _ => query
        };

        if (!string.IsNullOrWhiteSpace(ChapterSearchQuery))
        {
            var kw = ChapterSearchQuery.Trim();
            query = query.Where(c =>
                c.DisplayTitle.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                c.RawHeader.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                c.DetailNote.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                (c.ChapterNumber?.ToString() == kw));
        }

        foreach (var row in query)
            FilteredWorkspaceChapters.Add(row);
    }

    private async Task RunRetranslateAsync()
    {
        var targets = new HashSet<string>(StringComparer.Ordinal);

        // 1. Lấy toàn bộ các chương đã được tick chọn trên danh sách
        foreach (var checkedRow in _allWorkspaceChapters.Where(c => c.IsSelected))
        {
            targets.Add(checkedRow.SourceContentHash);
        }

        // 2. Kết hợp thêm các chương nhập trong ô "Các chương cần dịch" (VD: #4, #8, #9-#15, #50)
        var parsedNumbers = ChapterSelectionParser.ParseChapterSpec(TargetChaptersInput);
        if (parsedNumbers.Count > 0)
        {
            foreach (var row in _allWorkspaceChapters)
            {
                int chNum = row.ChapterNumber ?? row.SequenceOrder;
                if (parsedNumbers.Contains(row.SequenceOrder) || parsedNumbers.Contains(chNum))
                {
                    row.IsSelected = true;
                    targets.Add(row.SourceContentHash);
                }
            }
        }

        if (targets.Count == 0)
        {
            MessageBox.Show(
                "Hãy tick chọn các chương cần dịch lại trong danh sách HOẶC nhập vào ô 'Các chương cần dịch' (ví dụ: #4, #8, #9-#15, #50) rồi bấm '🔁 Dịch lại'!",
                "Chưa chọn chương cần dịch lại",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        // Xóa vị trí chương dịch trước đó, dịch mới hoàn toàn và tự động nối mạch hai đầu (N-1 & N+1)
        await RunBatchTranslationAsync(targetedHashes: targets, forceFreshRetranslate: true);
    }

    private async Task RunContinuityAuditOnlyAsync()
    {
        StatusText = "Đang rà soát mạch truyện hai chiều (tên nhân vật khóa, đại từ xưng hô mép nối, độ dài) trên toàn bộ chương đã dịch...";
        await RefreshChapterWorkspaceAsync();
        int warnCount = _allWorkspaceChapters.Count(c => c.HasContinuityWarning || c.Status == ChapterTranslationStatus.FailedOrSuspect);
        if (warnCount > 0)
        {
            SelectedChapterFilter = ChapterFilterKind.LoiHoacCanhBaoMach;
            StatusText = $"Phát hiện {warnCount} chương có cảnh báo mạch truyện hoặc thiếu chữ! Đã lọc sẵn danh sách để bạn tích chọn dịch lại.";
        }
        else
        {
            StatusText = "Tuyệt vời! Toàn bộ các chương đã dịch đều khớp mạch nhân vật và xưng hô hai đầu.";
        }
    }

    private void WireProviderSlotPropertyNotifications()
    {
        foreach (var slot in ProviderSlots)
        {
            slot.PropertyChanged += (_, _) =>
            {
                OnPropertyChanged(nameof(PoolSummaryBadge));
                RefreshPreviewAccountHealthList();
            };
        }
        OnPropertyChanged(nameof(PoolSummaryBadge));
        RefreshPreviewAccountHealthList();
    }

    private void RefreshPreviewAccountHealthList()
    {
        if (IsBusy) return;
        AccountHealthStatuses.Clear();
        foreach (var slot in ProviderSlots.Where(s => s.Enabled))
        {
            var keys = MultiProviderPoolClient.SplitKeys(slot.RawApiKeysText);
            for (int i = 0; i < keys.Count; i++)
            {
                AccountHealthStatuses.Add(new KeyRuntimeStatusSnapshot
                {
                    ProviderName = slot.DisplayName,
                    Model = slot.Model,
                    KeyNumber = i + 1,
                    MaskedKey = MultiProviderPoolClient.MaskApiKey(keys[i]),
                    StateLabel = "Sẵn sàng",
                    StateColorHex = "#10B981",
                    CompletedChunks = 0,
                    LastErrorNote = "Chờ chia tải Round-Robin"
                });
            }
        }
    }

    private void PasteAndDeduplicateKeys(ProviderSlotViewModel? slotVm)
    {
        if (slotVm is null || !Clipboard.ContainsText()) return;

        var clip = Clipboard.GetText();
        var merged = MultiProviderPoolClient.SplitKeys(slotVm.RawApiKeysText + Environment.NewLine + clip)
            .SelectMany(k => k.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        slotVm.RawApiKeysText = string.Join(Environment.NewLine, merged);
        SaveSettings(silent: true);
        StatusText = $"Đã gộp & lọc trùng thành công: {merged.Count} tài khoản Key cho '{slotVm.DisplayName}'!";
    }

    private void MoveProviderSlot(ProviderSlotViewModel? slot, int delta)
    {
        slot ??= SelectedProviderSlot;
        if (slot is null) return;
        int oldIdx = ProviderSlots.IndexOf(slot);
        int newIdx = oldIdx + delta;
        if (newIdx < 0 || newIdx >= ProviderSlots.Count) return;

        ProviderSlots.Move(oldIdx, newIdx);
        for (int i = 0; i < ProviderSlots.Count; i++)
            ProviderSlots[i].PriorityOrder = i + 1;
        RefreshPreviewAccountHealthList();
    }

    private async Task ScanModelsForSlotAsync(ProviderSlotViewModel? slotVm)
    {
        if (slotVm is null) return;

        var slotModel = slotVm.ToModel();
        var firstKey = slotModel.ApiKeys.FirstOrDefault();

        if (string.IsNullOrWhiteSpace(firstKey) &&
            slotVm.Provider != AiProviderKind.OpenRouterFree &&
            slotVm.Provider != AiProviderKind.CustomColabOrLocal)
        {
            StatusText = $"Vui lòng dán ít nhất 1 API Key vào '{slotVm.DisplayName}' trước khi bấm Quét Model.";
            return;
        }

        try
        {
            StatusText = $"Đang truy vấn danh sách Model trực tiếp từ {slotVm.DisplayName}...";
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var liveModels = await ModelCatalogDiscovery.FetchAvailableModelsAsync(http, slotModel, firstKey);

            if (liveModels.Count == 0)
            {
                StatusText = $"Không lấy được danh sách model từ {slotVm.DisplayName} (kiểm tra lại Key hoặc URL).";
                return;
            }

            slotVm.SuggestedModels.Clear();
            foreach (var m in liveModels)
                slotVm.SuggestedModels.Add(m);

            slotVm.Model = liveModels[0];
            SaveSettings(silent: true);
            StatusText = $"Đã tìm thấy {liveModels.Count} model khả dụng trên {slotVm.DisplayName}! Đã chọn: '{slotVm.Model}'.";
        }
        catch (Exception ex)
        {
            StatusText = $"Lỗi quét model {slotVm.DisplayName}: {ex.Message}";
        }
    }

    private void FocusHighQualityProvidersOnly()
    {
        foreach (var slot in ProviderSlots)
        {
            slot.Enabled = slot.Provider is AiProviderKind.GoogleGeminiFree or AiProviderKind.NvidiaNimFree;
        }
        ChaptersPerRequest = Math.Max(ChaptersPerRequest, 5);
        MaxCharsPerChunk = Math.Max(MaxCharsPerChunk, 5500);
        AutoCascadeSiblingModelsOnSameKey = true;
        SaveSettings(silent: true);
        StatusText = "Đã tắt OpenRouter / Groq / DeepSeek lỗi! Chỉ bật Gemini (gộp 5 chương/request + đa bể Model) & NVIDIA NIM Free.";
    }

    private void CloneGeminiSiblingSlot()
    {
        var firstGemini = ProviderSlots.FirstOrDefault(s => s.Provider == AiProviderKind.GoogleGeminiFree);
        if (firstGemini is null)
            return;

        var usedGeminiModels = ProviderSlots
            .Where(s => s.Provider == AiProviderKind.GoogleGeminiFree)
            .Select(s => s.Model)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        string[] siblingCandidates = ["gemini-3.5-flash-lite", "gemma-4-31b-it", "gemini-3.6-flash", "gemini-flash-latest"];
        string nextModel = siblingCandidates.FirstOrDefault(m => !usedGeminiModels.Contains(m)) ?? "gemini-3.5-flash-lite";

        var clonedSlot = new ProviderEndpointSlot
        {
            Provider = AiProviderKind.GoogleGeminiFree,
            DisplayName = $"Google Gemini Free — Bể phụ ({nextModel})",
            Enabled = true,
            BaseUrl = firstGemini.BaseUrl,
            Model = nextModel,
            ApiKeys = MultiProviderPoolClient.SplitKeys(firstGemini.RawApiKeysText),
            SameModelCooldownSeconds = firstGemini.SameModelCooldownSeconds,
            PacingDelayMs = firstGemini.PacingDelayMs
        };

        int insertIdx = ProviderSlots.IndexOf(firstGemini) + 1;
        var newVm = ProviderSlotViewModel.FromModel(clonedSlot, insertIdx + 1);
        ProviderSlots.Insert(insertIdx, newVm);
        for (int i = 0; i < ProviderSlots.Count; i++)
            ProviderSlots[i].PriorityOrder = i + 1;

        WireProviderSlotPropertyNotifications();
        SaveSettings(silent: true);
        StatusText = $"Đã tạo thêm nhánh bể RPD độc lập '{nextModel}' dùng chung dàn Key Gemini hiện tại!";
    }

    private void ResetDefaultPool()
    {
        var existingKeysByProvider = ProviderSlots
            .GroupBy(s => s.Provider)
            .ToDictionary(g => g.Key, g => g.First().RawApiKeysText);

        ProviderSlots.Clear();
        var defaults = ProviderEndpointSlot.CreateDefaultTier1Pool();
        for (int i = 0; i < defaults.Count; i++)
        {
            var vm = ProviderSlotViewModel.FromModel(defaults[i], i + 1);
            if (existingKeysByProvider.TryGetValue(vm.Provider, out var savedKeys) && !string.IsNullOrWhiteSpace(savedKeys))
                vm.RawApiKeysText = savedKeys;
            ProviderSlots.Add(vm);
        }

        WireProviderSlotPropertyNotifications();
        SaveSettings(silent: true);
        StatusText = "Đã khôi phục Hồ chuẩn (Gemini + NVIDIA NIM bật sẵn, giữ nguyên toàn bộ API Key của bạn).";
    }

    private void AddManualCharacterEntry()
    {
        if (string.IsNullOrWhiteSpace(ManualCnInput) || string.IsNullOrWhiteSpace(ManualViInput))
        {
            StatusText = "Vui lòng nhập đủ Tên tiếng Trung (VD: 叶凡) và Tên tiếng Việt (VD: Diệp Phàm).";
            return;
        }

        var charStore = new CharacterRegistryStore(GetEffectiveCharacterMdPath());
        charStore.AddOrUpdateManualCharacter(
            ManualCnInput.Trim(),
            ManualViInput.Trim(),
            ManualPronounNoteInput.Trim());

        ManualCnInput = string.Empty;
        ManualViInput = string.Empty;
        ManualPronounNoteInput = string.Empty;
        ReloadCharacterAndStorylineStores();

        StatusText = "Đã khóa thêm nhân vật & cặp xưng hô trực tiếp vào Sổ Nhân Vật (.characters.md)!";
    }

    private void ResetCharacterAndStorylineMemory()
    {
        var answer = MessageBox.Show(
            "Làm mới Sổ Nhân Vật (.characters.md) và Mạch Truyện (.storyline.md) hiện tại để chuyển sang dịch bộ truyện mới?",
            "Xác nhận làm mới Sổ Nhân Vật & Mạch Truyện",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        new CharacterRegistryStore(GetEffectiveCharacterMdPath()).Clear();
        var storyPath = GetEffectiveStorylineMdPath();
        if (File.Exists(storyPath)) File.Delete(storyPath);
        if (File.Exists(storyPath + ".state.json")) File.Delete(storyPath + ".state.json");

        ReloadCharacterAndStorylineStores();
        StatusText = "Đã làm mới Sổ Nhân Vật & Biên Niên Sử Mạch Truyện.";
    }

    public async Task AddDroppedPathsAsync(IEnumerable<string> paths)
    {
        var pathArray = paths.ToArray();
        var routedNotices = new List<string>();
        var sourcePaths = new List<string>();

        foreach (var p in pathArray)
        {
            if (File.Exists(p))
            {
                var fileName = Path.GetFileName(p);
                if (fileName.EndsWith(".characters.md", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("nhan_vat", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("characters", StringComparison.OrdinalIgnoreCase))
                {
                    CharacterRegistryFilePath = Path.GetFullPath(p);
                    routedNotices.Add($"Đã gắn File Danh sách Nhân Vật: {fileName}");
                    continue;
                }

                if (fileName.EndsWith(".storyline.md", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("mach_truyen", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Contains("storyline", StringComparison.OrdinalIgnoreCase))
                {
                    StorylineFilePath = Path.GetFullPath(p);
                    routedNotices.Add($"Đã gắn File Mạch Truyện: {fileName}");
                    continue;
                }
            }
            sourcePaths.Add(p);
        }

        if (sourcePaths.Count == 0 && routedNotices.Count > 0)
        {
            StatusText = string.Join(" | ", routedNotices);
            return;
        }

        StatusText = "Đang quét chương & đối chiếu các chương Đã hoàn thành / Lưu tạm ở chế độ nền...";

        var parsedItems = await Task.Run(() =>
        {
            var candidateFiles = new List<string>();
            foreach (var path in sourcePaths)
            {
                if (Directory.Exists(path))
                {
                    var files = Directory.GetFiles(path, "*.*", SearchOption.AllDirectories)
                        .Where(IsSupportedSourceFile);
                    candidateFiles.AddRange(files);
                }
                else if (File.Exists(path) && IsSupportedSourceFile(path))
                {
                    candidateFiles.Add(path);
                }
            }

            var sortedNew = candidateFiles
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(Path.GetFileName, NaturalStringComparer.Instance)
                .ToList();

            var results = new List<QueuedFileItem>();
            foreach (var file in sortedNew)
            {
                var raw = File.ReadAllText(file, Encoding.UTF8);
                var (chapters, _) = SourceCleanerAndParser.ParseAndMergeChapters(raw);
                string summary = chapters.Count switch
                {
                    0 => "0 chương",
                    1 => chapters[0].ChapterNumber.HasValue ? $"Ch. {chapters[0].ChapterNumber}" : "1 chương",
                    _ => chapters[0].ChapterNumber.HasValue && chapters[^1].ChapterNumber.HasValue
                        ? $"Ch. {chapters[0].ChapterNumber} → {chapters[^1].ChapterNumber} ({chapters.Count:N0} ch)"
                        : $"{chapters.Count:N0} chương"
                };

                results.Add(new QueuedFileItem
                {
                    FilePath = file,
                    FileName = Path.GetFileName(file),
                    CharCount = raw.Length,
                    DetectedChapterCount = chapters.Count,
                    ChapterSummary = summary,
                    Status = "Đã nạp"
                });
            }

            return results;
        });

        int added = 0;
        foreach (var item in parsedItems)
        {
            if (FileQueue.Any(existing => string.Equals(existing.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase)))
                continue;
            FileQueue.Add(item);
            added++;
        }

        if (added == 0)
        {
            StatusText = "Không tìm thấy file chương mới hợp lệ (.txt / .md) từ thao tác kéo-thả.";
            return;
        }

        ReindexQueue();
        if (FileQueue.Count == 1)
        {
            NovelOutputName = Path.GetFileNameWithoutExtension(FileQueue[0].FileName);
            if (string.IsNullOrWhiteSpace(CharacterRegistryFilePath))
                CharacterRegistryFilePath = Path.Combine(OutputDirectory, $"{SanitizeFileName(NovelOutputName)}.characters.md");
            if (string.IsNullOrWhiteSpace(StorylineFilePath))
                StorylineFilePath = Path.Combine(OutputDirectory, $"{SanitizeFileName(NovelOutputName)}.storyline.md");
        }
        else if (FileQueue.Count > 1)
        {
            NovelOutputName = $"Truyen_Gop_{FileQueue.Count}File_{DateTime.Now:yyyyMMdd_HHmm}";
        }

        await RefreshChapterWorkspaceAsync();
        ReloadCharacterAndStorylineStores();
        ActiveResultTabIndex = 0;
        string extra = routedNotices.Count > 0 ? " | " + string.Join(" | ", routedNotices) : string.Empty;
        StatusText = $"Đã nạp {FileQueue.Count} file truyện{extra}. Xem trạng thái chương và Sổ Nhân Vật / Mạch Truyện bên phải!";
        RelayCommand.RaiseCanExecuteChanged();
    }

    private async Task LoadSampleFileAsync()
    {
        var samplePath = Path.Combine(_workspaceRoot, "samples", "cao_duong_sample.txt");
        if (File.Exists(samplePath))
        {
            SelectedSeries = SeriesProfile.CaoDuong;
            await AddDroppedPathsAsync([samplePath]);
            bool hasAnyKey = ProviderSlots.Any(s => s.Enabled && (s.ParsedKeyCount > 0 || s.Provider == AiProviderKind.CustomColabOrLocal));
            if (!hasAnyKey)
            {
                IsDryRunMode = true;
                StatusText = "Đã nạp file mẫu Cao Dương. Tự bật 'Dry-Run' vì chưa nhập API Key — bấm 'BẮT ĐẦU DỊCH' để xem ngay kết quả!";
            }
        }
        else
        {
            StatusText = $"Không tìm thấy file mẫu tại {samplePath}";
        }
    }

    private async Task RemoveSelectedFileAsync()
    {
        if (SelectedQueueFile is null) return;
        FileQueue.Remove(SelectedQueueFile);
        SelectedQueueFile = FileQueue.FirstOrDefault();
        ReindexQueue();
        await RefreshChapterWorkspaceAsync();
    }

    private async Task MoveSelectedFileAsync(int delta)
    {
        if (SelectedQueueFile is null) return;
        int oldIdx = FileQueue.IndexOf(SelectedQueueFile);
        int newIdx = oldIdx + delta;
        if (newIdx < 0 || newIdx >= FileQueue.Count) return;

        var item = SelectedQueueFile;
        FileQueue.Move(oldIdx, newIdx);
        SelectedQueueFile = item;
        ReindexQueue();
        await RefreshChapterWorkspaceAsync();
    }

    private void ClearQueue()
    {
        FileQueue.Clear();
        SelectedQueueFile = null;
        _allWorkspaceChapters.Clear();
        _workspaceRowByHash.Clear();
        FilteredWorkspaceChapters.Clear();
        ChapterWorkspaceSummary = "Chưa nạp file chương nào.";
        StatusText = "Đã xóa sạch danh sách hàng đợi.";
    }

    private void ReindexQueue()
    {
        for (int i = 0; i < FileQueue.Count; i++)
            FileQueue[i].OrderIndex = i + 1;
    }

    private static bool IsSupportedSourceFile(string path)
    {
        var ext = Path.GetExtension(path);
        if (!ext.Equals(".txt", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".md", StringComparison.OrdinalIgnoreCase))
            return false;

        var name = Path.GetFileName(path);
        if (name.EndsWith(".vi.md", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".characters.md", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".storyline.md", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".tts.txt", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".director.md", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("DNA_STYLE_", StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    private async Task RunBatchTranslationAsync(HashSet<string>? targetedHashes, bool forceFreshRetranslate)
    {
        if (FileQueue.Count == 0) return;

        if (string.IsNullOrWhiteSpace(DnaFilePath))
            DnaFilePath = Path.Combine(_workspaceRoot, "dna", "DNA_STYLE_DOC_SI_V1.2.md");

        try
        {
            StoryStyleDnaStore.EnsureStyleFileReady(DnaFilePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Không thể khởi tạo file Style truyện (DNA) tại:\n{DnaFilePath}\nChi tiết: {ex.Message}", "Lỗi File Style DNA", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var options = BuildCurrentOptions();
        if (targetedHashes is { Count: > 0 })
        {
            options.TargetedChapterHashes = targetedHashes;
            options.TargetChaptersSpec = string.Empty; // Đã quy đổi đầy đủ sang TargetedChapterHashes
            options.ForceRetranslateTargetedChapters = forceFreshRetranslate;
            if (forceFreshRetranslate)
            {
                options.StartChapterNumber = null;
                options.EndChapterNumber = null;
            }
        }

        bool hasUsableSlot = options.ProviderPool.Any(s =>
            s.Enabled && (s.ApiKeys.Count > 0 || s.Provider == AiProviderKind.CustomColabOrLocal));

        if (!IsDryRunMode && !hasUsableSlot)
        {
            ActiveResultTabIndex = 2;
            MessageBox.Show(
                "Chưa có API Key nào được bật trong '🌐 Hồ 5-10 Tài Khoản/Model'!\n\n- Hãy dán dàn 5-10 tài khoản Key Free vào Tab '🌐 Hồ 5-10 Tài Khoản' bên phải, HOẶC\n- Tích chọn 'Chạy thử Dry-Run' ở góc dưới trái để xem mô phỏng giao diện.",
                "Chưa nhập API Key vào Pool",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        SaveSettings(silent: true);

        IsBusy = true;
        ProgressPercent = 1;
        _cts = new CancellationTokenSource();

        _allHighlightQuotes.Clear();
        _liveAccumulatedChapters.Clear();
        FilteredHighlightQuotes.Clear();
        QaIssues.Clear();
        DetectedEntities.Clear();
        LiveLogs.Clear();
        FinalNovelPreview = string.Empty;
        _liveChapterCounter = 0;
        QaStatusMetric = targetedHashes is { Count: > 0 } ? $"Đang dịch & kiểm mạch {targetedHashes.Count} ch..." : "Đang dịch cuốn chiếu...";
        QaStatusColorHex = "#38BDF8";

        string rangeSuffix = (options.StartChapterNumber.HasValue || options.EndChapterNumber.HasValue)
            ? $"_Ch{options.StartChapterNumber ?? 1}_{options.EndChapterNumber?.ToString() ?? "End"}"
            : string.Empty;

        try
        {
            using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(8) };
            IAiTranslatorClient client = IsDryRunMode
                ? new DryRunMockClient()
                : new MultiProviderPoolClient(httpClient, AppendLogThreadSafe, UpdateAccountHealthThreadSafe);

            var pipeline = new NovelTranslationPipeline(client);
            var combinedChapters = new List<TranslatedChapter>();
            var combinedUsage = new ApiUsageStats();
            var combinedIssues = new List<QaIssue>();
            var combinedNovelParts = new List<string>();
            int totalProcessedChapters = 0;
            int totalSkipped = 0;

            if (MergeIntoSingleNovelFile || targetedHashes is { Count: > 0 })
            {
                foreach (var f in FileQueue) f.Status = "Đang xử lý...";
                var mergedBuilder = new StringBuilder();
                foreach (var item in FileQueue)
                {
                    mergedBuilder.AppendLine(await File.ReadAllTextAsync(item.FilePath, Encoding.UTF8, _cts.Token));
                    mergedBuilder.AppendLine();
                }

                string baseName = string.IsNullOrWhiteSpace(NovelOutputName)
                    ? $"Truyen_Viet_{DateTime.Now:yyyyMMdd_HHmmss}"
                    : NovelOutputName;
                if (!string.IsNullOrEmpty(rangeSuffix) && !baseName.EndsWith(rangeSuffix, StringComparison.OrdinalIgnoreCase))
                    baseName += rangeSuffix;

                string safeOutName = SanitizeFileName(baseName);
                _lastOutputNovelPath = Path.Combine(options.OutputDirectory, $"{safeOutName}.vi.md");

                var res = await Task.Run(() => pipeline.ExecuteDetailedAsync(
                    mergedBuilder.ToString(),
                    safeOutName,
                    options,
                    AppendLogThreadSafe,
                    (done, total) => UpdateProgressThreadSafe((double)done / Math.Max(1, total) * 100.0),
                    (completedChapter, usageSoFar) => StreamCompletedChapterToUiThreadSafe(completedChapter, usageSoFar),
                    UpdateWorkspaceRowCheckpointThreadSafe,
                    _cts.Token));

                foreach (var f in FileQueue) f.Status = "Hoàn tất";

                combinedChapters.AddRange(res.Chapters);
                combinedUsage.Accumulate(res.Report.ApiUsage);
                combinedIssues.AddRange(res.Report.Issues);
                combinedNovelParts.Add(res.FinalNovelMarkdown);
                totalProcessedChapters = res.Report.TotalChaptersProcessed;
                totalSkipped = res.Report.SkippedDuplicateChapters;
                _lastOutputNovelPath = res.Paths.NovelViMarkdownPath;
            }
            else
            {
                for (int i = 0; i < FileQueue.Count; i++)
                {
                    var fileItem = FileQueue[i];
                    fileItem.Status = "Đang dịch...";
                    string raw = await File.ReadAllTextAsync(fileItem.FilePath, Encoding.UTF8, _cts.Token);
                    string outName = SanitizeFileName(Path.GetFileNameWithoutExtension(fileItem.FileName) + rangeSuffix);
                    _lastOutputNovelPath = Path.Combine(options.OutputDirectory, $"{outName}.vi.md");

                    int fileIdx = i;
                    int fileTotal = FileQueue.Count;

                    var res = await Task.Run(() => pipeline.ExecuteDetailedAsync(
                        raw,
                        outName,
                        options,
                        AppendLogThreadSafe,
                        (done, total) =>
                        {
                            double basePct = (double)fileIdx / fileTotal * 100.0;
                            double slicePct = (double)done / Math.Max(1, total) * (100.0 / fileTotal);
                            UpdateProgressThreadSafe(basePct + slicePct);
                        },
                        (completedChapter, usageSoFar) => StreamCompletedChapterToUiThreadSafe(completedChapter, usageSoFar),
                        UpdateWorkspaceRowCheckpointThreadSafe,
                        _cts.Token));

                    fileItem.Status = "Hoàn tất";
                    combinedChapters.AddRange(res.Chapters);
                    combinedUsage.Accumulate(res.Report.ApiUsage);
                    combinedIssues.AddRange(res.Report.Issues);
                    if (!string.IsNullOrWhiteSpace(res.FinalNovelMarkdown))
                        combinedNovelParts.Add(res.FinalNovelMarkdown);
                    totalProcessedChapters += res.Report.TotalChaptersProcessed;
                    totalSkipped += res.Report.SkippedDuplicateChapters;
                    _lastOutputNovelPath = res.Paths.NovelViMarkdownPath;
                }
            }

            ReloadCharacterAndStorylineStores();
            await RefreshChapterWorkspaceAsync();
            PopulateFinalQaAndSummary(combinedChapters, combinedUsage, combinedIssues, string.Join("\r\n\r\n", combinedNovelParts), totalProcessedChapters);
            ProgressPercent = 100;
            StatusText = $"Hoàn tất! Đã xuất bản dịch truyện chuẩn văn học tại: {_lastOutputNovelPath}";
        }
        catch (OperationCanceledException)
        {
            ReloadCharacterAndStorylineStores();
            await RefreshChapterWorkspaceAsync();
            QaStatusMetric = "ĐÃ LƯU TẠM AN TOÀN";
            QaStatusColorHex = "#F59E0B";
            StatusText = "Đã tạm dừng! Các chương đã xong và phần đang dịch dở đều ĐÃ LƯU TẠM an toàn ở Tab '📑 Quản Lý Chương'.";
            AppendLog("[ĐÃ LƯU TẠM AN TOÀN] Toàn bộ chương hoàn thành & phần đang dở đã được ghi xuống đĩa.");
            foreach (var f in FileQueue.Where(x => x.Status.StartsWith("Đang")))
                f.Status = "Đã lưu tạm";
        }
        catch (Exception ex)
        {
            ReloadCharacterAndStorylineStores();
            await RefreshChapterWorkspaceAsync();
            QaStatusMetric = "CÓ CHƯƠNG LỖI/TẠM DỪNG";
            QaStatusColorHex = "#F59E0B";
            string savedNote = "\n\n✅ Toàn bộ các chương đã xong & phần đang dở đã được lưu vào bảng '📑 Quản Lý Chương & Kiểm Mạch'. Bạn có thể tick chọn hoặc nhập danh sách chương rồi bấm '🔁 Dịch lại' để dịch tiếp!";

            StatusText = $"Tạm dừng: {ex.Message}";
            AppendLog($"[TẠM DỪNG] {ex.Message}");
            MessageBox.Show(ex.Message + savedNote, "Thông báo tiến trình & Lưu tạm", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void UpdateWorkspaceRowCheckpointThreadSafe(ChapterCheckpointRecord record)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_workspaceRowByHash.TryGetValue(record.SourceContentHash, out var row))
            {
                row.ApplyCheckpoint(record);
                row.IsSelected = false;
                UpdateWorkspaceSummaryCounts();
                ApplyWorkspaceChapterFilter();
            }
        });
    }

    private void AppendChapterToLiveCollections(TranslatedChapter chapter)
    {
        _liveChapterCounter++;
        _liveAccumulatedChapters.Add(chapter);

        foreach (var q in chapter.HighlightQuotes)
        {
            _allHighlightQuotes.Add(new HighlightQuoteRow
            {
                Rank = _allHighlightQuotes.Count + 1,
                ChapterTitle = chapter.ChapterTitleVi,
                Speaker = string.IsNullOrWhiteSpace(q.Speaker) ? "Lời dẫn" : q.Speaker,
                Score = q.Score,
                Category = q.Category,
                QuoteVi = q.QuoteVi,
                SourceCn = q.SourceCn
            });
        }
        _allHighlightQuotes.Sort((a, b) => b.Score.CompareTo(a.Score));
        RefreshHighlightFilter();
    }

    private void StreamCompletedChapterToUiThreadSafe(TranslatedChapter chapter, ApiUsageStats usageSoFar)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            AppendChapterToLiveCollections(chapter);
            ReloadCharacterAndStorylineStores();
            FinalNovelPreview = NovelTranslationPipeline.ComposeCleanNovelMarkdown(_liveAccumulatedChapters);
            ChaptersProcessedMetric = $"{_liveChapterCounter} chương (Đã lưu)";
            HighlightQuotesMetric = $"{_allHighlightQuotes.Count} câu đắt";
            if (!string.IsNullOrWhiteSpace(usageSoFar.LastActiveProviderSummary))
                ActiveModelMetric = usageSoFar.LastActiveProviderSummary;
        });
    }

    private void PopulateFinalQaAndSummary(
        List<TranslatedChapter> chapters,
        ApiUsageStats usage,
        List<QaIssue> issues,
        string finalNovelMarkdown,
        int processedCount)
    {
        FinalNovelPreview = finalNovelMarkdown;
        QaIssues.Clear();
        foreach (var issue in issues)
        {
            QaIssues.Add(new QaIssueRow
            {
                Severity = issue.Severity,
                RuleCode = issue.RuleCode,
                Message = issue.Message,
                AffectedCount = issue.AffectedCount
            });
        }

        DetectedEntities.Clear();
        foreach (var ent in chapters.SelectMany(c => c.NewEntities).Where(e => !string.IsNullOrWhiteSpace(e.Cn)).DistinctBy(e => e.Cn))
        {
            DetectedEntities.Add(ent);
        }

        ChaptersProcessedMetric = $"{processedCount}/{Math.Max(processedCount, _allWorkspaceChapters.Count)} chương";
        HighlightQuotesMetric = $"{_allHighlightQuotes.Count} câu đắt";
        CharactersCountMetric = $"{CharacterRegistryRows.Count:N0} nhân vật";
        ActiveModelMetric = string.IsNullOrWhiteSpace(usage.LastActiveProviderSummary)
            ? (IsDryRunMode ? "Dry-Run Mock" : "Hoàn tất từ Cache")
            : usage.LastActiveProviderSummary;

        bool hasError = issues.Any(i => i.Severity == QaSeverity.Error);
        bool hasContinuityWarn = _allWorkspaceChapters.Any(c => c.HasContinuityWarning);
        QaStatusMetric = hasError ? "CÓ LỖI QA" : (hasContinuityWarn ? "CẦN XEM CẢNH BÁO MẠCH" : "ĐẠT CHUẨN & KHỚP MẠCH");
        QaStatusColorHex = hasError ? "#DC2626" : (hasContinuityWarn ? "#F59E0B" : "#10B981");
    }

    private void UpdateAccountHealthThreadSafe(IReadOnlyList<KeyRuntimeStatusSnapshot> snapshots)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            AccountHealthStatuses.Clear();
            foreach (var s in snapshots)
                AccountHealthStatuses.Add(s);
        });
    }

    private void RefreshHighlightFilter()
    {
        FilteredHighlightQuotes.Clear();
        IEnumerable<HighlightQuoteRow> query = _allHighlightQuotes;

        if (OnlyHighScoreQuotes)
            query = query.Where(q => q.Score >= 8);

        if (!string.IsNullOrWhiteSpace(HighlightSearchQuery))
        {
            var kw = HighlightSearchQuery.Trim();
            query = query.Where(q =>
                q.QuoteVi.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                q.Speaker.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                q.Category.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                q.ChapterTitle.Contains(kw, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var item in query)
            FilteredHighlightQuotes.Add(item);
    }

    private TranslationOptions BuildCurrentOptions()
    {
        var pool = ProviderSlots.Select(s => s.ToModel()).ToList();
        var firstDs = pool.FirstOrDefault(p => p.Provider == AiProviderKind.DeepSeekOfficial);

        return new TranslationOptions
        {
            ApiKey = firstDs?.ApiKeys.FirstOrDefault() ?? string.Empty,
            BaseUrl = firstDs?.BaseUrl ?? "https://api.deepseek.com",
            Model = firstDs?.Model ?? "deepseek-chat",
            UseMultiProviderPool = true,
            ProviderPool = pool,
            UseLightweightTagMode = UseLightweightTagMode,
            UseCompactDnaKernelForFreeApis = UseCompactDnaKernel,
            AutoCascadeSiblingModelsOnSameKey = AutoCascadeSiblingModelsOnSameKey,
            EnableLivingMemory = EnableLivingMemory,
            CharacterRegistryMarkdownPath = GetEffectiveCharacterMdPath(),
            StorylineMarkdownPath = GetEffectiveStorylineMdPath(),
            DnaFilePath = DnaFilePath,
            OutputDirectory = OutputDirectory,
            LedgerFilePath = Path.Combine(OutputDirectory, "translated_ledger.json"),
            ChapterCacheDirectory = GetCacheDirectory(),
            StartChapterNumber = StartChapterFilter > 0 ? StartChapterFilter : null,
            EndChapterNumber = EndChapterFilter > 0 ? EndChapterFilter : null,
            TargetChaptersSpec = TargetChaptersInput.Trim(),
            Series = SelectedSeries,
            Mode = SelectedMode,
            ChaptersPerRequest = ChaptersPerRequest,
            MaxSourceCharsPerChunk = MaxCharsPerChunk,
            SkipAlreadyTranslatedChapters = SkipTranslatedChapters,
            EnableDeepSeekWebSearch = EnableWebSearch
        };
    }

    private void LoadSettings()
    {
        TranslationOptions opts = new();
        if (File.Exists(_configPath))
        {
            try
            {
                var jsonOpts = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    Converters = { new JsonStringEnumConverter() }
                };
                var loaded = JsonSerializer.Deserialize<TranslationOptions>(File.ReadAllText(_configPath), jsonOpts);
                if (loaded is not null)
                    opts = loaded;
            }
            catch
            {
                // Dùng mặc định nếu lỗi JSON
            }
        }

        var envDsKey = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
        var legacyKey = !string.IsNullOrWhiteSpace(opts.ApiKey) ? opts.ApiKey : envDsKey;

        DnaFilePath = Path.IsPathRooted(opts.DnaFilePath)
            ? opts.DnaFilePath
            : Path.Combine(_workspaceRoot, opts.DnaFilePath);
        OutputDirectory = Path.IsPathRooted(opts.OutputDirectory)
            ? opts.OutputDirectory
            : Path.Combine(_workspaceRoot, opts.OutputDirectory);
        CharacterRegistryFilePath = opts.CharacterRegistryMarkdownPath ?? string.Empty;
        StorylineFilePath = opts.StorylineMarkdownPath ?? string.Empty;
        SelectedSeries = opts.Series;
        SelectedMode = opts.Mode;
        ChaptersPerRequest = opts.ChaptersPerRequest is >= 1 and <= 8 ? opts.ChaptersPerRequest : 5;
        // Nâng cấp tự động cấu hình cũ (2000 chữ dành cho Groq) lên 5500 chữ để Gemini không bao giờ cắt đôi 1 chương tốn gấp đôi RPD!
        MaxCharsPerChunk = opts.MaxSourceCharsPerChunk is > 2000 and <= 12000 ? opts.MaxSourceCharsPerChunk : 5500;
        StartChapterFilter = opts.StartChapterNumber ?? 0;
        EndChapterFilter = opts.EndChapterNumber ?? 0;
        TargetChaptersInput = opts.TargetChaptersSpec ?? string.Empty;
        SkipTranslatedChapters = opts.SkipAlreadyTranslatedChapters;
        UseLightweightTagMode = opts.UseLightweightTagMode;
        UseCompactDnaKernel = opts.UseCompactDnaKernelForFreeApis;
        AutoCascadeSiblingModelsOnSameKey = opts.AutoCascadeSiblingModelsOnSameKey;
        EnableLivingMemory = opts.EnableLivingMemory;
        EnableWebSearch = opts.EnableDeepSeekWebSearch;

        ProviderSlots.Clear();
        var poolSource = opts.ProviderPool.Count > 0
            ? opts.ProviderPool
            : ProviderEndpointSlot.CreateDefaultTier1Pool(legacyKey);

        if (poolSource.All(p => p.Provider != AiProviderKind.NvidiaNimFree))
        {
            int insertPos = poolSource.Count >= 1 ? 1 : 0;
            poolSource.Insert(insertPos, ProviderEndpointSlot.CreateDefaultNvidiaNimSlot());
        }

        for (int i = 0; i < poolSource.Count; i++)
            ProviderSlots.Add(ProviderSlotViewModel.FromModel(poolSource[i], i + 1));

        WireProviderSlotPropertyNotifications();
    }

    public void SaveSettings(bool silent = false)
    {
        try
        {
            var opts = BuildCurrentOptions();
            var jsonOpts = new JsonSerializerOptions
            {
                WriteIndented = true,
                Converters = { new JsonStringEnumConverter() }
            };
            File.WriteAllText(_configPath, JsonSerializer.Serialize(opts, jsonOpts), Encoding.UTF8);
            OnPropertyChanged(nameof(PoolSummaryBadge));
            RefreshPreviewAccountHealthList();
            if (!silent)
                StatusText = $"Đã lưu dàn tài khoản API Keys & cấu hình vào {_configPath}";
        }
        catch (Exception ex)
        {
            if (!silent)
                StatusText = $"Không thể lưu cấu hình: {ex.Message}";
        }
    }

    private void OpenOutputFolder()
    {
        Directory.CreateDirectory(OutputDirectory);
        if (!string.IsNullOrWhiteSpace(_lastOutputNovelPath) && File.Exists(_lastOutputNovelPath))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Path.GetFullPath(_lastOutputNovelPath)}\"")
            {
                UseShellExecute = true
            });
        }
        else
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Path.GetFullPath(OutputDirectory)}\"")
            {
                UseShellExecute = true
            });
        }
    }

    private void AppendLogThreadSafe(string message)
    {
        Application.Current?.Dispatcher.InvokeAsync(() => AppendLog(message));
    }

    private void AppendLog(string message)
    {
        if (LiveLogs.Count > 400)
            LiveLogs.RemoveAt(0);
        LiveLogs.Add($"[{DateTime.Now:HH:mm:ss}] {message}");
        StatusText = message;
    }

    private void UpdateProgressThreadSafe(double pct)
    {
        Application.Current?.Dispatcher.InvokeAsync(() => ProgressPercent = Math.Clamp(pct, 0, 100));
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        return name.Trim();
    }

    private static string ResolveWorkspaceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LangKinhHuKhong.Translate.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LangKinhHuKhong.Translate.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        return Directory.GetCurrentDirectory();
    }
}
