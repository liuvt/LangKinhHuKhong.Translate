using System.Text.Json;
using System.Text.Json.Serialization;

namespace LangKinhHuKhong.Desktop.Engine.Models;

[JsonConverter(typeof(ResilientTranslationModeJsonConverter))]
public enum TranslationMode
{
    DichTruyenChu,
    BienTapMuotVan,
    SangTacTheoDna
}

public sealed class ResilientTranslationModeJsonConverter : JsonConverter<TranslationMode>
{
    public override TranslationMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var raw = reader.GetString();
            if (!string.IsNullOrWhiteSpace(raw) && Enum.TryParse<TranslationMode>(raw, ignoreCase: true, out var parsed))
                return parsed;
            return TranslationMode.DichTruyenChu;
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num) && Enum.IsDefined(typeof(TranslationMode), num))
            return (TranslationMode)num;

        return TranslationMode.DichTruyenChu;
    }

    public override void Write(Utf8JsonWriter writer, TranslationMode value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

[JsonConverter(typeof(ResilientSeriesProfileJsonConverter))]
public enum SeriesProfile
{
    /// <summary>
    /// Truyện độc lập bất kỳ (Đô thị, Tiên hiệp, Huyền huyễn, Ngôn tình...):
    /// Áp dụng văn phong dịch văn học mượt mà & Sổ Nhân Vật/Mạch Truyện riêng của bộ truyện.
    /// </summary>
    Generic,

    /// <summary>
    /// Bộ truyện Cao Dương: Kích hoạt thêm bảng khóa cứng Già Diệp, Đại Yến, Thức Phá Thiên, Yến Vô Song, Võ Chiếu...
    /// </summary>
    CaoDuong
}

public sealed class ResilientSeriesProfileJsonConverter : JsonConverter<SeriesProfile>
{
    public override SeriesProfile Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var raw = reader.GetString();
            if (!string.IsNullOrWhiteSpace(raw) && Enum.TryParse<SeriesProfile>(raw, ignoreCase: true, out var parsed))
                return parsed;
            return SeriesProfile.Generic;
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num) && Enum.IsDefined(typeof(SeriesProfile), num))
            return (SeriesProfile)num;

        return SeriesProfile.Generic;
    }

    public override void Write(Utf8JsonWriter writer, SeriesProfile value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

[JsonConverter(typeof(ResilientAiProviderKindJsonConverter))]
public enum AiProviderKind
{
    GoogleGeminiFree,
    NvidiaNimFree,
    OpenRouterFree,
    GroqQwenFree,
    DeepSeekOfficial,
    CustomColabOrLocal
}

public sealed class ResilientAiProviderKindJsonConverter : JsonConverter<AiProviderKind>
{
    public override AiProviderKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var raw = reader.GetString();
            if (!string.IsNullOrWhiteSpace(raw) && Enum.TryParse<AiProviderKind>(raw, ignoreCase: true, out var parsed))
                return parsed;
            return AiProviderKind.CustomColabOrLocal;
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num) && Enum.IsDefined(typeof(AiProviderKind), num))
            return (AiProviderKind)num;

        return AiProviderKind.CustomColabOrLocal;
    }

    public override void Write(Utf8JsonWriter writer, AiProviderKind value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

public sealed class ProviderEndpointSlot
{
    [JsonConverter(typeof(ResilientAiProviderKindJsonConverter))]
    public AiProviderKind Provider { get; set; } = AiProviderKind.GoogleGeminiFree;
    public string DisplayName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public string BaseUrl { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public List<string> ApiKeys { get; set; } = [];
    public int SameModelCooldownSeconds { get; set; } = 15;
    public int PacingDelayMs { get; set; } = 2500;

    public static ProviderEndpointSlot CreateDefaultNvidiaNimSlot() => new()
    {
        Provider = AiProviderKind.NvidiaNimFree,
        DisplayName = "2. NVIDIA NIM Free (build.nvidia.com - 40 RPM DeepSeek/Qwen)",
        Enabled = true,
        BaseUrl = "https://integrate.api.nvidia.com/v1",
        Model = "deepseek-ai/deepseek-v4.1-flash",
        ApiKeys = [],
        SameModelCooldownSeconds = 10,
        PacingDelayMs = 1600
    };

    public static List<ProviderEndpointSlot> CreateDefaultTier1Pool(string? existingDeepSeekKey = null)
    {
        return
        [
            new ProviderEndpointSlot
            {
                Provider = AiProviderKind.GoogleGeminiFree,
                DisplayName = "1. Google Gemini Free (AI Studio - Đa bể Flash/Lite/Gemma)",
                Enabled = true,
                BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
                Model = "gemini-3.8-flash",
                ApiKeys = [],
                SameModelCooldownSeconds = 20,
                PacingDelayMs = 4000
            },
            CreateDefaultNvidiaNimSlot(),
            new ProviderEndpointSlot
            {
                Provider = AiProviderKind.OpenRouterFree,
                DisplayName = "3. OpenRouter (:free - Dự phòng, tắt mặc định)",
                Enabled = false,
                BaseUrl = "https://openrouter.ai/api/v1",
                Model = "openrouter/free",
                ApiKeys = [],
                SameModelCooldownSeconds = 12,
                PacingDelayMs = 3000
            },
            new ProviderEndpointSlot
            {
                Provider = AiProviderKind.GroqQwenFree,
                DisplayName = "4. Groq Cloud Free (Giới hạn 6k TPM - tắt mặc định)",
                Enabled = false,
                BaseUrl = "https://api.groq.com/openai/v1",
                Model = "qwen/qwen3.8-27b",
                ApiKeys = [],
                SameModelCooldownSeconds = 20,
                PacingDelayMs = 4500
            },
            new ProviderEndpointSlot
            {
                Provider = AiProviderKind.DeepSeekOfficial,
                DisplayName = "5. DeepSeek Official (Trả phí Pay-as-you-go)",
                Enabled = !string.IsNullOrWhiteSpace(existingDeepSeekKey),
                BaseUrl = "https://api.deepseek.com",
                Model = "deepseek-chat",
                ApiKeys = string.IsNullOrWhiteSpace(existingDeepSeekKey) ? [] : [existingDeepSeekKey.Trim()],
                SameModelCooldownSeconds = 5,
                PacingDelayMs = 400
            },
            new ProviderEndpointSlot
            {
                Provider = AiProviderKind.CustomColabOrLocal,
                DisplayName = "6. Custom SiliconFlow / ModelScope / Ollama URL",
                Enabled = false,
                BaseUrl = "http://localhost:11434/v1",
                Model = "qwen2.5:14b",
                ApiKeys = ["ollama"],
                SameModelCooldownSeconds = 5,
                PacingDelayMs = 200
            }
        ];
    }
}

public sealed class KeyRuntimeStatusSnapshot
{
    public string ProviderName { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public int KeyNumber { get; init; }
    public string MaskedKey { get; init; } = string.Empty;
    public string StateLabel { get; init; } = "Sẵn sàng";
    public string StateColorHex { get; init; } = "#10B981";
    public int CompletedChunks { get; init; }
    public string LastErrorNote { get; init; } = string.Empty;
}

public sealed class TranslationOptions
{
    public string ApiKey { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string Model { get; set; } = "deepseek-chat";

    public List<ProviderEndpointSlot> ProviderPool { get; set; } = [];
    public bool UseMultiProviderPool { get; set; } = true;
    public bool UseLightweightTagMode { get; set; } = true;
    public bool UseCompactDnaKernelForFreeApis { get; set; } = true;
    public bool AutoCascadeSiblingModelsOnSameKey { get; set; } = true;

    public bool EnableLivingMemory { get; set; } = true;
    public string CharacterRegistryMarkdownPath { get; set; } = string.Empty;
    public string StorylineMarkdownPath { get; set; } = string.Empty;

    public string DnaFilePath { get; set; } = Path.Combine("dna", "DNA_STYLE_DOC_SI_V1.2.md");
    public string LedgerFilePath { get; set; } = Path.Combine("output", "translated_ledger.json");
    public string ChapterCacheDirectory { get; set; } = Path.Combine("output", "chapters_cache");
    public string OutputDirectory { get; set; } = "output";

    public int? StartChapterNumber { get; set; }
    public int? EndChapterNumber { get; set; }

    /// <summary>
    /// Biểu thức danh sách chương cần dịch / dịch lại (VD: "#4, #8, #9-#15, #50").
    /// </summary>
    public string TargetChaptersSpec { get; set; } = string.Empty;

    [JsonIgnore]
    public HashSet<string> TargetedChapterHashes { get; set; } = [];

    [JsonIgnore]
    public bool ForceRetranslateTargetedChapters { get; set; }

    [JsonConverter(typeof(ResilientTranslationModeJsonConverter))]
    public TranslationMode Mode { get; set; } = TranslationMode.DichTruyenChu;

    [JsonConverter(typeof(ResilientSeriesProfileJsonConverter))]
    public SeriesProfile Series { get; set; } = SeriesProfile.Generic;
    public string DefaultIntensity { get; set; } = "3/5";

    /// <summary>
    /// Số chương gộp chung vào 1 lần gọi API (1 - 5 chương/request).
    /// Gemini giới hạn gắt ở RPD (Request/ngày) nhưng dư dả 250k TPM & 32k Output:
    /// Gộp 3-4 chương/request giúp tăng gấp 6-8 lần số chương dịch được mỗi ngày trên cùng 1 Key!
    /// </summary>
    public int ChaptersPerRequest { get; set; } = 3;

    public int MaxSourceCharsPerChunk { get; set; } = 5500;
    public int SlidingContextParagraphs { get; set; } = 4;
    public int MinDelayBetweenRequestsMs { get; set; } = 300;
    public bool SkipAlreadyTranslatedChapters { get; set; } = true;
    public bool EnableDeepSeekWebSearch { get; set; } = false;

    public double Temperature { get; set; } = 0.3;
    public int MaxOutputTokens { get; set; } = 32768;
}

public sealed class MultiChapterBatchRequest
{
    public List<SourceChapter> Chapters { get; init; } = [];
    public string PreviousTranslatedTail { get; init; } = string.Empty;
    public string NextChapterAnchorHead { get; init; } = string.Empty;
    public string CharacterGlossaryBlock { get; init; } = string.Empty;
    public string StorylineContextBlock { get; init; } = string.Empty;
}

public sealed class SourceChapter
{
    public int? ChapterNumber { get; set; }
    public string RawHeader { get; set; } = string.Empty;
    public string RawTitle { get; set; } = string.Empty;
    public string CleanedBody { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;
    public List<string> PreProcessNotes { get; set; } = [];
    public bool PossibleTruncatedEnding { get; set; }
}

public sealed class ChapterChunk
{
    public int? ChapterNumber { get; set; }
    public string RawHeader { get; set; } = string.Empty;
    public int ChunkIndex { get; set; }
    public int TotalChunks { get; set; }
    public string SourceText { get; set; } = string.Empty;
    public string PreviousTranslatedTail { get; set; } = string.Empty;
    public string NextChapterAnchorHead { get; set; } = string.Empty;
    public string CharacterGlossaryBlock { get; set; } = string.Empty;
    public string StorylineContextBlock { get; set; } = string.Empty;
}

public enum ChapterTranslationStatus
{
    Untranslated,
    PartialDraft,
    Completed,
    FailedOrSuspect
}

public sealed class ChapterCheckpointRecord
{
    public SeriesProfile Series { get; set; }
    public int? ChapterNumber { get; set; }
    public string RawHeader { get; set; } = string.Empty;
    public string SourceContentHash { get; set; } = string.Empty;
    public int SourceCharCount { get; set; }
    public ChapterTranslationStatus Status { get; set; } = ChapterTranslationStatus.Untranslated;
    public int TotalChunks { get; set; }
    public Dictionary<int, ChunkTranslationPayload> CompletedChunks { get; set; } = [];
    public TranslatedChapter? FinalChapter { get; set; }
    public int TranslatedViCharCount { get; set; }
    public string LastErrorMessage { get; set; } = string.Empty;
    public string ContinuityNote { get; set; } = string.Empty;
    public bool HasContinuityWarning { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class ChunkTranslationPayload
{
    [JsonPropertyName("chapter_title_vi")]
    public string ChapterTitleVi { get; set; } = string.Empty;

    [JsonPropertyName("paragraphs")]
    public List<string> Paragraphs { get; set; } = [];

    [JsonPropertyName("highlight_quotes")]
    public List<HighlightQuote> HighlightQuotes { get; set; } = [];

    [JsonPropertyName("new_entities")]
    public List<DetectedEntity> NewEntities { get; set; } = [];

    [JsonPropertyName("author_typos")]
    public List<AuthorTypoAlert> AuthorTypos { get; set; } = [];

    [JsonPropertyName("plot_summary")]
    public string PlotSummary { get; set; } = string.Empty;

    [JsonPropertyName("style_notes")]
    public List<string> StyleNotes { get; set; } = [];

    [JsonPropertyName("trending_additions")]
    public List<string> TrendingAdditions { get; set; } = [];

    [JsonPropertyName("source_warnings")]
    public List<string> SourceWarnings { get; set; } = [];
}

public sealed class HighlightQuote
{
    [JsonPropertyName("speaker")]
    public string Speaker { get; set; } = string.Empty;

    [JsonPropertyName("quote_vi")]
    public string QuoteVi { get; set; } = string.Empty;

    [JsonPropertyName("source_cn")]
    public string SourceCn { get; set; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; set; } = string.Empty;

    [JsonPropertyName("score")]
    public int Score { get; set; }
}

public sealed class DetectedEntity
{
    [JsonPropertyName("cn")]
    public string Cn { get; set; } = string.Empty;

    [JsonPropertyName("vi")]
    public string Vi { get; set; } = string.Empty;

    [JsonPropertyName("note")]
    public string Note { get; set; } = string.Empty;
}

public sealed class AuthorTypoAlert
{
    [JsonPropertyName("typo_cn")]
    public string TypoCn { get; set; } = string.Empty;

    [JsonPropertyName("canonical_cn")]
    public string CanonicalCn { get; set; } = string.Empty;

    [JsonPropertyName("canonical_vi")]
    public string CanonicalVi { get; set; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;
}

public sealed class ApiUsageStats
{
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public int PromptCacheHitTokens { get; set; }
    public int PromptCacheMissTokens { get; set; }
    public int TotalRequests { get; set; }
    public int SameModelKeyRotations { get; set; }
    public int SameModelCooldownWaits { get; set; }
    public int ProviderFailovers { get; set; }
    public string LastActiveProviderSummary { get; set; } = string.Empty;

    public double CacheHitRatio =>
        (PromptCacheHitTokens + PromptCacheMissTokens) == 0
            ? 0
            : (double)PromptCacheHitTokens / (PromptCacheHitTokens + PromptCacheMissTokens);

    public void Accumulate(ApiUsageStats other)
    {
        PromptTokens += other.PromptTokens;
        CompletionTokens += other.CompletionTokens;
        PromptCacheHitTokens += other.PromptCacheHitTokens;
        PromptCacheMissTokens += other.PromptCacheMissTokens;
        TotalRequests += other.TotalRequests;
        SameModelKeyRotations += other.SameModelKeyRotations;
        SameModelCooldownWaits += other.SameModelCooldownWaits;
        ProviderFailovers += other.ProviderFailovers;
        if (!string.IsNullOrWhiteSpace(other.LastActiveProviderSummary))
            LastActiveProviderSummary = other.LastActiveProviderSummary;
    }
}

public sealed class TranslatedChapter
{
    public int? ChapterNumber { get; set; }
    public string ChapterTitleVi { get; set; } = string.Empty;
    public string SourceContentHash { get; set; } = string.Empty;
    public string PlotSummary { get; set; } = string.Empty;
    public List<string> Paragraphs { get; set; } = [];
    public List<HighlightQuote> HighlightQuotes { get; set; } = [];
    public List<DetectedEntity> NewEntities { get; set; } = [];
    public List<AuthorTypoAlert> AuthorTypos { get; set; } = [];
    public List<string> StyleNotes { get; set; } = [];
    public List<string> TrendingAdditions { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
}

public enum QaSeverity
{
    Info,
    Warning,
    Error
}

public sealed class QaIssue
{
    public QaSeverity Severity { get; set; }
    public string RuleCode { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public int AffectedCount { get; set; }
}

public sealed class QaReport
{
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.Now;
    public string DnaVersion { get; set; } = "2.0-NOVEL";
    public SeriesProfile Series { get; set; }
    public int TotalChaptersProcessed { get; set; }
    public int SkippedDuplicateChapters { get; set; }
    public ApiUsageStats ApiUsage { get; set; } = new();
    public List<QaIssue> Issues { get; set; } = [];
    public List<DetectedEntity> CandidateGlossaryAdditions { get; set; } = [];

    public bool IsCleanForPublish => Issues.All(i => i.Severity != QaSeverity.Error);
}

public sealed class BatchOutputPaths
{
    public string NovelViMarkdownPath { get; set; } = string.Empty;
    public string CharacterRegistryMdPath { get; set; } = string.Empty;
    public string StorylineMdPath { get; set; } = string.Empty;
    public string QaReportJsonPath { get; set; } = string.Empty;
}

public sealed class PipelineExecutionResult
{
    public BatchOutputPaths Paths { get; set; } = new();
    public QaReport Report { get; set; } = new();
    public List<TranslatedChapter> Chapters { get; set; } = [];
    public string FinalNovelMarkdown { get; set; } = string.Empty;
}
