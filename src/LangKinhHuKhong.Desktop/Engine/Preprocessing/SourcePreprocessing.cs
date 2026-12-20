using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LangKinhHuKhong.Desktop.Engine.Models;

namespace LangKinhHuKhong.Desktop.Engine.Preprocessing;

public static partial class SourceCleanerAndParser
{
    [GeneratedRegex(@"<(script|style)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptOrStyleBlockRegex();

    [GeneratedRegex(@"<br\s*/?>|</p>|</div>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlLineBreakTagRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex GenericHtmlTagRegex();

    // Nhận diện dòng tiêu đề chương (hỗ trợ cả Markdown #, ##, ###, **...**):
    // Ví dụ: "## 第 1 章 美艳少妇", "第1912章 ...", "第一千九百一十二章 ...", "Chương 1912: ..."
    [GeneratedRegex(@"^\s*(?:#{1,6}\s+|\*{1,2}\s*)?(?:(?<cnPrefix>第)\s*(?<num>[0-9０-９一二三四五六七八九十百千萬万零〇兩两]+)\s*[章節节回集]|(?<viPrefix>Chương|Chuong|Hồi)\s*(?<numVi>\d+))\s*[:：\-—\.\s]*(?<title>.*?)(?:\*{1,2})?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterHeadingRegex();

    [GeneratedRegex(@"[\(\（\[]\s*(?<part>\d+)\s*/\s*(?<total>\d+)\s*[\)\）\]]\s*$")]
    private static partial Regex SplitPartSuffixRegex();

    private static readonly string[] StandaloneJunkLinePrefixes =
    [
        "溫馨提示", "温馨提示",
        "VIP會員免廣告", "VIP会员免广告",
        "請記住本站域名", "请记住本站域名",
        "最新網址", "最新网址",
        "永久網址", "永久网址",
        "手機閱讀", "手机阅读",
        "本章未完", "請點擊下一頁", "请点击下一页",
        "一秒記住", "一秒记住",
        "天才一秒記住", "天才一秒记住",
        "投推薦票", "投推荐票", "加入書籤", "加入书签"
    ];

    private static readonly Regex StandaloneUrlAdLineRegex = new(
        @"^\s*(?:https?://|www\.)\S+\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string CleanWebNoise(string rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
            return string.Empty;

        var text = ScriptOrStyleBlockRegex().Replace(rawInput, string.Empty);
        text = HtmlLineBreakTagRegex().Replace(text, "\n");
        text = GenericHtmlTagRegex().Replace(text, string.Empty);
        text = System.Net.WebUtility.HtmlDecode(text);

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var cleanedLines = new List<string>(lines.Length);

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                if (cleanedLines.Count > 0 && cleanedLines[^1].Length > 0)
                    cleanedLines.Add(string.Empty);
                continue;
            }

            if (IsStandaloneWebJunkLine(trimmed))
                continue;

            cleanedLines.Add(trimmed);
        }

        return string.Join('\n', cleanedLines).Trim();
    }

    private static bool IsStandaloneWebJunkLine(string trimmedLine)
    {
        bool looksLikeDialogue =
            trimmedLine.Contains('“') || trimmedLine.Contains('”') ||
            trimmedLine.Contains('「') || trimmedLine.Contains('」') ||
            trimmedLine.Contains('『') || trimmedLine.Contains('』') ||
            trimmedLine.StartsWith('"');

        if (looksLikeDialogue)
            return false;

        if (StandaloneUrlAdLineRegex.IsMatch(trimmedLine))
            return true;

        foreach (var prefix in StandaloneJunkLinePrefixes)
        {
            if (trimmedLine.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
            if (trimmedLine.Length <= 90 && trimmedLine.Contains(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static (List<SourceChapter> Chapters, List<string> BatchWarnings) ParseAndMergeChapters(string rawText)
    {
        var batchWarnings = new List<string>();
        var cleaned = CleanWebNoise(rawText);
        if (string.IsNullOrWhiteSpace(cleaned))
            return ([], ["Nguồn đầu vào rỗng sau khi làm sạch."]);

        var lines = cleaned.Split('\n');
        var rawSegments = new List<(int? Number, string Header, string Title, List<string> BodyLines)>();

        int? currentNum = null;
        string currentHeader = string.Empty;
        string currentTitle = string.Empty;
        var currentBody = new List<string>();
        bool foundAnyHeading = false;

        void FlushCurrent()
        {
            if (!foundAnyHeading && currentBody.Count == 0)
                return;

            var bodyJoined = string.Join('\n', currentBody).Trim();
            if (!string.IsNullOrEmpty(currentHeader) || !string.IsNullOrEmpty(bodyJoined))
            {
                rawSegments.Add((currentNum, currentHeader, currentTitle, [.. currentBody]));
            }
        }

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            var match = trimmed.Length <= 140 ? ChapterHeadingRegex().Match(trimmed) : Match.Empty;
            if (match.Success)
            {
                if (foundAnyHeading)
                {
                    FlushCurrent();
                    currentBody.Clear();
                }
                else
                {
                    var preLines = currentBody.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
                    int preChars = preLines.Sum(l => l.Length);
                    if (preLines.Count > 0 && (preChars > 200 || preLines.Count > 5))
                    {
                        FlushCurrent();
                    }
                    currentBody.Clear();
                }

                foundAnyHeading = true;
                currentHeader = trimmed.TrimStart('#', '*', ' ').TrimEnd('*', ' ');

                var numRaw = match.Groups["num"].Success ? match.Groups["num"].Value : match.Groups["numVi"].Value;
                currentNum = TryParseChineseOrArabicNumber(numRaw);

                var titlePart = match.Groups["title"].Value.Trim();
                var splitMatch = SplitPartSuffixRegex().Match(titlePart);
                if (splitMatch.Success)
                {
                    titlePart = titlePart[..splitMatch.Index].Trim();
                }

                currentTitle = titlePart;
            }
            else
            {
                currentBody.Add(trimmed);
            }
        }

        FlushCurrent();

        if (rawSegments.Count == 0)
            return ([], ["Không tìm thấy nội dung truyện hợp lệ."]);

        var mergedChapters = new List<SourceChapter>();
        for (int i = 0; i < rawSegments.Count; i++)
        {
            var seg = rawSegments[i];
            var bodyParagraphs = NormalizeParagraphs(seg.BodyLines);
            var notes = new List<string>();

            while (i + 1 < rawSegments.Count &&
                   seg.Number.HasValue &&
                   rawSegments[i + 1].Number == seg.Number)
            {
                var nextSeg = rawSegments[i + 1];
                var nextParagraphs = NormalizeParagraphs(nextSeg.BodyLines);
                int overlapRemoved = RemoveBoundaryTechnicalOverlap(bodyParagraphs, nextParagraphs);
                bodyParagraphs.AddRange(nextParagraphs.Skip(overlapRemoved));
                notes.Add($"Đã ghép phần chia trang của chương {seg.Number} (loại bỏ {overlapRemoved} đoạn trùng kỹ thuật ở mép nối).");
                i++;
            }

            var finalBody = string.Join("\n\n", bodyParagraphs).Trim();
            bool truncated = DetectPossibleTruncatedEnding(finalBody);
            if (truncated)
            {
                notes.Add($"CẢNH BÁO ĐỨT NGUỒN: Cuối chương {(seg.Number?.ToString() ?? "(không số)")} kết thúc không có dấu đóng câu chuẩn.");
            }

            mergedChapters.Add(new SourceChapter
            {
                ChapterNumber = seg.Number,
                RawHeader = string.IsNullOrWhiteSpace(seg.Header) ? "Chương lẻ" : SplitPartSuffixRegex().Replace(seg.Header, string.Empty).Trim(),
                RawTitle = seg.Title,
                CleanedBody = finalBody,
                ContentHash = ComputeSha256(finalBody),
                PreProcessNotes = notes,
                PossibleTruncatedEnding = truncated
            });
        }

        int? prevNum = null;
        foreach (var ch in mergedChapters)
        {
            if (ch.ChapterNumber.HasValue && prevNum.HasValue)
            {
                if (ch.ChapterNumber.Value < prevNum.Value)
                {
                    batchWarnings.Add($"ĐẢO THỨ TỰ CHƯƠNG: Chương {ch.ChapterNumber} nằm sau Chương {prevNum}.");
                }
                else if (ch.ChapterNumber.Value > prevNum.Value + 1)
                {
                    batchWarnings.Add($"THIẾU CHƯƠNG GIỮA CHỪNG: Nhảy từ Chương {prevNum} sang Chương {ch.ChapterNumber}.");
                }
            }
            if (ch.ChapterNumber.HasValue)
                prevNum = ch.ChapterNumber;
        }

        return (mergedChapters, batchWarnings);
    }

    private static List<string> NormalizeParagraphs(List<string> lines)
        => lines.Select(l => l.Trim()).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();

    private static int RemoveBoundaryTechnicalOverlap(List<string> tailList, List<string> headList)
    {
        int maxWindow = Math.Min(5, Math.Min(tailList.Count, headList.Count));
        for (int k = maxWindow; k >= 1; k--)
        {
            bool allMatch = true;
            for (int j = 0; j < k; j++)
            {
                if (!string.Equals(tailList[tailList.Count - k + j], headList[j], StringComparison.Ordinal))
                {
                    allMatch = false;
                    break;
                }
            }
            if (allMatch) return k;
        }
        return 0;
    }

    private static bool DetectPossibleTruncatedEnding(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return true;
        char last = body.TrimEnd()[^1];
        const string validEndings = "。？！.?!…”」』)）】";
        return !validEndings.Contains(last);
    }

    public static string ComputeSha256(string content)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    public static int? TryParseChineseOrArabicNumber(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var normalized = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim())
        {
            if (ch >= '０' && ch <= '９')
                normalized.Append((char)('0' + (ch - '０')));
            else
                normalized.Append(ch);
        }

        var str = normalized.ToString();
        if (int.TryParse(str, out int arabic))
            return arabic;

        var digitMap = new Dictionary<char, int>
        {
            ['零'] = 0, ['〇'] = 0,
            ['一'] = 1, ['二'] = 2, ['兩'] = 2, ['两'] = 2,
            ['三'] = 3, ['四'] = 4, ['五'] = 5,
            ['六'] = 6, ['七'] = 7, ['八'] = 8, ['九'] = 9
        };
        var unitMap = new Dictionary<char, int>
        {
            ['十'] = 10, ['百'] = 100, ['千'] = 1000, ['萬'] = 10000, ['万'] = 10000
        };

        int result = 0;
        int section = 0;
        int currentDigit = 0;
        bool matchedAny = false;

        foreach (char c in str)
        {
            if (digitMap.TryGetValue(c, out int d))
            {
                currentDigit = d;
                matchedAny = true;
            }
            else if (unitMap.TryGetValue(c, out int u))
            {
                matchedAny = true;
                if (u == 10000)
                {
                    section = (section + currentDigit) * u;
                    result += section;
                    section = 0;
                }
                else
                {
                    if (currentDigit == 0 && u == 10 && section == 0)
                        currentDigit = 1;
                    section += currentDigit * u;
                }
                currentDigit = 0;
            }
            else
            {
                return null;
            }
        }

        return matchedAny ? result + section + currentDigit : null;
    }
}

public static class SmartChunker
{
    public static List<ChapterChunk> SplitChapterIntoChunks(SourceChapter chapter, int maxCharsPerChunk)
    {
        if (maxCharsPerChunk < 500)
            maxCharsPerChunk = 500;

        var paragraphs = chapter.CleanedBody
            .Split(["\n\n", "\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var rawChunks = new List<string>();
        var currentLines = new List<string>();
        int currentLen = 0;

        foreach (var para in paragraphs)
        {
            if (para.Length > maxCharsPerChunk && currentLines.Count == 0)
            {
                foreach (var sub in SplitGiantParagraphSafely(para, maxCharsPerChunk))
                    rawChunks.Add(sub);
                continue;
            }

            if (currentLen + para.Length + 2 > maxCharsPerChunk && currentLines.Count > 0)
            {
                rawChunks.Add(string.Join("\n\n", currentLines));
                currentLines.Clear();
                currentLen = 0;
            }

            currentLines.Add(para);
            currentLen += para.Length + 2;
        }

        if (currentLines.Count > 0)
            rawChunks.Add(string.Join("\n\n", currentLines));

        if (rawChunks.Count == 0)
            rawChunks.Add(string.Empty);

        var result = new List<ChapterChunk>(rawChunks.Count);
        for (int i = 0; i < rawChunks.Count; i++)
        {
            result.Add(new ChapterChunk
            {
                ChapterNumber = chapter.ChapterNumber,
                RawHeader = chapter.RawHeader,
                ChunkIndex = i + 1,
                TotalChunks = rawChunks.Count,
                SourceText = rawChunks[i]
            });
        }

        return result;
    }

    private static IEnumerable<string> SplitGiantParagraphSafely(string giantPara, int maxChars)
    {
        int start = 0;
        while (start < giantPara.Length)
        {
            int remaining = giantPara.Length - start;
            if (remaining <= maxChars)
            {
                yield return giantPara[start..].Trim();
                yield break;
            }

            int searchEnd = start + maxChars;
            int cutPos = giantPara.LastIndexOfAny(['。', '！', '？', '”', '」'], searchEnd, Math.Min(maxChars, searchEnd - start));
            cutPos = cutPos <= start ? searchEnd : cutPos + 1;

            yield return giantPara[start..cutPos].Trim();
            start = cutPos;
        }
    }
}

public sealed partial class NaturalStringComparer : IComparer<string?>
{
    public static readonly NaturalStringComparer Instance = new();

    [GeneratedRegex(@"(\d+)|(\D+)")]
    private static partial Regex TokenRegex();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        var xMatches = TokenRegex().Matches(x);
        var yMatches = TokenRegex().Matches(y);

        int min = Math.Min(xMatches.Count, yMatches.Count);
        for (int i = 0; i < min; i++)
        {
            var xs = xMatches[i].Value;
            var ys = yMatches[i].Value;

            if (long.TryParse(xs, out long xn) && long.TryParse(ys, out long yn))
            {
                int numCmp = xn.CompareTo(yn);
                if (numCmp != 0) return numCmp;
            }
            else
            {
                int strCmp = string.Compare(xs, ys, StringComparison.OrdinalIgnoreCase);
                if (strCmp != 0) return strCmp;
            }
        }

        return xMatches.Count.CompareTo(yMatches.Count);
    }
}

/// <summary>
/// Phân giải biểu thức chọn chương linh hoạt kiểu "#4, #8, #9-#15, #50" hoặc "4, 8, 9-15, 50".
/// </summary>
public static partial class ChapterSelectionParser
{
    [GeneratedRegex(@"^(?:ch(?:ương)?\s*)?#?\s*(?<start>\d+)\s*(?:(?:-|–|—|\.\.|~|đến|to)\s*(?:ch(?:ương)?\s*)?#?\s*(?<end>\d+))?$", RegexOptions.IgnoreCase)]
    private static partial Regex RangeOrSingleTokenRegex();

    public static SortedSet<int> ParseChapterSpec(string? spec)
    {
        var result = new SortedSet<int>();
        if (string.IsNullOrWhiteSpace(spec))
            return result;

        var tokens = spec.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var tok in tokens)
        {
            var m = RangeOrSingleTokenRegex().Match(tok);
            if (!m.Success)
            {
                // Hỗ trợ trường hợp gõ cách nhau bằng khoảng trắng: "#4 #8 #50"
                foreach (var sub in tok.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var sm = RangeOrSingleTokenRegex().Match(sub);
                    if (sm.Success)
                        AddMatchToSet(sm, result);
                }
                continue;
            }

            AddMatchToSet(m, result);
        }

        return result;
    }

    private static void AddMatchToSet(Match m, SortedSet<int> set)
    {
        if (!int.TryParse(m.Groups["start"].Value, out int start) || start <= 0)
            return;

        if (m.Groups["end"].Success && int.TryParse(m.Groups["end"].Value, out int end) && end > 0)
        {
            int lo = Math.Min(start, end);
            int hi = Math.Max(start, end);
            // Chặn an toàn tránh gõ nhầm số hàng triệu gây treo RAM
            hi = Math.Min(hi, lo + 20000);
            for (int n = lo; n <= hi; n++)
                set.Add(n);
        }
        else
        {
            set.Add(start);
        }
    }
}
