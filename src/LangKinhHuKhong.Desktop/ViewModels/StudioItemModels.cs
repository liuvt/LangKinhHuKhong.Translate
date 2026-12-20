using System.Collections.ObjectModel;
using LangKinhHuKhong.Desktop.Engine.AiClient;
using LangKinhHuKhong.Desktop.Engine.Models;

namespace LangKinhHuKhong.Desktop.ViewModels;

public sealed class ProviderSlotViewModel : ObservableObject
{
    private int _priorityOrder;
    private bool _enabled = true;
    private string _displayName = string.Empty;
    private string _baseUrl = string.Empty;
    private string _model = string.Empty;
    private string _rawApiKeysText = string.Empty;
    private int _sameModelCooldownSeconds = 12;
    private int _pacingDelayMs = 2500;

    public AiProviderKind Provider { get; init; }
    public ObservableCollection<string> SuggestedModels { get; } = [];

    public int PriorityOrder
    {
        get => _priorityOrder;
        set => SetProperty(ref _priorityOrder, value);
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetProperty(ref _enabled, value))
                OnPropertyChanged(nameof(KeyCountBadge));
        }
    }

    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public string BaseUrl
    {
        get => _baseUrl;
        set => SetProperty(ref _baseUrl, value);
    }

    public string Model
    {
        get => _model;
        set => SetProperty(ref _model, value);
    }

    /// <summary>
    /// Chuỗi nhiều API Key (mỗi dòng 1 Key hoặc cách nhau dấu phẩy).
    /// </summary>
    public string RawApiKeysText
    {
        get => _rawApiKeysText;
        set
        {
            if (SetProperty(ref _rawApiKeysText, value))
                OnPropertyChanged(nameof(KeyCountBadge));
        }
    }

    public int SameModelCooldownSeconds
    {
        get => _sameModelCooldownSeconds;
        set => SetProperty(ref _sameModelCooldownSeconds, Math.Clamp(value, 2, 120));
    }

    public int PacingDelayMs
    {
        get => _pacingDelayMs;
        set => SetProperty(ref _pacingDelayMs, Math.Clamp(value, 0, 30000));
    }

    public int ParsedKeyCount => MultiProviderPoolClient.SplitKeys(RawApiKeysText).Count;

    public string KeyCountBadge => !Enabled
        ? "Đang tắt"
        : Provider == AiProviderKind.CustomColabOrLocal && ParsedKeyCount == 0
            ? "Không cần Key"
            : $"{ParsedKeyCount} Key";

    public ProviderEndpointSlot ToModel()
    {
        return new ProviderEndpointSlot
        {
            Provider = Provider,
            DisplayName = DisplayName,
            Enabled = Enabled,
            BaseUrl = BaseUrl.Trim(),
            Model = Model.Trim(),
            ApiKeys = MultiProviderPoolClient.SplitKeys(RawApiKeysText),
            SameModelCooldownSeconds = SameModelCooldownSeconds,
            PacingDelayMs = PacingDelayMs
        };
    }

    public static ProviderSlotViewModel FromModel(ProviderEndpointSlot slot, int order)
    {
        var vm = new ProviderSlotViewModel
        {
            Provider = slot.Provider,
            PriorityOrder = order,
            DisplayName = slot.DisplayName,
            Enabled = slot.Enabled,
            BaseUrl = slot.BaseUrl,
            Model = UpgradeRetiredModelSlug(slot.Provider, slot.Model),
            RawApiKeysText = string.Join(Environment.NewLine, slot.ApiKeys),
            SameModelCooldownSeconds = slot.SameModelCooldownSeconds,
            PacingDelayMs = slot.PacingDelayMs
        };

        foreach (var preset in GetDefaultSuggestions(slot.Provider))
            vm.SuggestedModels.Add(preset);

        if (!string.IsNullOrWhiteSpace(vm.Model) && !vm.SuggestedModels.Contains(vm.Model))
            vm.SuggestedModels.Insert(0, vm.Model);

        return vm;
    }

    private static string UpgradeRetiredModelSlug(AiProviderKind provider, string model)
    {
        var trimmed = model?.Trim() ?? string.Empty;
        return provider switch
        {
            AiProviderKind.GoogleGeminiFree when trimmed.Equals("gemini-2.5-flash", StringComparison.OrdinalIgnoreCase)
                => "gemini-3.8-flash",
            AiProviderKind.OpenRouterFree when trimmed.Equals("deepseek/deepseek-chat-v3-0324:free", StringComparison.OrdinalIgnoreCase)
                => "openrouter/free",
            AiProviderKind.GroqQwenFree when trimmed.Equals("qwen/qwen3-32b", StringComparison.OrdinalIgnoreCase)
                => "qwen/qwen3.8-27b",
            _ => trimmed
        };
    }

    private static IReadOnlyList<string> GetDefaultSuggestions(AiProviderKind provider) => provider switch
    {
        AiProviderKind.GoogleGeminiFree => ["gemini-3.8-flash", "gemini-3.6-flash", "gemini-3.5-flash-lite", "gemma-4-31b-it", "gemini-flash-latest"],
        AiProviderKind.NvidiaNimFree => ["deepseek-ai/deepseek-v4.1-flash", "qwen/qwen3-235b-a22b", "qwen/qwen4-35b-a3b", "deepseek-ai/deepseek-r1-0528"],
        AiProviderKind.OpenRouterFree => ["openrouter/free", "qwen/qwen3.8-27b:free", "google/gemma-4-31b-it:free"],
        AiProviderKind.GroqQwenFree => ["qwen/qwen3.8-27b", "openai/gpt-oss-120b", "llama-3.3-70b-versatile"],
        AiProviderKind.DeepSeekOfficial => ["deepseek-flash", "deepseek-chat", "deepseek-v4-pro"],
        _ => ["qwen2.5:14b", "qwen3:14b"]
    };
}

