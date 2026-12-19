using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LangKinhHuKhong.Desktop.Engine.Models;

namespace LangKinhHuKhong.Desktop.Engine.Memory;

public sealed class ChapterStorylineEntry
{
    public int SortOrder { get; set; }
    public int? ChapterNumber { get; set; }
    public string ChapterKey { get; set; } = string.Empty;
    public string ChapterTitleVi { get; set; } = string.Empty;
    public string PlotSummary { get; set; } = string.Empty;
    public List<string> ClosingParagraphs { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class StorylineChronicleState
{
    public string UserSeedLore { get; set; } = string.Empty;
    public List<ChapterStorylineEntry> Chapters { get; set; } = [];
}

public sealed partial class StorylineChronicleStore
{
    private const string AutoSectionMarker = "<!-- AUTO_STORYLINE_CHRONICLE_START -->";

    private readonly string _markdownPath;
    private readonly string _stateJsonPath;
    private StorylineChronicleState _state = new();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [GeneratedRegex(@"^-\s*\*\*(?:Chương\s*(?<num>\d+)[^*]*|(?<title>[^*]+))\*\*\s*[:：]\s*(?<plot>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex MarkdownChronicleBulletRegex();

    public StorylineChronicleStore(string markdownFilePath)
    {
        _markdownPath = markdownFilePath;
        _stateJsonPath = markdownFilePath + ".state.json";
        Load();
    }

    public string FilePath => _markdownPath;
    public string UserSeedLore => _state.UserSeedLore;

    public IReadOnlyList<ChapterStorylineEntry> GetOrderedEntries()
        => _state.Chapters
            .OrderBy(c => c.ChapterNumber ?? int.MaxValue)
            .ThenBy(c => c.SortOrder)
            .ToList();

    private void Load()
    {
        if (File.Exists(_stateJsonPath))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<StorylineChronicleState>(File.ReadAllText(_stateJsonPath, Encoding.UTF8), JsonOpts);
                if (loaded is not null)
                    _state = loaded;
            }
            catch
            {
                _state = new StorylineChronicleState();
            }
        }

        if (File.Exists(_markdownPath))
        {
            var md = File.ReadAllText(_markdownPath, Encoding.UTF8);
            int markerIdx = md.IndexOf(AutoSectionMarker, StringComparison.Ordinal);

            if (markerIdx >= 0)
            {
                var topUserSection = ExtractUserLoreFromHeader(md[..markerIdx]);
                if (!string.IsNullOrWhiteSpace(topUserSection))
                    _state.UserSeedLore = topUserSection;
            }
            else
            {
                ParseExternalUserStorylineMarkdown(md);
            }
        }
    }

    private static string ExtractUserLoreFromHeader(string headerBlock)
    {
        var lines = headerBlock.Replace("\r\n", "\n").Split('\n')
            .Where(l => !l.TrimStart().StartsWith("# HỒ SƠ MẠCH TRUYỆN", StringComparison.OrdinalIgnoreCase) &&
                        !l.TrimStart().StartsWith("> *File mạch truyện tự động", StringComparison.OrdinalIgnoreCase) &&
                        !l.TrimStart().StartsWith("## 1. Bối Cảnh Gốc", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var joined = string.Join("\n", lines).Trim();
        return joined == "_Chưa có ghi chú bối cảnh ban đầu (có thể gõ trực tiếp bối cảnh bộ truyện vào đây)._"
            ? string.Empty
            : joined;
    }

    private void ParseExternalUserStorylineMarkdown(string md)
    {
        var loreLines = new List<string>();
        foreach (var rawLine in md.Replace("\r\n", "\n").Split('\n'))
        {
            var trimmed = rawLine.Trim();
            var m = MarkdownChronicleBulletRegex().Match(trimmed);
            if (m.Success)
            {
                int? chNum = int.TryParse(m.Groups["num"].Value, out int n) ? n : null;
                string key = chNum.HasValue ? $"Ch.{chNum}" : m.Groups["title"].Value.Trim();
                if (_state.Chapters.All(c => c.ChapterKey != key))
                {
                    _state.Chapters.Add(new ChapterStorylineEntry
                    {
                        SortOrder = _state.Chapters.Count + 1,
                        ChapterNumber = chNum,
                        ChapterKey = key,
                        ChapterTitleVi = chNum.HasValue ? $"Chương {chNum}" : key,
                        PlotSummary = m.Groups["plot"].Value.Trim()
                    });
                }
            }
            else
            {
                loreLines.Add(rawLine);
            }
        }

        var lore = string.Join("\n", loreLines).Trim();
        if (!string.IsNullOrWhiteSpace(lore))
            _state.UserSeedLore = lore;
    }

    public void RecordCompletedChapter(SourceChapter source, TranslatedChapter translated)
    {
        string key = translated.ChapterNumber.HasValue
            ? $"Ch.{translated.ChapterNumber.Value}"
            : source.ContentHash[..Math.Min(10, source.ContentHash.Length)];

        var closingParas = translated.Paragraphs
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .TakeLast(4)
            .ToList();

        string summary = !string.IsNullOrWhiteSpace(translated.PlotSummary)
            ? translated.PlotSummary.Trim()
            : BuildFallbackSummary(translated);

        var existing = _state.Chapters.FirstOrDefault(c =>
            (translated.ChapterNumber.HasValue && c.ChapterNumber == translated.ChapterNumber) ||
            c.ChapterKey == key);

        if (existing is null)
        {
            _state.Chapters.Add(new ChapterStorylineEntry
            {
                SortOrder = _state.Chapters.Count + 1,
                ChapterNumber = translated.ChapterNumber,
                ChapterKey = key,
                ChapterTitleVi = translated.ChapterTitleVi,
                PlotSummary = summary,
                ClosingParagraphs = closingParas,
                UpdatedAt = DateTimeOffset.Now
            });
        }
        else
        {
            existing.ChapterTitleVi = translated.ChapterTitleVi;
            existing.PlotSummary = summary;
            existing.ClosingParagraphs = closingParas;
            existing.UpdatedAt = DateTimeOffset.Now;
        }

        Save();
    }

    public string BuildStorylinePromptContext(int? currentChapterNumber, int maxRecentChapters = 6)
    {
        var sb = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(_state.UserSeedLore))
        {
            var trimmedLore = _state.UserSeedLore.Length > 1400
                ? _state.UserSeedLore[..1400] + "…"
                : _state.UserSeedLore;
            sb.AppendLine("- Bối cảnh cốt lõi bộ truyện:");
            sb.AppendLine(trimmedLore);
        }

        var ordered = GetOrderedEntries();
        var recent = currentChapterNumber.HasValue
            ? ordered.Where(c => !c.ChapterNumber.HasValue || c.ChapterNumber.Value < currentChapterNumber.Value).TakeLast(maxRecentChapters).ToList()
            : ordered.TakeLast(maxRecentChapters).ToList();

        if (recent.Count > 0)
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendLine("- Tóm tắt mạch truyện các chương vừa qua:");
            foreach (var r in recent)
                sb.AppendLine($"  • {r.ChapterTitleVi}: {r.PlotSummary}");
        }

        return sb.ToString().TrimEnd();
    }

    public string TryGetPrecedingClosingBridge(int? currentChapterNumber)
    {
        var ordered = GetOrderedEntries();
        if (ordered.Count == 0)
            return string.Empty;

        var prev = currentChapterNumber.HasValue
            ? ordered.LastOrDefault(c => c.ChapterNumber == currentChapterNumber.Value - 1)
              ?? ordered.LastOrDefault(c => c.ChapterNumber < currentChapterNumber.Value)
            : ordered[^1];

        if (prev is null || prev.ClosingParagraphs.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine($"[Đoạn văn kết thúc của {prev.ChapterTitleVi} trích từ Hồ sơ Mạch Truyện]:");
        foreach (var p in prev.ClosingParagraphs)
            sb.AppendLine(p);

        return sb.ToString().TrimEnd();
    }

    private static string BuildFallbackSummary(TranslatedChapter chapter)
    {
        var first = chapter.Paragraphs.FirstOrDefault() ?? string.Empty;
        if (first.Length > 120) first = first[..120] + "…";
        return string.IsNullOrWhiteSpace(first) ? "Đã dịch hoàn chỉnh." : first;
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(_markdownPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var ordered = GetOrderedEntries();
        var latest = ordered.LastOrDefault();

        var sb = new StringBuilder();
        sb.AppendLine("# HỒ SƠ MẠCH TRUYỆN & BIÊN NIÊN SỬ CHƯƠNG (TỰ ĐỘNG CẬP NHẬT)");
        sb.AppendLine("> *File mạch truyện tự động lưu sau mỗi chương để khi thêm chương mới lẻ vào dịch vẫn giữ nguyên 100% mạch cốt truyện & quan hệ nhân vật.*");
        sb.AppendLine();
        sb.AppendLine("## 1. Bối Cảnh Gốc & Ghi Chú Bộ Truyện");
        sb.AppendLine(string.IsNullOrWhiteSpace(_state.UserSeedLore)
            ? "_Chưa có ghi chú bối cảnh ban đầu (có thể gõ trực tiếp bối cảnh bộ truyện vào đây)._"
            : _state.UserSeedLore.Trim());
        sb.AppendLine();
        sb.AppendLine(AutoSectionMarker);
        sb.AppendLine();

        if (latest is not null)
        {
            sb.AppendLine("## 2. Mốc Neo Mạch Truyện Mới Nhất (Dùng Nối Chương Kế Tiếp)");
            sb.AppendLine($"- **Chương mới nhất đã lưu:** {latest.ChapterTitleVi}");
            sb.AppendLine($"- **Tóm tắt diễn biến:** {latest.PlotSummary}");
            if (latest.ClosingParagraphs.Count > 0)
            {
                sb.AppendLine("- **Đoạn kết chương cuối:**");
                foreach (var p in latest.ClosingParagraphs)
                    sb.AppendLine($"  > {p}");
            }
            sb.AppendLine();
        }

        sb.AppendLine($"## 3. Biên Niên Sử Từng Chương ({ordered.Count} chương)");
        foreach (var entry in ordered)
            sb.AppendLine($"- **{entry.ChapterTitleVi}**: {entry.PlotSummary}");

        File.WriteAllText(_markdownPath, sb.ToString(), Encoding.UTF8);
        File.WriteAllText(_stateJsonPath, JsonSerializer.Serialize(_state, JsonOpts), Encoding.UTF8);
    }
}

public sealed class ChapterWorkspaceStore
{
    private readonly string _cacheDir;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public ChapterWorkspaceStore(string cacheDirectory)
    {
        _cacheDir = cacheDirectory;
        Directory.CreateDirectory(_cacheDir);
    }

    public string GetCheckpointPath(SeriesProfile series, string contentHash)
        => Path.Combine(_cacheDir, $"{series}_{contentHash}.checkpoint.json");

    public string GetLegacyChapterCachePath(SeriesProfile series, string contentHash)
        => Path.Combine(_cacheDir, $"{series}_{contentHash}.json");

    public ChapterCheckpointRecord InspectChapterState(SourceChapter source, SeriesProfile series)
    {
        var checkpointPath = GetCheckpointPath(series, source.ContentHash);
        if (File.Exists(checkpointPath))
        {
            var migrated = TryReadCheckpointOrLegacy(checkpointPath, source, series);
            if (migrated is not null)
                return migrated;
        }

        var legacyPath = GetLegacyChapterCachePath(series, source.ContentHash);
        if (File.Exists(legacyPath))
        {
            var migrated = TryReadCheckpointOrLegacy(legacyPath, source, series);
            if (migrated is not null)
                return migrated;
        }

        return new ChapterCheckpointRecord
        {
            Series = series,
            ChapterNumber = source.ChapterNumber,
            RawHeader = source.RawHeader,
            SourceContentHash = source.ContentHash,
            SourceCharCount = source.CleanedBody.Length,
            Status = ChapterTranslationStatus.Untranslated
        };
    }

    private static ChapterCheckpointRecord? TryReadCheckpointOrLegacy(string path, SourceChapter source, SeriesProfile series)
    {
        try
        {
            var rawJson = File.ReadAllText(path, Encoding.UTF8);
            var node = JsonNode.Parse(rawJson);
            if (node is null) return null;

            // 1. Cấu trúc ChapterCheckpointRecord mới
            if (node["Status"] is not null)
            {
                var cp = JsonSerializer.Deserialize<ChapterCheckpointRecord>(rawJson, JsonOpts);
                if (cp is not null)
                {
                    // Tương thích ngược nếu FinalChapter cũ chứa "scenes" thay vì "Paragraphs"
                    if (cp.FinalChapter is not null && cp.FinalChapter.Paragraphs.Count == 0 && node["FinalChapter"]?["scenes"] is JsonArray legacyScenes)
                    {
                        cp.FinalChapter.Paragraphs = ExtractParagraphsFromLegacyScenes(legacyScenes);
                    }
                    return cp;
                }
            }

            // 2. Cấu trúc TranslatedChapter đơn lẻ từ phiên trước
            var ch = JsonSerializer.Deserialize<TranslatedChapter>(rawJson, JsonOpts);
            if (ch is not null)
            {
                if (ch.Paragraphs.Count == 0 && node["scenes"] is JsonArray oldScenes)
                {
                    ch.Paragraphs = ExtractParagraphsFromLegacyScenes(oldScenes);
                }

                if (ch.Paragraphs.Count > 0)
                {
                    int viChars = CalculateTranslatedViChars(ch);
                    bool suspect = IsSuspectIncompleteTranslation(source.CleanedBody.Length, viChars);
                    return new ChapterCheckpointRecord
                    {
                        Series = series,
                        ChapterNumber = source.ChapterNumber,
                        RawHeader = source.RawHeader,
                        SourceContentHash = source.ContentHash,
                        SourceCharCount = source.CleanedBody.Length,
                        Status = suspect ? ChapterTranslationStatus.FailedOrSuspect : ChapterTranslationStatus.Completed,
                        TotalChunks = 1,
                        FinalChapter = ch,
                        TranslatedViCharCount = viChars,
                        UpdatedAt = File.GetLastWriteTimeUtc(path)
                    };
                }
            }
        }
        catch
        {
            // Bỏ qua nếu file lỗi
        }
        return null;
    }

    private static List<string> ExtractParagraphsFromLegacyScenes(JsonArray scenesArray)
    {
        var paras = new List<string>();
        foreach (var sc in scenesArray)
        {
            if (sc?["tts_paragraphs"] is JsonArray pArr)
            {
                foreach (var p in pArr)
                {
                    var str = p?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(str))
                        paras.Add(str);
                }
            }
        }
        return paras;
    }

    public async Task SavePartialChunkDraftAsync(
        SourceChapter source,
        SeriesProfile series,
        int totalChunks,
        int chunkIndex,
        ChunkTranslationPayload chunkPayload)
    {
        var record = InspectChapterState(source, series);
        record.Series = series;
        record.ChapterNumber = source.ChapterNumber;
        record.RawHeader = source.RawHeader;
        record.SourceContentHash = source.ContentHash;
        record.SourceCharCount = source.CleanedBody.Length;
        record.TotalChunks = totalChunks;
        record.CompletedChunks[chunkIndex] = chunkPayload;
        record.Status = ChapterTranslationStatus.PartialDraft;
        record.LastErrorMessage = $"Đã lưu tạm {record.CompletedChunks.Count}/{totalChunks} phần.";
        record.UpdatedAt = DateTimeOffset.Now;

        await WriteRecordSafeAsync(record);
    }

    public async Task SaveCompletedChapterAsync(
        SourceChapter source,
        SeriesProfile series,
        int totalChunks,
        TranslatedChapter finalChapter,
        string continuityNote = "",
        bool hasContinuityWarning = false)
    {
        int viChars = CalculateTranslatedViChars(finalChapter);
        bool suspectShort = IsSuspectIncompleteTranslation(source.CleanedBody.Length, viChars);

        var record = new ChapterCheckpointRecord
        {
            Series = series,
            ChapterNumber = source.ChapterNumber,
            RawHeader = source.RawHeader,
            SourceContentHash = source.ContentHash,
            SourceCharCount = source.CleanedBody.Length,
            TotalChunks = totalChunks,
            FinalChapter = finalChapter,
            TranslatedViCharCount = viChars,
            ContinuityNote = continuityNote,
            HasContinuityWarning = hasContinuityWarning,
            Status = suspectShort ? ChapterTranslationStatus.FailedOrSuspect : ChapterTranslationStatus.Completed,
            LastErrorMessage = suspectShort
                ? $"Bản dịch quá ngắn bất thường ({viChars:N0} ký tự Việt / {source.CleanedBody.Length:N0} chữ Hán) — nên bấm Dịch lại!"
                : string.Empty,
            UpdatedAt = DateTimeOffset.Now
        };

        await WriteRecordSafeAsync(record);
    }

    public async Task SaveFailedChapterAsync(
        SourceChapter source,
        SeriesProfile series,
        int totalChunks,
        string errorMessage)
    {
        var existing = InspectChapterState(source, series);
        existing.Series = series;
        existing.ChapterNumber = source.ChapterNumber;
        existing.RawHeader = source.RawHeader;
        existing.SourceContentHash = source.ContentHash;
        existing.SourceCharCount = source.CleanedBody.Length;
        existing.TotalChunks = Math.Max(existing.TotalChunks, totalChunks);
        existing.Status = existing.CompletedChunks.Count > 0
            ? ChapterTranslationStatus.PartialDraft
            : ChapterTranslationStatus.FailedOrSuspect;
        existing.LastErrorMessage = existing.CompletedChunks.Count > 0
            ? $"Lưu tạm {existing.CompletedChunks.Count}/{existing.TotalChunks} phần (dừng do: {errorMessage})"
            : errorMessage;
        existing.UpdatedAt = DateTimeOffset.Now;

        await WriteRecordSafeAsync(existing);
    }

    public void DeleteCheckpointForFreshRetranslate(SeriesProfile series, string contentHash)
    {
        var p1 = GetCheckpointPath(series, contentHash);
        var p2 = GetLegacyChapterCachePath(series, contentHash);
        if (File.Exists(p1)) File.Delete(p1);
        if (File.Exists(p2)) File.Delete(p2);
    }

    public static int CalculateTranslatedViChars(TranslatedChapter chapter)
        => chapter.Paragraphs.Sum(p => p?.Length ?? 0);

    public static bool IsSuspectIncompleteTranslation(int sourceCnChars, int translatedViChars)
        => translatedViChars == 0 || (sourceCnChars >= 400 && translatedViChars < (int)(sourceCnChars * 0.95));

    private async Task WriteRecordSafeAsync(ChapterCheckpointRecord record)
    {
        var path = GetCheckpointPath(record.Series, record.SourceContentHash);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(record, JsonOpts), Encoding.UTF8);
    }
}
