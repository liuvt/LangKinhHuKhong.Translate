using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LangKinhHuKhong.Desktop.Engine.Memory;
using LangKinhHuKhong.Desktop.Engine.Models;

namespace LangKinhHuKhong.Desktop.Engine.AiClient;

public interface IAiTranslatorClient
{
    void NotifyChapterBoundary(int? chapterNumber) { }

    Task<(ChunkTranslationPayload Payload, ApiUsageStats Usage)> TranslateChunkAsync(
        string cachedSystemPrompt,
        ChapterChunk chunk,
        TranslationOptions options,
        CancellationToken cancellationToken = default);

    async Task<(List<ChunkTranslationPayload> Payloads, ApiUsageStats Usage)> TranslateMultiChapterBatchAsync(
        string cachedSystemPrompt,
        MultiChapterBatchRequest batch,
        TranslationOptions options,
        CancellationToken cancellationToken = default)
    {
        var results = new List<ChunkTranslationPayload>(batch.Chapters.Count);
        var totalUsage = new ApiUsageStats();
        string rollingTail = batch.PreviousTranslatedTail;

        for (int i = 0; i < batch.Chapters.Count; i++)
        {
            var src = batch.Chapters[i];
            var singleChunk = new ChapterChunk
            {
                ChapterNumber = src.ChapterNumber,
                RawHeader = src.RawHeader,
                ChunkIndex = 1,
                TotalChunks = 1,
                SourceText = src.CleanedBody,
                PreviousTranslatedTail = rollingTail,
                NextChapterAnchorHead = i == batch.Chapters.Count - 1 ? batch.NextChapterAnchorHead : string.Empty,
                CharacterGlossaryBlock = batch.CharacterGlossaryBlock,
                StorylineContextBlock = batch.StorylineContextBlock
            };

            var (payload, usage) = await TranslateChunkAsync(cachedSystemPrompt, singleChunk, options, cancellationToken);
            results.Add(payload);
            totalUsage.Accumulate(usage);
            if (payload.Paragraphs.Count > 0)
                rollingTail = string.Join("\n", payload.Paragraphs.TakeLast(3));
        }

        return (results, totalUsage);
    }
}

