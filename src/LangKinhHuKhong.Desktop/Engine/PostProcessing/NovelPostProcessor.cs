using System.Text;
using System.Text.RegularExpressions;
using LangKinhHuKhong.Desktop.Engine.Memory;
using LangKinhHuKhong.Desktop.Engine.Models;

namespace LangKinhHuKhong.Desktop.Engine.PostProcessing;

/// <summary>
/// Chuẩn hóa văn bản truyện Tiếng Việt theo ngữ cảnh đọc & TTS mượt mà:
/// 1. 100% Tiếng Việt — Quét thế toàn bộ tên riêng Hán tự từ Sổ Nhân Vật & triệt tiêu mọi chữ Trung Quốc sót lại.
/// 2. Tuyệt đối KHÔNG để dấu ba chấm (`...`, `..`, `. . .`, `…`) hoặc dấu `*` Markdown làm vấp nhịp đọc TTS.
/// 3. Tự động biến các dấu phân cảnh câm (`***`, `* * *`, `~~~`) thành câu dẫn chuyển mạch tự nhiên ("Một lúc sau.", "Không lâu sau đó.").
/// </summary>
public static partial class NovelTextNormalizer
{
    private static readonly (Regex Pattern, string Replacement)[] CaoDuongHardLocks =
    [
        (new Regex(@"迦\s*葉|迦\s*叶|\bCa\s+Diệp\b|\bCa\s+Diếp\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "Già Diệp"),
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

    private static readonly string[] BuiltInTransitionOpeners =
    [
        "Một lúc sau", "Không lâu sau", "Chẳng bao lâu", "Cùng lúc", "Tại một", "Trong khi đó", "Sáng hôm sau", "Đêm hôm đó", "Hôm sau"
    ];

    [GeneratedRegex(@"\bthì\s+củng\s+đang\s+trên\s+đường\b", RegexOptions.IgnoreCase)]
    private static partial Regex MisspelledCungPatternRegex();

    [GeneratedRegex(@"[“""「『]\s*(?<sym>[\?\!？！…\.]{1,})\s*[”""」』]")]
    private static partial Regex EmptyQuotedReactionRegex();

    [GeneratedRegex(@"^(?:\*\s*\*\s*\*+|-{3,}|~{3,}|={3,}|[…\.]{3,}|✦+|❖+)$")]
    private static partial Regex SilentSceneDividerLineRegex();

    // Bắt dấu ba chấm nằm kẹp giữa 2 từ (ngập ngừng: "Đợi... đợi đã" hoặc "Ngươi… ngươi")
    [GeneratedRegex(@"(?<w1>[\p{L}\p{N}])\s*(?:…+|．．．|⋯+|(?:\.\s*){2,})\s*(?<w2>[\p{L}\p{N}])")]
    private static partial Regex MidSentenceEllipsisRegex();

    // Bắt mọi loại dấu ba chấm / lửng còn lại ở cuối câu hoặc trước dấu đóng ngoặc kép
    [GeneratedRegex(@"(?:…+|．．．|⋯+|\.\s+\.\s+\.|\.{2,})")]
    private static partial Regex AnyRemainingEllipsisRegex();

    // Bắt ký tự Hán tự CJK (Unified Ideographs + Extension A)
    [GeneratedRegex(@"[\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF]+")]
    private static partial Regex CjkCharactersRegex();

    // Gỡ dấu sao bọc in đậm / in nghiêng Markdown trong dòng truyện (*Lời tựa...* hoặc **nhấn mạnh**)
    [GeneratedRegex(@"\*{1,3}([^\*]+)\*{1,3}")]
    private static partial Regex MarkdownAsteriskWrapRegex();

    public static bool ContainsResidualChinese(string? text)
        => !string.IsNullOrWhiteSpace(text) && CjkCharactersRegex().IsMatch(text);

    public static string ApplyGlossaryAndStyleLocks(
        string text,
        SeriesProfile series,
        out int autoReplacements,
        bool enforceZeroEllipsis = false,
        bool stripResidualChinese = false)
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

        if (enforceZeroEllipsis)
        {
            result = EliminateEllipsesForTtsContext(result, ref autoReplacements);
        }

        if (stripResidualChinese && CjkCharactersRegex().IsMatch(result))
        {
            autoReplacements += CjkCharactersRegex().Count(result);
            result = StripResidualChineseCharacters(result);
        }

        return result;
    }

    public static List<string> NormalizeNovelParagraphs(
        IEnumerable<string> rawParagraphs,
        SeriesProfile series,
        CharacterRegistryStore? characterStore,
        out int totalFixes,
        bool stripResidualChinese = false)
    {
        int fixes = 0;
        var rawList = rawParagraphs.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        var output = new List<string>(rawList.Count);

        // Bảng ánh xạ chữ Hán -> tên Việt từ Sổ Nhân Vật (ưu tiên chuỗi dài trước để không cắt nhầm tên 3 chữ)
        var cnToViMap = BuildKnownChineseToVietnamesePairs(characterStore);

        for (int idx = 0; idx < rawList.Count; idx++)
        {
            var raw = rawList[idx];

            // 1. Tự động biến dòng phân cảnh câm (***, ---, ......) thành câu dẫn chuyển mạch TTS mượt mà
            if (SilentSceneDividerLineRegex().IsMatch(raw))
            {
                string nextLine = idx + 1 < rawList.Count ? rawList[idx + 1] : string.Empty;
                bool nextAlreadyHasTransition = BuiltInTransitionOpeners.Any(op =>
                    nextLine.TrimStart('“', '"', '*', ' ').StartsWith(op, StringComparison.OrdinalIgnoreCase));

                if (!nextAlreadyHasTransition && output.Count > 0)
                {
                    output.Add("Một lúc sau.");
                    fixes++;
                }
                continue;
            }

            var line = ApplyGlossaryAndStyleLocks(raw, series, out int lockFixes);
            fixes += lockFixes;

            // 2. Thay thế toàn bộ tên riêng tiếng Trung & biến thể viết nhầm có trong Sổ Nhân Vật sang Tiếng Việt
            foreach (var (cnTerm, lockedVi) in cnToViMap)
            {
                if (line.Contains(cnTerm, StringComparison.Ordinal))
                {
                    line = line.Replace(cnTerm, lockedVi, StringComparison.Ordinal);
                    fixes++;
                }
            }

            // 3. Gỡ bỏ dấu sao Markdown (*Lời tựa...*, **nhấn mạnh**) để máy đọc TTS không đọc ký tự sao
            if (line.Contains('*'))
            {
                var unwrapped = MarkdownAsteriskWrapRegex().Replace(line, "$1").Replace("*", "");
                if (unwrapped != line)
                {
                    line = unwrapped;
                    fixes++;
                }
            }

            // 4. Việt hóa phản ứng ngoặc kép rỗng kiểu truyện mạng Trung Quốc ("???", "......")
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
                return string.Empty;
            });

            // 5. Chuẩn hóa toàn bộ dấu câu Trung Quốc sang dấu câu Tiếng Việt
            line = NormalizeChinesePunctuation(line);

            // 6. Xóa triệt để 100% dấu "..." và "…" theo chuẩn TTS ngữ cảnh
            line = EliminateEllipsesForTtsContext(line, ref fixes);

            // 7. Nếu được yêu cầu chốt chặn cuối, dọn sạch 100% chữ Hán lẻ còn sót
            if (stripResidualChinese && CjkCharactersRegex().IsMatch(line))
            {
                fixes += CjkCharactersRegex().Count(line);
                line = StripResidualChineseCharacters(line);
            }

            line = Regex.Replace(line, @"\s{2,}", " ").Trim();
            if (!string.IsNullOrWhiteSpace(line) && ! Regex.IsMatch(line, @"^[\p{P}\s]+$"))
                output.Add(line);
        }

        totalFixes = fixes;
        return output;
    }

