using System.Text;
using System.Text.RegularExpressions;
using LangKinhHuKhong.Desktop.Engine.Memory;
using LangKinhHuKhong.Desktop.Engine.Models;

namespace LangKinhHuKhong.Desktop.Engine.PostProcessing;

/// <summary>
/// Chuẩn hóa văn bản truyện chữ văn học Tiếng Việt (100% thuần truyện đọc, không chứa bất kỳ can thiệp TTS nào):
/// - Giữ trọn độ dài đoạn văn tiểu thuyết, dấu chấm lửng văn học `…` chuẩn mực và từ viết tắt gốc tự nhiên.
/// - Áp khóa tên bộ Cao Dương (chỉ khi chọn Series = CaoDuong) và khóa các chữ tác giả viết nhầm từ Sổ Nhân Vật.
/// - Việt hóa các ký hiệu phản ứng rỗng kiểu truyện mạng Trung Quốc (`“???”`, `“……”`) nếu còn sót.
/// </summary>
public static partial class NovelTextNormalizer
{
    private static readonly (Regex Pattern, string Replacement)[] CaoDuongHardLocks =
    [
        (new Regex(@"迦\s*葉|\bCa\s+Diệp\b|\bCa\s+Diếp\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Già Diệp"),
        (new Regex(@"大\s*燕|\bĐại\s+Yên\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Đại Yến"),
        (new Regex(@"尺\s*破\s*天|\bXích\s+Phá\s+Thiên\b|\bThước\s+Phá\s+Thiên\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Thức Phá Thiên"),
        (new Regex(@"\bYên\s+Vô\s+Song\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Yến Vô Song"),
        (new Regex(@"武\s*曌|武\s*則\s*天|武\s*则\s*天|\bVõ\s+Tắc\s+Thiên\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Võ Chiếu"),
        (new Regex(@"楚\s*凝\s*玉|\bSở\s+Ngưng\s+Ngọc\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Sở Ninh Ngọc"),
        (new Regex(@"崔\s*星\s*河|\bThôi\s+Tinh\s+Hải\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Thôi Tinh Hà"),
        (new Regex(@"\bHoàng\s+Tử\s+Xem\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Hoàng Tử Chiêm"),
        (new Regex(@"\bVĩnh\s+Xào\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Vĩnh Xảo"),
        (new Regex(@"高\s*陽|高\s*阳", RegexOptions.Compiled), "Cao Dương")
    ];

    [GeneratedRegex(@"\bthì\s+củng\s+đang\s+trên\s+đường\b", RegexOptions.IgnoreCase)]
    private static partial Regex MisspelledCungPatternRegex();

    [GeneratedRegex(@"[“""「]\s*(?<sym>[\?\!？！…\.]{1,})\s*[”""」]")]
    private static partial Regex EmptyQuotedReactionRegex();

    [GeneratedRegex(@"(?:…{2,}|．．．|\.\s+\.\s+\.|\.{3,})")]
    private static partial Regex MessyEllipsisRegex();

    public static string ApplyGlossaryAndStyleLocks(string text, SeriesProfile series, out int autoReplacements)
    {
        autoReplacements = 0;
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var result = text;

        if (series == SeriesProfile.CaoDuong)
        {
            foreach (var (pattern, replacement) in CaoDuongHardLocks)
            {
                int hits = pattern.Count(result);
                if (hits > 0)
                {
                    autoReplacements += hits;
                    result = pattern.Replace(result, replacement);
                }
            }
        }

        int cungHits = MisspelledCungPatternRegex().Count(result);
        if (cungHits > 0)
        {
            autoReplacements += cungHits;
            result = MisspelledCungPatternRegex().Replace(result, "thì cũng đang trên đường");
        }

        return result;
    }

    public static List<string> NormalizeNovelParagraphs(
        IEnumerable<string> rawParagraphs,
        SeriesProfile series,
        CharacterRegistryStore? characterStore,
        out int totalFixes)
    {
        int fixes = 0;
        var output = new List<string>();

        var typoCnToVi = new List<(string TypoCn, string LockedVi)>();
        if (characterStore is not null)
        {
            foreach (var item in characterStore.GetRankedCharacters())
            {
                foreach (var v in item.AuthorTypoVariantsCn.Where(x => x.Length >= 2))
                    typoCnToVi.Add((v, item.LockedVi));
            }
        }

        foreach (var raw in rawParagraphs)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var line = ApplyGlossaryAndStyleLocks(raw.Trim(), series, out int lockFixes);
            fixes += lockFixes;

            // Nếu còn chữ Hán biến thể viết nhầm sót lại trong bản Việt, thay bằng tên Việt chuẩn của nhân vật gốc
            foreach (var (typoCn, lockedVi) in typoCnToVi)
            {
                if (line.Contains(typoCn, StringComparison.Ordinal))
                {
                    line = line.Replace(typoCn, lockedVi, StringComparison.Ordinal);
                    fixes++;
                }
            }

            // Việt hóa phản ứng ngoặc kép rỗng kiểu truyện mạng Trung Quốc nếu AI chưa chuyển hết
            line = EmptyQuotedReactionRegex().Replace(line, m =>
            {
                var sym = m.Groups["sym"].Value;
                if (sym.Contains('?') || sym.Contains('？'))
                {
                    fixes++;
                    return "Thoáng ngẩn người, chưa hiểu chuyện gì.";
                }
                if (sym.Contains('…') || sym.Contains('.'))
                {
                    fixes++;
                    return "Nhất thời im lặng không nói nên lời.";
                }
                return m.Value;
            });

            // Chuẩn hóa dấu câu chữ Hán về dấu câu văn học Việt và gom `......` thành dấu lửng văn học chuẩn `…`
            line = line.Replace('。', '.').Replace('，', ',').Replace('？', '?').Replace('！', '!').Replace('、', ',');
            line = MessyEllipsisRegex().Replace(line, "…");
            line = Regex.Replace(line, @"\s{2,}", " ").Trim();

            if (!string.IsNullOrWhiteSpace(line))
                output.Add(line);
        }

        totalFixes = fixes;
        return output;
    }
}

public sealed class ContinuityAuditResult
{
    public bool IsCoherent => Warnings.Count == 0;
    public string SummaryBadge { get; init; } = string.Empty;
    public List<string> Warnings { get; init; } = [];
}

public static partial class StoryContinuityInspector
{
    private static readonly string[] ArchaicPronounMarkers =
    [
        "trẫm", "bệ hạ", "bản vương", "bổn tọa", "lão phu", "tại hạ", "các hạ", "tiểu nhân", "ngươi", "ái khanh"
    ];

    private static readonly string[] ModernUrbanPronounMarkers =
    [
        "anh ấy", "cô ấy", "tớ", "cậu", "chị ơi", "em ơi", "dì nhỏ", "cháu", "ông anh"
    ];

    [GeneratedRegex(@"[“""]([^”""]+)[”""]")]
    private static partial Regex DialogueSpanRegex();

    public static string ExtractPrecedingChapterBridge(TranslatedChapter? prevChapter, int tailParagraphCount = 4)
    {
        if (prevChapter is null || prevChapter.Paragraphs.Count == 0)
            return string.Empty;

        var tailParas = prevChapter.Paragraphs
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .TakeLast(Math.Max(2, tailParagraphCount))
            .ToList();

        if (tailParas.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine($"[Đoạn kết của {prevChapter.ChapterTitleVi} để nối mạch văn phong sang chương hiện tại]:");
        foreach (var p in tailParas)
            sb.AppendLine(p);

        return sb.ToString().TrimEnd();
    }

    public static string ExtractFollowingChapterAnchor(TranslatedChapter? nextChapter, int headParagraphCount = 3)
    {
        if (nextChapter is null || nextChapter.Paragraphs.Count == 0)
            return string.Empty;

        var headParas = nextChapter.Paragraphs
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Take(Math.Max(2, headParagraphCount))
            .ToList();

        if (headParas.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine($"[Đoạn mở đầu của chương liền sau ({nextChapter.ChapterTitleVi})]:");
        foreach (var p in headParas)
            sb.AppendLine(p);

        return sb.ToString().TrimEnd();
    }

    public static ContinuityAuditResult InspectChapterContinuity(
        SourceChapter currentSource,
        TranslatedChapter currentTranslated,
        TranslatedChapter? prevTranslated,
        TranslatedChapter? nextTranslated,
        CharacterRegistryStore? characterStore = null)
    {
        var warnings = new List<string>();
        var fullCurrentText = string.Join("\n", currentTranslated.Paragraphs);

        if (characterStore is not null)
        {
            var lockedPairs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var chItem in characterStore.GetRankedCharacters().Where(c => !c.IsSuspectAuthorTypo && c.SourceCn.Length >= 2))
            {
                lockedPairs[chItem.SourceCn] = chItem.LockedVi;
                foreach (var typoVar in chItem.AuthorTypoVariantsCn.Where(v => v.Length >= 2))
                    lockedPairs[typoVar] = chItem.LockedVi;
            }

            foreach (var (cnKey, lockedVi) in lockedPairs)
            {
                if (CountOccurrences(currentSource.CleanedBody, cnKey) >= 2 &&
                    !fullCurrentText.Contains(lockedVi, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add($"Lệch tên nhân vật liên chương: '{cnKey}' xuất hiện trong bản Trung nhưng thiếu tên chuẩn '{lockedVi}' trong bản dịch.");
                }
            }
        }

        if (prevTranslated is not null)
        {
            var prevTailDialogue = ExtractDialogueText(prevTranslated.Paragraphs.TakeLast(8));
            var currHeadDialogue = ExtractDialogueText(currentTranslated.Paragraphs.Take(8));

            if (DetectRegisterFlip(prevTailDialogue, currHeadDialogue, out var flipDetail))
                warnings.Add($"Xung đột giọng xưng hô với chương trước ({prevTranslated.ChapterTitleVi}): {flipDetail}");
        }

        if (nextTranslated is not null)
        {
            var currTailDialogue = ExtractDialogueText(currentTranslated.Paragraphs.TakeLast(8));
            var nextHeadDialogue = ExtractDialogueText(nextTranslated.Paragraphs.Take(8));

            if (DetectRegisterFlip(currTailDialogue, nextHeadDialogue, out var flipDetail))
                warnings.Add($"Xung đột giọng xưng hô với chương sau ({nextTranslated.ChapterTitleVi}): {flipDetail}");
        }

        int viChars = ChapterWorkspaceStore.CalculateTranslatedViChars(currentTranslated);
        if (ChapterWorkspaceStore.IsSuspectIncompleteTranslation(currentSource.CleanedBody.Length, viChars))
        {
            warnings.Add($"Độ dài bản dịch thấp bất thường ({viChars:N0} ký tự Việt / {currentSource.CleanedBody.Length:N0} chữ Hán) — nguy cơ thiếu đoạn gây đứt mạch!");
        }

        string badge = warnings.Count > 0
            ? $"⚠️ Cảnh báo mạch ({warnings.Count})"
            : prevTranslated is not null && nextTranslated is not null
                ? $"✅ Khớp mạch 2 đầu (Ch.{prevTranslated.ChapterNumber?.ToString() ?? "Trước"} ↔ Ch.{nextTranslated.ChapterNumber?.ToString() ?? "Sau"})"
                : prevTranslated is not null
                    ? $"✅ Nối mạch chuẩn từ Ch.{prevTranslated.ChapterNumber?.ToString() ?? "Trước"}"
                    : nextTranslated is not null
                        ? $"✅ Khớp mốc mở Ch.{nextTranslated.ChapterNumber?.ToString() ?? "Sau"}"
                        : "✅ Mạch độc lập sạch";

        return new ContinuityAuditResult
        {
            SummaryBadge = badge,
            Warnings = warnings
        };
    }

    private static string ExtractDialogueText(IEnumerable<string> paragraphs)
    {
        var sb = new StringBuilder();
        foreach (var p in paragraphs)
        {
            foreach (Match m in DialogueSpanRegex().Matches(p))
                sb.Append(' ').Append(m.Groups[1].Value);
        }
        return sb.ToString();
    }

    private static bool DetectRegisterFlip(string dialogueA, string dialogueB, out string detail)
    {
        detail = string.Empty;
        if (string.IsNullOrWhiteSpace(dialogueA) || string.IsNullOrWhiteSpace(dialogueB))
            return false;

        int archaicA = CountWordHits(dialogueA, ArchaicPronounMarkers);
        int modernA = CountWordHits(dialogueA, ModernUrbanPronounMarkers);
        int archaicB = CountWordHits(dialogueB, ArchaicPronounMarkers);
        int modernB = CountWordHits(dialogueB, ModernUrbanPronounMarkers);

        if (archaicA >= 2 && modernA == 0 && modernB >= 2 && archaicB == 0)
        {
            detail = "Đang xưng hô cổ trang (trẫm/ngươi/bản vương…) bỗng nhảy sang đại từ hiện đại (anh/em/cậu/dì…).";
            return true;
        }

        if (modernA >= 2 && archaicA == 0 && archaicB >= 2 && modernB == 0)
        {
            detail = "Đang xưng hô hiện đại (anh/em/dì/cháu…) bỗng nhảy sang đại từ cổ trang (ngươi/bổn tọa/tại hạ…).";
            return true;
        }

        return false;
    }

    private static int CountWordHits(string text, string[] markers)
    {
        int total = 0;
        foreach (var marker in markers)
        {
            if (Regex.IsMatch(text, $@"\b{Regex.Escape(marker)}\b", RegexOptions.IgnoreCase))
                total++;
        }
        return total;
    }

    private static int CountOccurrences(string text, string needle)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(needle))
            return 0;

        int count = 0;
        int idx = 0;
        while ((idx = text.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += needle.Length;
        }
        return count;
    }
}

public static partial class NovelQaValidator
{
    [GeneratedRegex(@"[\u4E00-\u9FFF]")]
    private static partial Regex RemainingCjkRegex();

    public static void ValidateFinalNovelOutput(string finalNovelMarkdown, SeriesProfile series, QaReport report)
    {
        int cjkHits = RemainingCjkRegex().Count(finalNovelMarkdown);
        if (cjkHits > 0)
        {
            report.Issues.Add(new QaIssue
            {
                Severity = QaSeverity.Warning,
                RuleCode = "REMAINING_CJK",
                Message = $"Còn sót {cjkHits} ký tự chữ Hán chưa dịch trong bản truyện Tiếng Việt.",
                AffectedCount = cjkHits
            });
        }

        if (series == SeriesProfile.CaoDuong)
        {
            CheckForbiddenTerm(finalNovelMarkdown, @"\bCa\s+Diệp\b|\bCa\s+Diếp\b", "LOCK_GIA_DIEP",
                "Lọt tên cấm 'Ca Diệp / Ca Diếp' (bắt buộc là Già Diệp)!", report);
            CheckForbiddenTerm(finalNovelMarkdown, @"\bĐại\s+Yên\b", "LOCK_DAI_YEN",
                "Lọt quốc danh sai 'Đại Yên' (bắt buộc là Đại Yến)!", report);
            CheckForbiddenTerm(finalNovelMarkdown, @"\bXích\s+Phá\s+Thiên\b|\bThước\s+Phá\s+Thiên\b", "LOCK_THUC_PHA_THIEN",
                "Lọt tên sai 'Xích Phá Thiên / Thước Phá Thiên' (bắt buộc là Thức Phá Thiên)!", report);
            CheckForbiddenTerm(finalNovelMarkdown, @"\bYên\s+Vô\s+Song\b", "LOCK_YEN_VO_SONG",
                "Lọt tên sai 'Yên Vô Song' (bắt buộc là Yến Vô Song)!", report);
        }
    }

    private static void CheckForbiddenTerm(string content, string pattern, string code, string errorMsg, QaReport report)
    {
        int count = Regex.Count(content, pattern, RegexOptions.IgnoreCase);
        if (count > 0)
        {
            report.Issues.Add(new QaIssue
            {
                Severity = QaSeverity.Error,
                RuleCode = code,
                Message = errorMsg,
                AffectedCount = count
            });
        }
    }
}