public static class DnaPromptBuilder
{
    public static string BuildImmutableSystemPrompt(
        string dnaMarkdownContent,
        TranslationOptions options,
        bool forceCompactKernel = false,
        bool requestInitialStyleAnalysis = false)
    {
        bool useCompact = forceCompactKernel || options.UseCompactDnaKernelForFreeApis;
        var sb = new StringBuilder(useCompact ? 6800 : dnaMarkdownContent.Length + 3600);

        if (useCompact)
        {
            sb.AppendLine(BuildDistilledLiteraryDnaKernel());
            string dynamicStyleAndTrending = StoryStyleDnaStore.ExtractActiveStyleAndQuotesForCompactPrompt(dnaMarkdownContent);
            if (!string.IsNullOrWhiteSpace(dynamicStyleAndTrending))
            {
                sb.AppendLine();
                sb.AppendLine(dynamicStyleAndTrending);
                sb.AppendLine();
            }
        }
        else
        {
            sb.AppendLine("=== STYLE TRUYỆN (DNA) — QUY CHUẨN DỊCH THUẬT, THOẠI TRENDING & CHUẨN TTS NGỮ CẢNH ===");
            sb.AppendLine(dnaMarkdownContent.Trim());
            sb.AppendLine();
        }

        sb.AppendLine("=== CHỈ THỊ CỨNG BẮT BUỘC (100% TIẾNG VIỆT • CHUẨN TTS NGỮ CẢNH • KHÔNG DẤU BA CHẤM) ===");
        sb.AppendLine("- Nếu mô hình có bước suy nghĩ (<think>), CHỈ suy nghĩ tối đa 2-3 dòng dưới 60 từ rồi xuất thẳng bản dịch.");
        sb.AppendLine("- CAM KẾT 100% TIẾNG VIỆT SẠCH: Tuyệt đối KHÔNG để tồn tại bất kỳ chữ Hán (tiếng Trung) nào trong tiêu đề chương hay nội dung truyện. Mọi tên người, địa danh, biển hiệu, tiếng lóng, thán từ phải dịch sạch 100% sang Tiếng Việt.");
        sb.AppendLine("- CHUẨN TTS NGỮ CẢNH & CẤM TUYỆT ĐỐI DẤU '...': Tuyệt đối KHÔNG sử dụng dấu ba chấm (\"...\" hoặc \"…\") và KHÔNG dùng dấu sao Markdown (*...*) ở bất kỳ đâu trong bản dịch để tránh làm lỗi ngắt nhịp máy đọc TTS! Những chỗ ngập ngừng hoặc bỏ lửng phải chuyển thành dấu phẩy, dấu chấm, dấu chấm than hoặc diễn đạt bằng lời văn (VD: thay vì “Đợi... chậm chút...” hãy viết “Đợi đã, chậm một chút!”).");
        sb.AppendLine("- TỰ ĐỘNG BỔ SUNG CÂU DẪN CHUYỂN MẠCH: Khi mạch truyện chuyển cảnh, nhảy thời gian, đổi không gian hoặc nối qua đoạn cắt cảnh đột ngột, tự động mở đầu đoạn chuyển bằng câu dẫn Tiếng Việt mượt mà hợp ngữ cảnh (ví dụ: \"Một lúc sau,\", \"Không lâu sau đó,\", \"Tại một nơi nào đó,\", \"Cùng lúc ấy, ở một nơi khác,\", \"Sáng hôm sau,\") để người nghe TTS luôn bắt kịp dòng chảy câu chuyện.");
        sb.AppendLine("- VIỆT HÓA THOẠI HAY & TRENDING MXH VIỆT NAM TÙY NGỮ CẢNH: Khi gặp câu thoại đắt, câu cà khịa, tung hứng hài hước hoặc lời thoại cao trào, hãy dịch thoát ý tự nhiên theo kho câu thoại hay & câu Trending mạng xã hội Việt Nam phù hợp đúng bối cảnh thời đại và tính cách nhân vật.");

        var seriesRule = options.Series == SeriesProfile.CaoDuong
            ? "BỘ TRUYỆN: Cao Dương. KHÓA CỨNG: 迦葉/Ca Diệp/Ca Diếp -> Già Diệp; 大燕/Đại Yên -> Đại Yến; 尺破天/Xích Phá Thiên/Thước Phá Thiên -> Thức Phá Thiên; Yên Vô Song -> Yến Vô Song; 武曌 -> Võ Chiếu; 楚凝玉 -> Sở Ninh Ngọc; 崔星河 -> Thôi Tinh Hà; 高陽 -> Cao Dương."
            : "BỘ TRUYỆN: Tiểu thuyết độc lập. Bám sát [DANH SÁCH TÊN NHÂN VẬT & XƯNG HÔ] và [HỒ SƠ MẠCH TRUYỆN] ở User Prompt; KHÔNG mang tên riêng của bộ Cao Dương áp sang truyện này.";

        sb.AppendLine($"- {seriesRule}");

        if (requestInitialStyleAnalysis)
        {
            sb.AppendLine("- TỰ ĐỘNG PHÂN TÍCH STYLE TRUYỆN CHO CÁC CHƯƠNG ĐẦU: Vì file Style DNA chưa khóa phong cách riêng của bộ truyện này, sau khi dịch xong hãy bắt buộc ghi 1 dòng @STYLE tóm lược Thể loại, Tông giọng chủ đạo, Nhịp câu TTS và Quy ước xưng hô cốt lõi của truyện để hệ thống lưu cố định vào file Style DNA.");
        }

        if (options.UseLightweightTagMode)
        {
            sb.AppendLine("""
=== ĐỊNH DẠNG ĐẦU RA GỌN SẠCH (KHÔNG DÙNG JSON, KHÔNG BỌC ```) ===
1. Dòng đầu tiên của mỗi chương (khi dịch đầu chương):
   @TITLE: Chương <Số>: <Tiêu đề Tiếng Việt sạch 100%, không chữ Hán, không dấu ...>
2. Ngay bên dưới là TOÀN BỘ 100% các đoạn văn truyện Tiếng Việt đã dịch đầy đủ, chuẩn ngữ cảnh TTS, có câu dẫn chuyển mạch mượt mà và tuyệt đối KHÔNG chứa chữ Hán hay dấu "..." / "…".
3. Sau khi đã dịch xong dòng truyện cuối cùng của chương/phần đó, ghi các thẻ hậu kiểm sau:
   - 1 dòng tóm tắt mạch truyện vừa diễn ra để lưu nối mạch cho chương kế tiếp:
     @PLOT: <Tóm tắt 1-2 câu diễn biến cốt lõi và trạng thái cuối đoạn>
   - (Tùy chọn) 1 đến 2 câu thoại hay / câu Việt hóa Trending sắc sảo nhất trong bản dịch:
     @QUOTE: <Nhân vật> | <Điểm 1-10> | <Ngữ cảnh/Sắc thái> | <Câu thoại Tiếng Việt không dấu ...> | <Câu gốc Trung>
   - (Khi phân tích chương đầu hoặc khi phát hiện nét phong cách mới cần khóa vào Style DNA):
     @STYLE: <Thể loại, giọng văn chủ đạo, nhịp TTS & quy tắc xưng hô cốt lõi của bộ truyện>
   - (Khi Việt hóa được 1 câu thoại Trending MXH Việt Nam cực hợp ngữ cảnh đáng lưu vào kho Style DNA):
     @TREND: <Ngữ cảnh áp dụng> | <Câu thoại hay / câu Trending Tiếng Việt>
   - Các nhân vật / địa danh xuất hiện (CHỈ ghi Tên Việt thuần túy ở cột giữa, mô tả vai trò để sau dấu |):
     @ENTITY: <Tên Hán> -> <Tên riêng Tiếng Việt> | <Vai trò & cặp xưng hô cố định>
   - NẾU phát hiện tác giả gõ nhầm chữ đồng âm/sai 1 chữ Hán đối với nhân vật quen thuộc, vẫn dịch theo Tên Việt chuẩn và ghi:
     @TYPO: <Chữ Hán viết nhầm> -> <Chữ Hán gốc chuẩn> | <Tên Việt chuẩn> | <Lý do>
""");
        }
        else
        {
            sb.AppendLine("""
TRẢ VỀ DUY NHẤT 1 JSON OBJECT HỢP LỆ (json):
{"chapter_title_vi":"...","paragraphs":["Đoạn văn 1","Đoạn văn 2"],"plot_summary":"...","style_notes":["..."],"trending_additions":["Ngữ cảnh | Câu thoại"],"highlight_quotes":[{"speaker":"...","quote_vi":"...","source_cn":"...","category":"...","score":9}],"new_entities":[{"cn":"...","vi":"...","note":"..."}],"author_typos":[{"typo_cn":"...","canonical_cn":"...","canonical_vi":"...","reason":"..."}],"source_warnings":[]}
""");
        }

        return sb.ToString();
    }

