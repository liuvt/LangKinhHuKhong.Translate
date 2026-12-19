using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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
}

public static class DnaPromptBuilder
{
    public static string BuildImmutableSystemPrompt(string dnaMarkdownContent, TranslationOptions options, bool forceCompactKernel = false)
    {
        bool useCompact = forceCompactKernel || options.UseCompactDnaKernelForFreeApis;
        var sb = new StringBuilder(useCompact ? 5000 : dnaMarkdownContent.Length + 2800);

        if (useCompact)
        {
            sb.AppendLine(BuildDistilledLiteraryDnaKernel());
        }
        else
        {
            sb.AppendLine("=== QUY CHUẨN VĂN PHONG DỊCH TRUYỆN CHỮ TRUNG–VIỆT ===");
            sb.AppendLine(dnaMarkdownContent.Trim());
            sb.AppendLine();
        }

        sb.AppendLine("=== CHỈ THỊ VẬN HÀNH & CHUYỂN MẠCH ĐOẠN VĂN ===");
        sb.AppendLine("- Nếu mô hình có bước suy nghĩ (<think>), CHỈ suy nghĩ tối đa 2-3 dòng dưới 60 từ rồi xuất thẳng bản dịch. Tuyệt đối KHÔNG nháp dài gây chạm trần max_tokens!");

        var seriesRule = options.Series == SeriesProfile.CaoDuong
            ? "BỘ TRUYỆN: Cao Dương. KHÓA CỨNG: 迦葉/Ca Diệp/Ca Diếp -> Già Diệp; 大燕/Đại Yên -> Đại Yến; 尺破天/Xích Phá Thiên/Thước Phá Thiên -> Thức Phá Thiên; Yên Vô Song -> Yến Vô Song; 武曌 -> Võ Chiếu; 楚凝玉 -> Sở Ninh Ngọc; 崔星河 -> Thôi Tinh Hà; 高陽 -> Cao Dương."
            : "BỘ TRUYỆN: Tiểu thuyết độc lập. Bám sát [DANH SÁCH TÊN NHÂN VẬT & XƯNG HÔ] và [HỒ SƠ MẠCH TRUYỆN] ở User Prompt; KHÔNG mang tên riêng của bộ Cao Dương áp sang truyện này.";

        sb.AppendLine($"- {seriesRule}");
        sb.AppendLine("""
- PHONG CÁCH NỐI ĐOẠN & CHUYỂN MẠCH TRUYỆN CHỮ:
  Đây là bản dịch truyện chữ văn học Tiếng Việt để đọc (không làm kịch bản video, không chèn thẻ phân cảnh kỹ thuật). Khi mạch truyện chuyển từ tình huống/không gian này sang tình huống/không gian khác, hoặc nối tiếp từ đoạn trước sang đoạn hiện tại, hãy dùng câu từ dẫn chuyện tiếng Việt uyển chuyển, tự nhiên để chuyển mạch mượt mà không bị đứt gãy.
""");

        if (options.UseLightweightTagMode)
        {
            sb.AppendLine("""
=== ĐỊNH DẠNG ĐẦU RA GỌN SẠCH (KHÔNG DÙNG JSON, KHÔNG BỌC ```) ===
1. Dòng đầu tiên (chỉ ghi ở phần đầu chương khi có tiêu đề chương):
   @TITLE: Chương <Số>: <Tiêu đề tiếng Việt chuẩn>
2. Ngay bên dưới là TOÀN BỘ 100% các đoạn văn truyện Tiếng Việt đã dịch đầy đủ, mượt mà, nối mạch tự nhiên từ đầu đến cuối phần nguồn (mỗi đoạn văn 1 dòng, giữ đúng lượt thoại, tuyệt đối không tóm tắt hay bỏ sót câu nào).
3. Sau khi đã dịch xong dòng truyện cuối cùng, ở CUỐI CÙNG mới ghi các thẻ hậu kiểm sau:
   - 1 dòng tóm tắt mạch truyện vừa diễn ra để lưu nối mạch cho chương kế tiếp:
     @PLOT: <Tóm tắt 1-2 câu diễn biến cốt lõi và trạng thái cuối đoạn>
   - (Tùy chọn) 1 đến 3 câu thoại / câu văn hay, sắc sảo hoặc đắt giá nhất trong bản dịch:
     @QUOTE: <Nhân vật> | <Điểm 1-10> | <Sắc thái> | <Câu thoại/câu văn Tiếng Việt> | <Câu gốc Trung>
   - Các nhân vật / địa danh xuất hiện (đặc biệt tên MỚI) kèm vai trò & cặp đại từ xưng hô chuẩn vừa dùng:
     @ENTITY: <Tên Hán> -> <Tên Việt chuẩn> | <Vai trò & cặp xưng hô cố định, VD: xưng cháu - dì nhỏ với Tô Như Tuyết>
   - NẾU phát hiện tác giả Trung Quốc gõ nhầm chữ đồng âm/sai 1 chữ Hán đối với nhân vật quen thuộc đã xuất hiện nhiều lần trong Sổ Nhân Vật, BẮT BUỘC vẫn dịch theo Tên Việt chuẩn của nhân vật đó để không lầm người, đồng thời ghi:
     @TYPO: <Chữ Hán viết nhầm> -> <Chữ Hán gốc chuẩn> | <Tên Việt chuẩn> | <Lý do>
""");
        }
        else
        {
            sb.AppendLine("""
TRẢ VỀ DUY NHẤT 1 JSON OBJECT HỢP LỆ (json):
{"chapter_title_vi":"...","paragraphs":["Đoạn văn 1...","Đoạn văn 2..."],"plot_summary":"...","highlight_quotes":[{"speaker":"...","quote_vi":"...","source_cn":"...","category":"...","score":9}],"new_entities":[{"cn":"...","vi":"...","note":"..."}],"author_typos":[{"typo_cn":"...","canonical_cn":"...","canonical_vi":"...","reason":"..."}],"source_warnings":[]}
""");
        }

        return sb.ToString();
    }