    public static string StripResidualChineseCharacters(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var cleaned = NormalizeChinesePunctuation(text);
        // Xóa ngoặc đơn chứa toàn chữ Hán chú thích kiểu "Hạ Phồn Tinh (夏繁星)" -> "Hạ Phồn Tinh"
        cleaned = Regex.Replace(cleaned, @"\(\s*[\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF\s,]+\s*\)", "");
        cleaned = CjkCharactersRegex().Replace(cleaned, " ");
        cleaned = Regex.Replace(cleaned, @"\s+([,\.\!\?\:\;”""\)])", "$1");
        cleaned = Regex.Replace(cleaned, @"([“""\(])\s+", "$1");
        cleaned = Regex.Replace(cleaned, @"\s{2,}", " ").Trim();
        return cleaned;
    }

    private static string NormalizeChinesePunctuation(string line)
    {
        return line
            .Replace('。', '.')
            .Replace('，', ',')
            .Replace('？', '?')
            .Replace('！', '!')
            .Replace('、', ',')
            .Replace('：', ':')
            .Replace('；', ';')
            .Replace('（', '(')
            .Replace('）', ')')
            .Replace('「', '“')
            .Replace('」', '”')
            .Replace('『', '“')
            .Replace('』', '”')
            .Replace("【", "(")
            .Replace("】", ")");
    }