    private static string BuildDistilledLiteraryDnaKernel()
    {
        return """
=== HẠT NHÂN STYLE TRUYỆN (DNA) — 100% TIẾNG VIỆT • CHUẨN TTS NGỮ CẢNH • TRENDING TỰ NHIÊN ===
1. BẢO TOÀN 100% NỘI DUNG & 0% CHỮ TRUNG QUỐC: Dịch trọn vẹn 100% mọi đoạn văn, tình tiết, lượt thoại, nội tâm, con số (`1 万 = 1 vạn`, `1 亿 = 100 triệu`). Tuyệt đối KHÔNG tóm tắt, KHÔNG bỏ sót câu và KHÔNG để sót bất kỳ chữ Hán nào.
2. CHUẨN TTS NGỮ CẢNH & CẤM DẤU "...": Câu văn giàu nhạc điệu, ngắt nghỉ dấu phẩy và dấu chấm dứt khoát, tự nhiên cho giọng đọc TTS. TUYỆT ĐỐI KHÔNG dùng dấu ba chấm (`...` hay `…`) và KHÔNG dùng dấu `*` Markdown trong thân truyện.
3. TỰ ĐỘNG BỔ SUNG CÂU DẪN CHUYỂN MẠCH: Khi truyện chuyển không gian, nhảy thời gian hoặc cắt cảnh đột ngột, tự động mở lời chuyển mạch tự nhiên hợp ngữ cảnh (ví dụ: "Một lúc sau,", "Không lâu sau đó,", "Tại một nơi nào đó,", "Cùng lúc ấy, ở một nơi khác,", "Sáng hôm sau,").
4. THOẠI HAY & TRENDING MXH VIỆT NAM THEO NGỮ CẢNH: Đối thoại đúng cá tính và khóa chặt cặp xưng hô xuyên suốt. Khi gặp câu cà khịa, lật kèo, thả thính hoặc miếng hài mạng Trung Quốc, Việt hóa thoát ý sang câu thoại sắc bén / câu Trending mạng xã hội Việt Nam hợp đúng ngữ cảnh nhân vật (ví dụ: "Không [sự việc] thì cũng đang trên đường [sự việc]", "Đứng hình mất năm giây", "Nghe thì vô lý nhưng lại rất thuyết phục"). Việt hóa các dòng ký hiệu `“???”`, `“……”` thành câu miêu tả biểu cảm tự nhiên.
""";
    }