    private static string BuildDistilledLiteraryDnaKernel()
    {
        return """
=== HẠT NHÂN QUY CHUẨN DỊCH TRUYỆN CHỮ TRUNG–VIỆT (VĂN PHONG VĂN HỌC MƯỢT MÀ) ===
1. BẢO TOÀN 100% NGUYÊN TÁC: Dịch trọn vẹn 100% mọi đoạn văn, tình tiết, lượt thoại, nội tâm, miếng hài, manh mối, con số (`1 万 = 1 vạn`, `1 亿 = 100 triệu`) và trình tự tiết lộ. Tuyệt đối KHÔNG tóm tắt, KHÔNG lược bỏ, KHÔNG tự bịa thêm tình tiết.
2. VĂN PHONG & CHUYỂN MẠCH NỐI ĐOẠN: Tiếng Việt hiện đại, thoát ý, giàu nhạc điệu tiểu thuyết, hoàn toàn không sượng mùi dịch máy (convert). Khi truyện chuyển không gian/thời gian hoặc nối tiếp từ đoạn trước sang đoạn sau, dùng từ ngữ chuyển mạch văn học tự nhiên để câu chuyện trôi chảy liền một mạch.
3. ĐỐI THOẠI & XƯNG HÔ NHẤT QUÁN: Lời thoại đúng cá tính, vai vế và cảm xúc từng nhân vật. Khóa chặt cặp đại từ xưng hô (cổ trang: trẫm/thần/bệ hạ/bản vương/lão phu/ngươi/ta…; hiện đại: anh/em/chị/dì/cháu/tôi/cậu…) xuyên suốt giữa các đoạn và các chương.
4. SẮC THÁI BIỂU CẢM: Cảnh đấu trí/mưu kế dịch sắc bén rõ tầng lớp; cảnh lật kèo/trào phúng dịch gắt và có điểm rơi (có thể dùng mẫu "Không [sự việc] thì cũng đang trên đường [sự việc]" đúng chính tả "cũng" khi hợp nghĩa gốc); cảnh tình cảm dịch tinh tế; cảnh bi thương dịch trầm lắng trang trọng. Việt hóa các dòng ký hiệu mạng (`“???”`, `“……”`) thành câu miêu tả biểu cảm tự nhiên. Lọc bỏ dòng rác quảng cáo web Trung Quốc.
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

        if (!string.IsNullOrWhiteSpace(chunk.StorylineContextBlock))
        {
            sb.AppendLine();
            sb.AppendLine("[HỒ SƠ MẠCH TRUYỆN & DIỄN BIẾN CÁC CHƯƠNG TRƯỚC ĐÓ]:");
            sb.AppendLine(chunk.StorylineContextBlock);
        }

        if (!string.IsNullOrWhiteSpace(chunk.CharacterGlossaryBlock))
        {
            sb.AppendLine();
            sb.AppendLine("[DANH SÁCH TÊN NHÂN VẬT, TẦN SUẤT GỌI, XƯNG HÔ & CẢNH BÁO TÁC GIẢ VIẾT NHẦM — BẮT BUỘC ĐỒNG NHẤT 100%]:");
            sb.AppendLine(chunk.CharacterGlossaryBlock);
        }

        if (!string.IsNullOrWhiteSpace(chunk.PreviousTranslatedTail))
        {
            sb.AppendLine();
            sb.AppendLine("[ĐOẠN VĂN LIỀN TRƯỚC — CHỈ ĐỌC ĐỂ NỐI MẠCH VĂN PHONG & ĐỒNG BỘ XƯNG HÔ MƯỢT MÀ, TUYỆT ĐỐI KHÔNG DỊCH LẠI ĐOẠN NÀY]:");
            sb.AppendLine(chunk.PreviousTranslatedTail.Trim());
        }

        if (!string.IsNullOrWhiteSpace(chunk.NextChapterAnchorHead))
        {
            sb.AppendLine();
            sb.AppendLine("[MỐC ĐẦU CHƯƠNG KẾ TIẾP ĐÃ DỊCH — CHỈ ĐỌC ĐỂ ĐOẠN KẾT CHƯƠNG HIỆN TẠI NỐI MẠCH KHỚP XƯNG HÔ SANG CHƯƠNG SAU, KHÔNG DỊCH ĐOẠN NÀY]:");
            sb.AppendLine(chunk.NextChapterAnchorHead.Trim());
        }

        sb.AppendLine();
        sb.AppendLine(useLightweightTagMode
            ? "[VĂN BẢN TIẾNG TRUNG CẦN DỊCH ĐẦY ĐỦ 100% SANG TIẾNG VIỆT]:"
            : "[VĂN BẢN TIẾNG TRUNG CẦN DỊCH ĐẦY ĐỦ 100% SANG JSON]:");
        sb.AppendLine(chunk.SourceText.Trim());

        return sb.ToString();
    }
}

public static partial class CompactTagStreamParser
{
    [GeneratedRegex(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlockRegex();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    public static ChunkTranslationPayload ParseModelContent(string rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
            return new ChunkTranslationPayload();

        var cleaned = ThinkBlockRegex().Replace(rawContent, string.Empty).Trim();
        int orphanCloseThink = cleaned.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (orphanCloseThink >= 0)
            cleaned = cleaned[(orphanCloseThink + 8)..].Trim();

        var strippedFence = StripCodeFence(cleaned);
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
                    payload.NewEntities.Add(new DetectedEntity
                    {
                        Cn = arrowSplit[0],
                        Vi = arrowSplit[1],
                        Note = notePart
                    });
                }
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
                !id.Contains("whisper", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("tts", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("orpheus", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("guard", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("safeguard", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("imagen", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("veo", StringComparison.OrdinalIgnoreCase) &&
                !id.Contains("aqa", StringComparison.OrdinalIgnoreCase))
            .ToList();

        return provider switch
        {
            AiProviderKind.GoogleGeminiFree => textModels
                .Where(id => id.Contains("gemini", StringComparison.OrdinalIgnoreCase) || id.Contains("gemma", StringComparison.OrdinalIgnoreCase))
                .Where(id => !id.Contains("1.5", StringComparison.OrdinalIgnoreCase) &&
                             !id.Contains("2.0", StringComparison.OrdinalIgnoreCase) &&
                             !id.Contains("2.5", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(ScoreGeminiModel)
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
        if (id.Contains("3.5", StringComparison.OrdinalIgnoreCase) || id.Contains("3", StringComparison.OrdinalIgnoreCase)) score += 20;
        if (id.Contains("latest", StringComparison.OrdinalIgnoreCase)) score += 15;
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