public sealed class QueuedFileItem : ObservableObject
{
    private string _status = "Chờ dịch";
    private int _orderIndex;

    public int OrderIndex
    {
        get => _orderIndex;
        set => SetProperty(ref _orderIndex, value);
    }

    public string FilePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public int CharCount { get; init; }
    public int DetectedChapterCount { get; init; }
    public string ChapterSummary { get; init; } = string.Empty;

    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }
}

public sealed class HighlightQuoteRow
{
    public int Rank { get; init; }
    public string ChapterTitle { get; init; } = string.Empty;
    public string Speaker { get; init; } = string.Empty;
    public int Score { get; init; }
    public string ScoreBadge => $"{Score}/10";
    public string ScoreColorHex => Score >= 9 ? "#EF4444" : Score >= 7 ? "#F59E0B" : "#3B82F6";
    public string Category { get; init; } = string.Empty;
    public string QuoteVi { get; init; } = string.Empty;
    public string SourceCn { get; init; } = string.Empty;
}

public sealed class QaIssueRow
{
    public QaSeverity Severity { get; init; }
    public string SeverityLabel => Severity switch
    {
        QaSeverity.Error => "LỖI CHẶN",
        QaSeverity.Warning => "CẢNH BÁO",
        _ => "THÔNG TIN"
    };
    public string BadgeColorHex => Severity switch
    {
        QaSeverity.Error => "#DC2626",
        QaSeverity.Warning => "#D97706",
        _ => "#0284C7"
    };
    public string RuleCode { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public int AffectedCount { get; init; }
}

public sealed class CharacterRegistryRow
{
    public string SourceCnDisplay { get; init; } = string.Empty;
    public string LockedVi { get; init; } = string.Empty;
    public int TotalMentions { get; init; }
    public string MentionBadge => $"Gọi: {TotalMentions:N0} lần";
    public string ChapterSpan { get; init; } = string.Empty;
    public string RoleAndPronounNote { get; init; } = string.Empty;
    public string TypoWarningNote { get; init; } = string.Empty;
    public bool HasTypoWarning => !string.IsNullOrWhiteSpace(TypoWarningNote);
    public string BorderColorHex => HasTypoWarning ? "#F59E0B" : "#334155";
}

public enum ChapterFilterKind
{
    TatCa,
    DaHoanThanh,
    LuuTamDangDo,
    LoiHoacCanhBaoMach,
    ChuaHoanThanh
}

public sealed class ChapterWorkspaceRow : ObservableObject
{
    private bool _isSelected;
    private ChapterTranslationStatus _status;
    private string _displayTitle = string.Empty;
    private int _translatedViChars;
    private int _completedChunkCount;
    private int _totalChunks = 1;
    private string _continuityBadge = "—";
    private bool _hasContinuityWarning;
    private string _detailNote = string.Empty;
    private string _previewTranslatedText = string.Empty;