    public static string BuildChunkUserPrompt(ChapterChunk chunk, bool useLightweightTagMode)
    {
        var sb = new StringBuilder(
            chunk.SourceText.Length +
            chunk.PreviousTranslatedTail.Length +
            chunk.CharacterGlossaryBlock.Length +
            chunk.StorylineContextBlock.Length + 850);

        sb.AppendLine($"[PHẦN DỊCH HIỆN TẠI]: Chương: {(chunk.ChapterNumber?.ToString() ?? "Không đánh số")} | Tiêu đề gốc: {chunk.RawHeader} | Phần: {chunk.ChunkIndex}/{chunk.TotalChunks}");

        AppendSharedContextBlocks(sb, chunk.StorylineContextBlock, chunk.CharacterGlossaryBlock, chunk.PreviousTranslatedTail, chunk.NextChapterAnchorHead);

        sb.AppendLine();
        sb.AppendLine(useLightweightTagMode
            ? "[VĂN BẢN TIẾNG TRUNG CẦN DỊCH ĐẦY ĐỦ 100% SANG TIẾNG VIỆT]:"
            : "[VĂN BẢN TIẾNG TRUNG CẦN DỊCH ĐẦY ĐỦ 100% SANG JSON]:");
        sb.AppendLine(chunk.SourceText.Trim());

        return sb.ToString();
    }

    public static string BuildMultiChapterBatchUserPrompt(MultiChapterBatchRequest batch)
    {
        int totalSrcLen = batch.Chapters.Sum(c => c.CleanedBody.Length + c.RawHeader.Length + 120);
        var sb = new StringBuilder(
            totalSrcLen +
            batch.PreviousTranslatedTail.Length +
            batch.CharacterGlossaryBlock.Length +
            batch.StorylineContextBlock.Length + 1400);

        int count = batch.Chapters.Count;
        string rangeLabel = string.Join(", ", batch.Chapters.Select((c, idx) => $"[#{idx + 1}: {c.RawHeader}]"));
        sb.AppendLine($"[GÓI DỊCH LIÊN TIẾP {count} CHƯƠNG TRONG 1 LƯỢT]: {rangeLabel}");

        AppendSharedContextBlocks(sb, batch.StorylineContextBlock, batch.CharacterGlossaryBlock, batch.PreviousTranslatedTail, batch.NextChapterAnchorHead);

        sb.AppendLine();
        sb.AppendLine($"[QUY TẮC BẮT BUỘC KHI DỊCH GÓI {count} CHƯƠNG — TUYỆT ĐỐI KHÔNG GỘP CHƯƠNG, KHÔNG RÚT GỌN]:");
        sb.AppendLine($"Bạn phải dịch ĐẦY ĐỦ 100% từng câu chữ của cả {count} chương theo thứ tự từ 1 đến {count}, nối mạch xưng hô xuyên suốt giữa các chương. Mỗi chương BẮT BUỘC mở đầu bằng đúng dòng đánh dấu:");
        sb.AppendLine("@CHAPTER_BEGIN: 1");
        sb.AppendLine("@TITLE: Chương <Số>: <Tiêu đề tiếng Việt chương 1>");
        sb.AppendLine("<Toàn bộ 100% các đoạn văn đã dịch đầy đủ của chương 1>");
        sb.AppendLine("@PLOT: <Tóm tắt 1-2 câu diễn biến chương 1>");
        sb.AppendLine("@QUOTE: <Nhân vật> | <Điểm 1-10> | <Sắc thái> | <Câu thoại đắt giá> | <Câu gốc Trung>");
        sb.AppendLine("@ENTITY: <Tên Hán> -> <Tên Việt> | <Vai trò & xưng hô>");
        sb.AppendLine($"... (lặp lại đúng khung @CHAPTER_BEGIN: 2 cho tới @CHAPTER_BEGIN: {count})");

        for (int i = 0; i < count; i++)
        {
            var ch = batch.Chapters[i];
            sb.AppendLine();
            sb.AppendLine($"=== @CHAPTER_BEGIN: {i + 1} | Chương số: {(ch.ChapterNumber?.ToString() ?? (i + 1).ToString())} | Tiêu đề gốc: {ch.RawHeader} ===");
            sb.AppendLine(ch.CleanedBody.Trim());
        }

        return sb.ToString();
    }