    private static string EliminateEllipsesForTtsContext(string line, ref int fixes)
    {
        if (!line.Contains('.') && !line.Contains('…') && !line.Contains('⋯') && !line.Contains('．'))
            return line;

        string current = line;

        // Giữa câu: nếu từ trước và từ sau giống nhau ("Ngươi… ngươi" -> "Ngươi, ngươi"), hoặc khác nhau ("Đợi… chậm một chút" -> "Đợi, chậm một chút")
        if (MidSentenceEllipsisRegex().IsMatch(current))
        {
            current = MidSentenceEllipsisRegex().Replace(current, "${w1}, ${w2}");
            fixes++;
        }

        // Mọi dấu `...`, `..`, `. . .`, `…` còn lại ở cuối câu / trước đóng ngoặc -> chuyển thành dấu chấm đơn `.` (hoặc giữ `?` / `!` nếu đứng liền sau `?...` / `!...`)
        if (AnyRemainingEllipsisRegex().IsMatch(current))
        {
            current = Regex.Replace(current, @"([\?\!])\s*(?:…+|．．．|⋯+|\.\s+\.\s+\.|\.{2,})", "$1");
            current = AnyRemainingEllipsisRegex().Replace(current, ".");
            current = current.Replace(",.", ".").Replace(":.", ":").Replace(";.", ".");
            current = Regex.Replace(current, @"\.{2,}", ".");
            fixes++;
        }

        // Rút gọn chuỗi "???" hoặc "!!!" thành dấu đơn chuẩn TTS
        current = Regex.Replace(current, @"\?{2,}", "?");
        current = Regex.Replace(current, @"\!{2,}", "!");
        current = Regex.Replace(current, @"[\?\!]{2,}", "?!");

        return current;
    }

    private static List<(string Cn, string Vi)> BuildKnownChineseToVietnamesePairs(CharacterRegistryStore? characterStore)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        if (characterStore is not null)
        {
            foreach (var item in characterStore.GetRankedCharacters())
            {
                if (!string.IsNullOrWhiteSpace(item.SourceCn) && !string.IsNullOrWhiteSpace(item.LockedVi))
                    dict[item.SourceCn] = item.LockedVi;

                foreach (var v in item.AuthorTypoVariantsCn.Where(x => !string.IsNullOrWhiteSpace(x)))
                    dict[v] = item.LockedVi;
            }
        }

        return dict
            .OrderByDescending(kv => kv.Key.Length)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();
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
                if (!CharacterRegistryStore.TrySanitizeCharacterName(chItem.LockedVi, null, out var cleanVi, out _))
                    continue;

                lockedPairs[chItem.SourceCn] = cleanVi;
                foreach (var typoVar in chItem.AuthorTypoVariantsCn.Where(v => v.Length >= 2))
                    lockedPairs[typoVar] = cleanVi;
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
            warnings.Add($"Nghi vấn dịch thiếu nội dung ({viChars:N0} ký tự Việt / {currentSource.CleanedBody.Length:N0} chữ Trung gốc).");
        }

        if (NovelTextNormalizer.ContainsResidualChinese(fullCurrentText) || NovelTextNormalizer.ContainsResidualChinese(currentTranslated.ChapterTitleVi))
        {
            warnings.Add("Còn sót ký tự chữ Hán trong chương này, cần dịch lại sạch 100% sang Tiếng Việt.");
        }

        string badge = warnings.Count == 0
            ? $"✅ Khớp mạch ({(prevTranslated is not null ? "N-1" : "Đầu")}↔{(nextTranslated is not null ? "N+1" : "Cuối")})"
            : $"⚠️ Cảnh báo mạch ({warnings.Count})";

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
            {
                sb.Append(m.Groups[1].Value).Append(' ');
            }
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
    [GeneratedRegex(@"[\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF]")]
    private static partial Regex RemainingCjkRegex();

    [GeneratedRegex(@"(?:…|⋯|\.{3,}|\.\s+\.\s+\.)")]
    private static partial Regex ForbiddenEllipsisRegex();

    public static void ValidateFinalNovelOutput(string finalNovelMarkdown, SeriesProfile series, QaReport report)
    {
        int cjkHits = RemainingCjkRegex().Count(finalNovelMarkdown);
        if (cjkHits > 0)
        {
            report.Issues.Add(new QaIssue
            {
                Severity = QaSeverity.Error,
                RuleCode = "REMAINING_CJK",
                Message = $"Phát hiện {cjkHits} ký tự tiếng Trung chưa được xóa/dịch trong bản xuất Tiếng Việt!",
                AffectedCount = cjkHits
            });
        }

        int ellipsisHits = ForbiddenEllipsisRegex().Count(finalNovelMarkdown);
        if (ellipsisHits > 0)
        {
            report.Issues.Add(new QaIssue
            {
                Severity = QaSeverity.Error,
                RuleCode = "FORBIDDEN_TTS_ELLIPSIS",
                Message = $"Phát hiện {ellipsisHits} dấu ba chấm ('...' hoặc '…') gây ảnh hưởng đọc TTS!",
                AffectedCount = ellipsisHits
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