    public int SequenceOrder { get; init; }
    public int? ChapterNumber { get; init; }
    public string RawHeader { get; init; } = string.Empty;
    public string SourceContentHash { get; init; } = string.Empty;
    public int SourceCharCount { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public ChapterTranslationStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusBadge));
                OnPropertyChanged(nameof(StatusColorHex));
            }
        }
    }

    public string DisplayTitle
    {
        get => _displayTitle;
        set => SetProperty(ref _displayTitle, value);
    }

    public int TranslatedViChars
    {
        get => _translatedViChars;
        set => SetProperty(ref _translatedViChars, value);
    }

    public int CompletedChunkCount
    {
        get => _completedChunkCount;
        set
        {
            if (SetProperty(ref _completedChunkCount, value))
                OnPropertyChanged(nameof(StatusBadge));
        }
    }

    public int TotalChunks
    {
        get => _totalChunks;
        set
        {
            if (SetProperty(ref _totalChunks, value))
                OnPropertyChanged(nameof(StatusBadge));
        }
    }

    public string ContinuityBadge
    {
        get => _continuityBadge;
        set => SetProperty(ref _continuityBadge, value);
    }

    public bool HasContinuityWarning
    {
        get => _hasContinuityWarning;
        set
        {
            if (SetProperty(ref _hasContinuityWarning, value))
                OnPropertyChanged(nameof(ContinuityColorHex));
        }
    }

    public string ContinuityColorHex => HasContinuityWarning
        ? "#F59E0B"
        : ContinuityBadge.StartsWith('✅')
            ? "#10B981"
            : "#64748B";

    public string DetailNote
    {
        get => _detailNote;
        set => SetProperty(ref _detailNote, value);
    }

    public string PreviewTranslatedText
    {
        get => _previewTranslatedText;
        set => SetProperty(ref _previewTranslatedText, value);
    }

    public string StatusBadge => Status switch
    {
        ChapterTranslationStatus.Completed => "🟢 Hoàn thành",
        ChapterTranslationStatus.PartialDraft => $"🟡 Lưu tạm ({CompletedChunkCount}/{Math.Max(1, TotalChunks)})",
        ChapterTranslationStatus.FailedOrSuspect => "🔴 Lỗi / Thiếu chữ",
        _ => "⚪ Chưa dịch"
    };

    public string StatusColorHex => Status switch
    {
        ChapterTranslationStatus.Completed => "#059669",
        ChapterTranslationStatus.PartialDraft => "#D97706",
        ChapterTranslationStatus.FailedOrSuspect => "#DC2626",
        _ => "#475569"
    };

    public void ApplyCheckpoint(ChapterCheckpointRecord record)
    {
        Status = record.Status;
        CompletedChunkCount = record.CompletedChunks.Count;
        TotalChunks = Math.Max(1, record.TotalChunks);
        TranslatedViChars = record.TranslatedViCharCount;
        HasContinuityWarning = record.HasContinuityWarning;
        ContinuityBadge = string.IsNullOrWhiteSpace(record.ContinuityNote)
            ? (record.Status == ChapterTranslationStatus.Completed ? "✅ Đã lưu Cache" : "—")
            : (record.HasContinuityWarning ? "⚠️ Cảnh báo mạch" : "✅ Khớp mạch");

        if (record.FinalChapter is { Paragraphs.Count: > 0 } fin)
        {
            DisplayTitle = string.IsNullOrWhiteSpace(fin.ChapterTitleVi) ? RawHeader : fin.ChapterTitleVi;
            PreviewTranslatedText = string.Join("\r\n\r\n", fin.Paragraphs);
            DetailNote = !string.IsNullOrWhiteSpace(record.LastErrorMessage)
                ? record.LastErrorMessage
                : (!string.IsNullOrWhiteSpace(record.ContinuityNote)
                    ? record.ContinuityNote
                    : $"{fin.Paragraphs.Count} đoạn văn • {fin.HighlightQuotes.Count} câu đắt • {TranslatedViChars:N0} ký tự Việt");
        }
        else if (record.Status == ChapterTranslationStatus.PartialDraft && record.CompletedChunks.Count > 0)
        {
            var draftTitle = record.CompletedChunks
                .OrderBy(k => k.Key)
                .Select(k => k.Value.ChapterTitleVi)
                .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
            DisplayTitle = string.IsNullOrWhiteSpace(draftTitle) ? RawHeader : $"[Bản lưu tạm] {draftTitle}";
            var draftParas = record.CompletedChunks
                .OrderBy(k => k.Key)
                .SelectMany(k => k.Value.Paragraphs);
            PreviewTranslatedText = string.Join("\r\n\r\n", draftParas);
            DetailNote = string.IsNullOrWhiteSpace(record.LastErrorMessage)
                ? $"Đã lưu tạm {record.CompletedChunks.Count}/{TotalChunks} phần — tích chọn hoặc nhập mã chương và bấm '🔁 Dịch lại'."
                : record.LastErrorMessage;
        }
        else
        {
            DisplayTitle = RawHeader;
            PreviewTranslatedText = record.Status == ChapterTranslationStatus.FailedOrSuspect
                ? $"[CHƯƠNG LỖI CẦN DỊCH LẠI]\r\nLý do: {record.LastErrorMessage}"
                : "[Chương này chưa được dịch. Tích chọn (hoặc nhập #chương) rồi bấm '🔁 Dịch lại', hoặc bấm '▶ BẮT ĐẦU DỊCH CUỐN CHIẾU'.]";
            DetailNote = string.IsNullOrWhiteSpace(record.LastErrorMessage)
                ? $"{SourceCharCount:N0} chữ gốc tiếng Trung"
                : record.LastErrorMessage;
        }
    }
}