    private static void AppendSharedContextBlocks(
        StringBuilder sb,
        string storylineContextBlock,
        string characterGlossaryBlock,
        string previousTranslatedTail,
        string nextChapterAnchorHead)
    {
        if (!string.IsNullOrWhiteSpace(storylineContextBlock))
        {
            sb.AppendLine();
            sb.AppendLine("[HỒ SƠ MẠCH TRUYỆN & DIỄN BIẾN CÁC CHƯƠNG TRƯỚC ĐÓ]:");
            sb.AppendLine(storylineContextBlock);
        }

        if (!string.IsNullOrWhiteSpace(characterGlossaryBlock))
        {
            sb.AppendLine();
            sb.AppendLine("[DANH SÁCH TÊN NHÂN VẬT, TẦN SUẤT GỌI, XƯNG HÔ & CẢNH BÁO TÁC GIẢ VIẾT NHẦM — BẮT BUỘC ĐỒNG NHẤT 100%]:");
            sb.AppendLine(characterGlossaryBlock);
        }

        if (!string.IsNullOrWhiteSpace(previousTranslatedTail))
        {
            sb.AppendLine();
            sb.AppendLine("[ĐOẠN VĂN LIỀN TRƯỚC — CHỈ ĐỌC ĐỂ NỐI MẠCH VĂN PHONG & ĐỒNG BỘ XƯNG HÔ MƯỢT MÀ, TUYỆT ĐỐI KHÔNG DỊCH LẠI ĐOẠN NÀY]:");
            sb.AppendLine(previousTranslatedTail.Trim());
        }

        if (!string.IsNullOrWhiteSpace(nextChapterAnchorHead))
        {
            sb.AppendLine();
            sb.AppendLine("[MỐC ĐẦU CHƯƠNG KẾ TIẾP ĐÃ DỊCH — CHỈ ĐỌC ĐỂ ĐOẠN KẾT NỐI MẠCH KHỚP XƯNG HÔ SANG CHƯƠNG SAU, KHÔNG DỊCH ĐOẠN NÀY]:");
            sb.AppendLine(nextChapterAnchorHead.Trim());
        }
    }
}

public static partial class CompactTagStreamParser
{
    [GeneratedRegex(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlockRegex();

    [GeneratedRegex(@"^(?:={2,}\s*|#{1,4}\s*)?@CHAPTER_BEGIN\s*:\s*(?<idx>\d+).*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ChapterBeginDelimiterRegex();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    public static List<ChunkTranslationPayload> ParseMultiChapterBatchContent(string rawContent, int expectedCount)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
            return [];

        var cleaned = CleanThinkAndCodeFence(rawContent);
        var matches = ChapterBeginDelimiterRegex().Matches(cleaned);

        if (matches.Count >= 2)
        {
            var payloads = new List<ChunkTranslationPayload>(matches.Count);
            for (int i = 0; i < matches.Count; i++)
            {
                int start = matches[i].Index + matches[i].Length;
                int end = i + 1 < matches.Count ? matches[i + 1].Index : cleaned.Length;
                string slice = cleaned[start..end].Trim();
                if (!string.IsNullOrWhiteSpace(slice))
                    payloads.Add(ParseModelContent(slice));
            }
            return payloads;
        }

        // Dự phòng an toàn: Nếu mô hình quên ghi @CHAPTER_BEGIN nhưng ghi nhiều dòng @TITLE: cho từng chương
        var lines = cleaned.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var titleIndices = new List<int>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith("@TITLE:", StringComparison.OrdinalIgnoreCase))
                titleIndices.Add(i);
        }

        if (titleIndices.Count >= 2 && expectedCount >= 2)
        {
            var payloads = new List<ChunkTranslationPayload>(titleIndices.Count);
            for (int i = 0; i < titleIndices.Count; i++)
            {
                int startLine = titleIndices[i];
                int endLine = i + 1 < titleIndices.Count ? titleIndices[i + 1] : lines.Length;
                string slice = string.Join("\n", lines[startLine..endLine]).Trim();
                payloads.Add(ParseModelContent(slice));
            }
            return payloads;
        }

        return [ParseModelContent(cleaned)];
    }

    public static ChunkTranslationPayload ParseModelContent(string rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
            return new ChunkTranslationPayload();

        var strippedFence = CleanThinkAndCodeFence(rawContent);
        if (strippedFence.StartsWith('{') && strippedFence.EndsWith('}'))
        {
            try
            {
                var jsonPayload = JsonSerializer.Deserialize<ChunkTranslationPayload>(strippedFence, JsonOpts);
                if (jsonPayload is not null && (jsonPayload.Paragraphs.Count > 0 || !string.IsNullOrWhiteSpace(jsonPayload.ChapterTitleVi)))
                    return jsonPayload;
            }
            catch
            {
                // Rơi xuống parser dòng văn bản bên dưới
            }
        }

        var payload = new ChunkTranslationPayload();
        var lines = strippedFence.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            if (line.Contains("@CHAPTER_BEGIN", StringComparison.OrdinalIgnoreCase))
                continue;

            if (StartsWithTag(line, "@TITLE:", out var titleVal))
            {
                if (!string.IsNullOrWhiteSpace(titleVal) &&
                    !titleVal.Equals("NONE", StringComparison.OrdinalIgnoreCase) &&
                    !titleVal.Equals("N/A", StringComparison.OrdinalIgnoreCase))
                {
                    payload.ChapterTitleVi = titleVal;
                }
                continue;
            }

            if (StartsWithTag(line, "@QUOTE:", out var quoteVal) || StartsWithTag(line, "@HOOK:", out quoteVal))
            {
                var parts = quoteVal.Split('|', StringSplitOptions.TrimEntries);
                if (parts.Length >= 4)
                {
                    int score = int.TryParse(parts[1].Replace("/10", "").Trim(), out int s) ? Math.Clamp(s, 1, 10) : 8;
                    payload.HighlightQuotes.Add(new HighlightQuote
                    {
                        Speaker = parts[0],
                        Score = score,
                        Category = parts[2],
                        QuoteVi = parts[3].Trim('“', '”', '"'),
                        SourceCn = parts.Length > 4 ? parts[4] : string.Empty
                    });
                }
                continue;
            }

            if (StartsWithTag(line, "@ENTITY:", out var entVal))
            {
                string leftPart = entVal;
                string notePart = string.Empty;
                int pipeIdx = entVal.IndexOf('|');
                if (pipeIdx >= 0)
                {
                    leftPart = entVal[..pipeIdx].Trim();
                    notePart = entVal[(pipeIdx + 1)..].Trim();
                }

                var arrowSplit = leftPart.Split(["->", "=>", "→"], StringSplitOptions.TrimEntries);
                if (arrowSplit.Length >= 2 && !string.IsNullOrEmpty(arrowSplit[0]) && !string.IsNullOrEmpty(arrowSplit[1]))
                {
                    // Nếu AI viết dạng "夏繁星 -> Hạ Phồn Tinh -> Nữ chính" (2 mũi tên), gộp phần thứ 3 vào notePart
                    string rawViPart = arrowSplit[1];
                    if (arrowSplit.Length >= 3)
                    {
                        string extraArrowNote = string.Join(" • ", arrowSplit.Skip(2));
                        notePart = string.IsNullOrWhiteSpace(notePart) ? extraArrowNote : $"{extraArrowNote} • {notePart}";
                    }

                    if (CharacterRegistryStore.TrySanitizeCharacterName(rawViPart, notePart, out var cleanViName, out var cleanRoleNote))
                    {
                        payload.NewEntities.Add(new DetectedEntity
                        {
                            Cn = arrowSplit[0],
                            Vi = cleanViName,
                            Note = cleanRoleNote
                        });
                    }
                }
                continue;
            }

            if (StartsWithTag(line, "@STYLE:", out var styleVal))
            {
                if (!string.IsNullOrWhiteSpace(styleVal) && !styleVal.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                    payload.StyleNotes.Add(styleVal);
                continue;
            }

            if (StartsWithTag(line, "@TREND:", out var trendVal) || StartsWithTag(line, "@TRENDING:", out trendVal))
            {
                if (!string.IsNullOrWhiteSpace(trendVal) && !trendVal.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                    payload.TrendingAdditions.Add(trendVal);
                continue;
            }

            if (StartsWithTag(line, "@TYPO:", out var typoVal))
            {
                var pipes = typoVal.Split('|', StringSplitOptions.TrimEntries);
                var arrow = pipes[0].Split(["->", "=>", "→"], StringSplitOptions.TrimEntries);
                if (arrow.Length >= 2 && !string.IsNullOrEmpty(arrow[0]) && !string.IsNullOrEmpty(arrow[1]))
                {
                    payload.AuthorTypos.Add(new AuthorTypoAlert
                    {
                        TypoCn = arrow[0],
                        CanonicalCn = arrow[1],
                        CanonicalVi = pipes.Length >= 2 ? pipes[1] : string.Empty,
                        Reason = pipes.Length >= 3 ? pipes[2] : "Tác giả gõ nhầm chữ đồng âm/gần nét"
                    });
                }
                continue;
            }

            if (StartsWithTag(line, "@PLOT:", out var plotVal))
            {
                if (!string.IsNullOrWhiteSpace(plotVal) && !plotVal.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                {
                    payload.PlotSummary = string.IsNullOrWhiteSpace(payload.PlotSummary)
                        ? plotVal
                        : $"{payload.PlotSummary} {plotVal}";
                }
                continue;
            }

            if (StartsWithTag(line, "@WARN:", out var warnVal))
            {
                if (!string.IsNullOrWhiteSpace(warnVal) && !warnVal.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                    payload.SourceWarnings.Add(warnVal);
                continue;
            }

            if (line is "---" or "===" || line.StartsWith("@SCENE:", StringComparison.OrdinalIgnoreCase))
                continue;

            payload.Paragraphs.Add(line);
        }

        return payload;
    }

    private static string CleanThinkAndCodeFence(string rawContent)
    {
        var cleaned = ThinkBlockRegex().Replace(rawContent, string.Empty).Trim();
        int orphanCloseThink = cleaned.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (orphanCloseThink >= 0)
            cleaned = cleaned[(orphanCloseThink + 8)..].Trim();
        return StripCodeFence(cleaned);
    }

    private static bool StartsWithTag(string line, string tagPrefix, out string value)
    {
        if (line.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase))
        {
            value = line[tagPrefix.Length..].Trim();
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static string StripCodeFence(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("```"))
        {
            int firstNewline = trimmed.IndexOf('\n');
            if (firstNewline >= 0)
                trimmed = trimmed[(firstNewline + 1)..];
            if (trimmed.EndsWith("```"))
                trimmed = trimmed[..^3];
        }
        return trimmed.Trim();
    }
}

public static class ModelCatalogDiscovery
{
    private static readonly string[] DefaultGeminiSiblingQuotaCascade =
    [
        "gemini-3.8-flash",
        "gemini-4-hydrogen",
        "gemini-3.6-flash",
        "gemini-flash-latest",
        "gemini-3.5-flash-lite",
        "gemini-3.1-flash-lite",
        "gemma-4-31b-it",
        "gemma-3-27b-it"
    ];

    public static List<string> BuildGeminiSiblingQuotaCascade(string primaryModel, IReadOnlyList<string>? liveAvailableModels)
    {
        var ordered = new List<string>();
        if (!string.IsNullOrWhiteSpace(primaryModel))
            ordered.Add(primaryModel.Trim());

        if (liveAvailableModels is { Count: > 0 })
        {
            var liveSet = new HashSet<string>(liveAvailableModels, StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in DefaultGeminiSiblingQuotaCascade)
            {
                if (liveSet.Contains(candidate) && !ordered.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    ordered.Add(candidate);
            }

            foreach (var live in liveAvailableModels)
            {
                if ((live.Contains("flash", StringComparison.OrdinalIgnoreCase) ||
                     live.Contains("gemma-4-31b", StringComparison.OrdinalIgnoreCase) ||
                     live.Contains("gemma-3-27b", StringComparison.OrdinalIgnoreCase)) &&
                    !live.Contains("preview-tts", StringComparison.OrdinalIgnoreCase) &&
                    !live.Contains("image", StringComparison.OrdinalIgnoreCase) &&
                    !ordered.Contains(live, StringComparer.OrdinalIgnoreCase))
                {
                    ordered.Add(live);
                }
            }
        }
        else
        {
            foreach (var candidate in DefaultGeminiSiblingQuotaCascade)
            {
                if (!ordered.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    ordered.Add(candidate);
            }
        }

        return ordered;
    }

    public static async Task<List<string>> FetchAvailableModelsAsync(
        HttpClient httpClient,
        ProviderEndpointSlot slot,
        string? apiKey,
        CancellationToken cancellationToken = default)
    {
        var modelsUrl = $"{slot.BaseUrl.TrimEnd('/')}/models";
        using var req = new HttpRequestMessage(HttpMethod.Get, modelsUrl);
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

        using var resp = await httpClient.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode)
            return [];

        var json = await resp.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var rawIds = new List<string>();
        if (root.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in dataArr.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var idProp))
                {
                    var id = idProp.GetString();
                    if (!string.IsNullOrWhiteSpace(id))
                        rawIds.Add(NormalizeModelId(slot.Provider, id));
                }
            }
        }
        else if (root.TryGetProperty("models", out var modelsArr) && modelsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in modelsArr.EnumerateArray())
            {
                if (item.TryGetProperty("name", out var nameProp))
                {
                    var id = nameProp.GetString();
                    if (!string.IsNullOrWhiteSpace(id))
                        rawIds.Add(NormalizeModelId(slot.Provider, id));
                }
            }
        }

        return FilterAndRankForTranslation(slot.Provider, rawIds);
    }

    public static string? PickBestFallbackModel(AiProviderKind provider, IReadOnlyList<string> discoveredModels, string failedModel)
    {
        var candidates = discoveredModels.Where(m => !string.Equals(m, failedModel, StringComparison.OrdinalIgnoreCase)).ToList();
        return candidates.Count > 0
            ? candidates[0]
            : (provider == AiProviderKind.OpenRouterFree ? "openrouter/free" : null);
    }

    private static string NormalizeModelId(AiProviderKind provider, string id)
        => provider == AiProviderKind.GoogleGeminiFree && id.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? id["models/".Length..]
            : id;

    private static List<string> FilterAndRankForTranslation(AiProviderKind provider, List<string> rawIds)
    {
        var textModels = rawIds
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(id =>
                !id.Contains("embed", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("rerank", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("whisper", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("tts", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("orpheus", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("guard", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("safeguard", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("imagen", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("veo", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("cosmos", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("clip", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("aqa", StringComparison.OrdinalIgnoreCase))
            .ToList();

        return provider switch
        {
            AiProviderKind.GoogleGeminiFree => textModels
                .Where(id => id.Contains("gemini", StringComparison.OrdinalIgnoreCase) || id.Contains("gemma", StringComparison.OrdinalIgnoreCase))
                .Where(id => !id.Contains("1.5", StringComparison.OrdinalIgnoreCase) &&
                             !id.Contains("2.0", StringComparison.OrdinalIgnoreCase) &&
                             !id.Contains("2.5-flash", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(ScoreGeminiModel)
                .ToList(),

            AiProviderKind.NvidiaNimFree => textModels
                .OrderByDescending(ScoreNvidiaNimModel)
                .ToList(),

            AiProviderKind.OpenRouterFree => BuildOpenRouterFreeRanking(textModels),

            AiProviderKind.GroqQwenFree => textModels.OrderByDescending(ScoreGroqModel).ToList(),

            _ => textModels
        };
    }

    private static List<string> BuildOpenRouterFreeRanking(List<string> textModels)
    {
        var freeOnly = textModels
            .Where(id => id.EndsWith(":free", StringComparison.OrdinalIgnoreCase) || id.Equals("openrouter/free", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(ScoreOpenRouterFreeModel)
            .ToList();

        if (!freeOnly.Any(id => id.Equals("openrouter/free", StringComparison.OrdinalIgnoreCase)))
            freeOnly.Insert(0, "openrouter/free");
        return freeOnly;
    }

    private static int ScoreGeminiModel(string id)
    {
        int score = 0;
        if (id.Contains("flash", StringComparison.OrdinalIgnoreCase)) score += 50;
        if (!id.Contains("lite", StringComparison.OrdinalIgnoreCase)) score += 20;
        if (id.Contains("3.8", StringComparison.OrdinalIgnoreCase) || id.Contains("4", StringComparison.OrdinalIgnoreCase)) score += 30;
        if (id.Contains("3.6", StringComparison.OrdinalIgnoreCase) || id.Contains("3.5", StringComparison.OrdinalIgnoreCase)) score += 22;
        if (id.Contains("gemma-4-31b", StringComparison.OrdinalIgnoreCase) || id.Contains("gemma-3-27b", StringComparison.OrdinalIgnoreCase)) score += 35;
        if (id.Contains("latest", StringComparison.OrdinalIgnoreCase)) score += 12;
        return score;
    }

    private static int ScoreNvidiaNimModel(string id)
    {
        int score = 0;
        if (id.Contains("deepseek", StringComparison.OrdinalIgnoreCase)) score += 75;
        if (id.Contains("v4", StringComparison.OrdinalIgnoreCase) || id.Contains("v3", StringComparison.OrdinalIgnoreCase)) score += 30;
        if (id.Contains("flash", StringComparison.OrdinalIgnoreCase)) score += 20;
        if (id.Contains("qwen", StringComparison.OrdinalIgnoreCase)) score += 70;
        if (id.Contains("235b", StringComparison.OrdinalIgnoreCase) || id.Contains("35b", StringComparison.OrdinalIgnoreCase) || id.Contains("72b", StringComparison.OrdinalIgnoreCase)) score += 25;
        if (id.Contains("gemma-4-31b", StringComparison.OrdinalIgnoreCase)) score += 45;
        if (id.Contains("coder", StringComparison.OrdinalIgnoreCase) || id.Contains("vl", StringComparison.OrdinalIgnoreCase)) score -= 25;
        if (id.Contains("7b", StringComparison.OrdinalIgnoreCase) || id.Contains("8b", StringComparison.OrdinalIgnoreCase)) score -= 20;
        return score;
    }

    private static int ScoreOpenRouterFreeModel(string id)
    {
        int score = 0;
        if (id.Contains("deepseek", StringComparison.OrdinalIgnoreCase)) score += 60;
        if (id.Contains("qwen", StringComparison.OrdinalIgnoreCase)) score += 55;
        if (!id.Contains("coder", StringComparison.OrdinalIgnoreCase)) score += 15;
        if (id.Equals("openrouter/free", StringComparison.OrdinalIgnoreCase)) score += 45;
        if (id.Contains("gemma", StringComparison.OrdinalIgnoreCase)) score += 30;
        return score;
    }

    private static int ScoreGroqModel(string id)
    {
        int score = 0;
        if (id.Contains("qwen", StringComparison.OrdinalIgnoreCase)) score += 70;
        if (id.Contains("gpt-oss-120b", StringComparison.OrdinalIgnoreCase)) score += 55;
        if (id.Contains("llama-3.3-70b", StringComparison.OrdinalIgnoreCase)) score += 45;
        if (id.Contains("8b", StringComparison.OrdinalIgnoreCase)) score -= 20;
        return score;
    }
}
