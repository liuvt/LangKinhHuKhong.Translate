using System.Text;
using System.Text.RegularExpressions;
using LangKinhHuKhong.Desktop.Engine.Models;

namespace LangKinhHuKhong.Desktop.Engine.Memory;

/// <summary>
/// Quản lý trực tiếp File Style Truyện (DNA) DUY NHẤT (không tạo thêm bất kỳ file .state.json hay file phụ nào):
/// - Nếu file chưa tồn tại hoặc rỗng: khởi tạo khung Style DNA chuẩn TTS ngữ cảnh + Kho thoại hay & Trending MXH Việt Nam.
/// - Nếu file chưa có Hồ sơ phong cách của bộ truyện đang dịch: kích hoạt cờ tự động phân tích từ các chương đầu tiên
///   và ghi cập nhật ngay bên trong chính file DNA đó để giữ 100% nhất quán xuyên suốt các chương sau.
/// - Tự động bổ sung các câu thoại hay / câu Việt hóa Trending mới thu hoạch được vào ngay trong file DNA.
/// </summary>
public static partial class StoryStyleDnaStore
{
    public const string BookStyleStartMarker = "<!-- AUTO_BOOK_STYLE_START -->";
    public const string BookStyleEndMarker = "<!-- AUTO_BOOK_STYLE_END -->";
    public const string TrendingQuotesStartMarker = "<!-- AUTO_TRENDING_QUOTES_START -->";
    public const string TrendingQuotesEndMarker = "<!-- AUTO_TRENDING_QUOTES_END -->";

    private static readonly Encoding Utf8Clean = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly object FileSyncLock = new();

    [GeneratedRegex(@"[-*]\s*[“""](?<q>[^”""\r\n]{12,240})[”""]")]
    private static partial Regex ExistingQuoteBulletRegex();

    public static string EnsureStyleFileReady(string dnaFilePath)
    {
        if (string.IsNullOrWhiteSpace(dnaFilePath))
            throw new ArgumentException("Đường dẫn file Style truyện (DNA) không được để trống.");

        lock (FileSyncLock)
        {
            var dir = Path.GetDirectoryName(dnaFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            if (!File.Exists(dnaFilePath) || string.IsNullOrWhiteSpace(File.ReadAllText(dnaFilePath, Encoding.UTF8)))
            {
                string defaultContent = BuildDefaultSeedStyleMarkdown();
                File.WriteAllText(dnaFilePath, defaultContent, Utf8Clean);
                return defaultContent;
            }

            var content = File.ReadAllText(dnaFilePath, Encoding.UTF8);
            bool modified = false;

            if (!content.Contains(BookStyleStartMarker, StringComparison.Ordinal))
            {
                content = content.TrimEnd() + "\n\n## HỒ SƠ PHONG CÁCH RIÊNG CỦA BỘ TRUYỆN & THOẠI ĐẮT TỰ CẬP NHẬT\n\n" +
                          BookStyleStartMarker + "\n*(Chưa phân tích phong cách riêng — Tự động phân tích từ các chương đầu tiên)*\n" + BookStyleEndMarker + "\n\n" +
                          TrendingQuotesStartMarker + "\n### Các câu thoại đắt giá & cách diễn đạt Trending thu hoạch từ truyện:\n" + TrendingQuotesEndMarker + "\n";
                modified = true;
            }
            else if (!content.Contains(TrendingQuotesStartMarker, StringComparison.Ordinal))
            {
                content = content.TrimEnd() + "\n\n" +
                          TrendingQuotesStartMarker + "\n### Các câu thoại đắt giá & cách diễn đạt Trending thu hoạch từ truyện:\n" + TrendingQuotesEndMarker + "\n";
                modified = true;
            }

            if (modified)
                File.WriteAllText(dnaFilePath, content, Utf8Clean);

            return content;
        }
    }

    public static bool HasAnalyzedStyleForBook(string dnaMarkdown, string bookKey)
    {
        var block = ExtractBetweenMarkers(dnaMarkdown, BookStyleStartMarker, BookStyleEndMarker);
        if (string.IsNullOrWhiteSpace(block))
            return false;

        if (block.Contains("Chưa khóa phong cách", StringComparison.OrdinalIgnoreCase) ||
            block.Contains("Chưa phân tích phong cách", StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.IsNullOrWhiteSpace(bookKey))
            return true;

        return block.Contains($"Bộ truyện: **{bookKey}**", StringComparison.OrdinalIgnoreCase) ||
               block.Contains("Phong cách chủ đạo:", StringComparison.OrdinalIgnoreCase);
    }

    public static string ExtractActiveStyleAndQuotesForCompactPrompt(string dnaMarkdown)
    {
        var sb = new StringBuilder();
        var bookStyle = ExtractBetweenMarkers(dnaMarkdown, BookStyleStartMarker, BookStyleEndMarker);
        if (!string.IsNullOrWhiteSpace(bookStyle) &&
            !bookStyle.Contains("Chưa khóa phong cách", StringComparison.OrdinalIgnoreCase) &&
            !bookStyle.Contains("Chưa phân tích phong cách", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("=== HỒ SƠ PHONG CÁCH RIÊNG ĐÃ PHÂN TÍCH CỦA BỘ TRUYỆN NÀY (BẮT BUỘC NHẤT QUÁN 100%) ===");
            sb.AppendLine(bookStyle.Trim());
            sb.AppendLine();
        }

        // Trích tối đa 18 câu thoại mẫu & trending trong file DNA để mồi ngữ cảm
        var quotes = new List<string>();
        foreach (Match m in ExistingQuoteBulletRegex().Matches(dnaMarkdown))
        {
            var q = m.Groups["q"].Value.Trim();
            if (!string.IsNullOrWhiteSpace(q) && !quotes.Contains(q, StringComparer.OrdinalIgnoreCase))
                quotes.Add(q);
        }

        if (quotes.Count > 0)
        {
            sb.AppendLine("=== MẪU CÂU THOẠI HAY & TRENDING MXH VIỆT NAM TRONG FILE STYLE DNA (DÙNG LINH HOẠT TÙY ĐÚNG NGỮ CẢNH) ===");
            foreach (var q in quotes.TakeLast(18))
                sb.AppendLine($"- “{q}”");
        }

        return sb.ToString().Trim();
    }

    /// <summary>
    /// Cập nhật trực tiếp Hồ sơ phong cách đã phân tích và các câu thoại hay / Trending mới vào CHÍNH FILE DNA hiện tại (0 tạo file phụ).
    /// Trả về true nếu file DNA có nội dung mới được cập nhật.
    /// </summary>
    public static bool UpdateStyleAndTrendingInPlace(
        string dnaFilePath,
        string bookName,
        IReadOnlyList<string> discoveredStyleNotes,
        IReadOnlyList<HighlightQuote> candidateQuotes,
        IReadOnlyList<string> discoveredTrendingLines)
    {
        if (string.IsNullOrWhiteSpace(dnaFilePath) || !File.Exists(dnaFilePath))
            return false;

        lock (FileSyncLock)
        {
            string currentMd = EnsureStyleFileReady(dnaFilePath);
            string updatedMd = currentMd;
            bool changed = false;

            // 1. Cập nhật Hồ sơ phong cách riêng của bộ truyện nếu có phân tích mới từ AI
            var cleanStyles = discoveredStyleNotes
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().Replace("...", ".").Replace("…", "."))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (cleanStyles.Count > 0)
            {
                string existingStyleBlock = ExtractBetweenMarkers(updatedMd, BookStyleStartMarker, BookStyleEndMarker);
                bool isFirstLock = existingStyleBlock.Contains("Chưa khóa phong cách", StringComparison.OrdinalIgnoreCase) ||
                                   existingStyleBlock.Contains("Chưa phân tích phong cách", StringComparison.OrdinalIgnoreCase) ||
                                   string.IsNullOrWhiteSpace(existingStyleBlock);

                var styleBuilder = new StringBuilder();
                styleBuilder.AppendLine($"- Bộ truyện: **{(string.IsNullOrWhiteSpace(bookName) ? "Truyện hiện tại" : bookName)}** *(Cập nhật: {DateTime.Now:yyyy-MM-dd HH:mm})*");

                if (!isFirstLock)
                {
                    // Giữ lại các dòng phong cách cốt lõi trước đó (tránh phình quá 8 dòng) và bổ sung điểm mới
                    var prevLines = existingStyleBlock
                        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Where(l => l.StartsWith("- Phong cách", StringComparison.OrdinalIgnoreCase) ||
                                    l.StartsWith("- Ghi nhận", StringComparison.OrdinalIgnoreCase))
                        .Take(5)
                        .ToList();

                    foreach (var pl in prevLines)
                        styleBuilder.AppendLine(pl);
                }

                foreach (var note in cleanStyles.Take(3))
                {
                    string normalizedLine = isFirstLock
                        ? $"- Phong cách chủ đạo: {note}"
                        : $"- Ghi nhận bổ sung: {note}";

                    if (!existingStyleBlock.Contains(note, StringComparison.OrdinalIgnoreCase))
                    {
                        styleBuilder.AppendLine(normalizedLine);
                        changed = true;
                    }
                }

                if (changed || isFirstLock)
                {
                    updatedMd = ReplaceBetweenMarkers(updatedMd, BookStyleStartMarker, BookStyleEndMarker, styleBuilder.ToString().Trim());
                    changed = true;
                }
            }

            // 2. Tự động tích lũy các câu thoại hay (Score >= 8) & câu Trending mới vào ngay mục AUTO_TRENDING_QUOTES
            var existingQuotesSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in ExistingQuoteBulletRegex().Matches(updatedMd))
                existingQuotesSet.Add(m.Groups["q"].Value.Trim());

            var newBulletLines = new List<string>();

            foreach (var tr in discoveredTrendingLines.Where(t => !string.IsNullOrWhiteSpace(t)))
            {
                var parts = tr.Split('|', StringSplitOptions.TrimEntries);
                string ctx = parts.Length >= 2 ? parts[0] : "Trending ngữ cảnh";
                string phrase = (parts.Length >= 2 ? parts[1] : parts[0]).Trim('“', '”', '"', ' ').Replace("...", ".").Replace("…", ".");
                if (phrase.Length is >= 12 and <= 220 && existingQuotesSet.Add(phrase))
                {
                    newBulletLines.Add($"- “{phrase}” *({ctx})*");
                }
            }

            foreach (var hq in candidateQuotes.Where(q => q.Score >= 8 && !string.IsNullOrWhiteSpace(q.QuoteVi)).OrderByDescending(q => q.Score).Take(3))
            {
                string cleanQ = hq.QuoteVi.Trim('“', '”', '"', ' ').Replace("...", ".").Replace("…", ".");
                if (cleanQ.Length is >= 14 and <= 220 && existingQuotesSet.Add(cleanQ))
                {
                    string tag = string.IsNullOrWhiteSpace(hq.Category) ? "Thoại đắt" : hq.Category;
                    newBulletLines.Add($"- “{cleanQ}” *({tag})*");
                }
            }

            if (newBulletLines.Count > 0)
            {
                string existingTrendingSection = ExtractBetweenMarkers(updatedMd, TrendingQuotesStartMarker, TrendingQuotesEndMarker);
                var existingLines = existingTrendingSection
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToList();

                if (existingLines.Count == 0 || !existingLines[0].StartsWith("###"))
                    existingLines.Insert(0, "### Các câu thoại đắt giá & cách diễn đạt Trending thu hoạch từ truyện:");

                existingLines.AddRange(newBulletLines);

                // Giữ tối đa 45 câu tinh hoa nhất để file DNA luôn gọn sạch và không tốn quá nhiều token
                var header = existingLines[0];
                var bullets = existingLines.Skip(1).TakeLast(45).ToList();
                string mergedQuotesBlock = header + "\n" + string.Join("\n", bullets);

                updatedMd = ReplaceBetweenMarkers(updatedMd, TrendingQuotesStartMarker, TrendingQuotesEndMarker, mergedQuotesBlock);
                changed = true;
            }

            if (changed)
            {
                File.WriteAllText(dnaFilePath, updatedMd, Utf8Clean);
            }

            return changed;
        }
    }

    private static string ExtractBetweenMarkers(string text, string startMarker, string endMarker)
    {
        int s = text.IndexOf(startMarker, StringComparison.Ordinal);
        if (s < 0) return string.Empty;
        s += startMarker.Length;
        int e = text.IndexOf(endMarker, s, StringComparison.Ordinal);
        return e < 0 ? text[s..].Trim() : text[s..e].Trim();
    }

    private static string ReplaceBetweenMarkers(string text, string startMarker, string endMarker, string newInnerContent)
    {
        int s = text.IndexOf(startMarker, StringComparison.Ordinal);
        int e = s >= 0 ? text.IndexOf(endMarker, s + startMarker.Length, StringComparison.Ordinal) : -1;
        if (s < 0 || e < 0)
            return text;

        return text[..(s + startMarker.Length)] + "\n" + newInnerContent.Trim() + "\n" + text[e..];
    }

    private static string BuildDefaultSeedStyleMarkdown()
    {
        return $"""
            # STYLE TRUYỆN (DNA) — PHONG CÁCH DỊCH THUẬT, THOẠI TRENDING & CHUẨN TTS NGỮ CẢNH

            ## 1. CAM KẾT 100% TIẾNG VIỆT & CHUẨN TTS NGỮ CẢNH (KHÔNG DẤU BA CHẤM)
            - Dịch 100% sang Tiếng Việt tự nhiên, tuyệt đối không để sót chữ Trung Quốc.
            - Chuẩn TTS theo ngữ cảnh: Tuyệt đối KHÔNG dùng dấu ba chấm (`...` hoặc `…`) và không bọc dấu `*` Markdown trong câu văn để không làm ảnh hưởng giọng đọc TTS.
            - Khi truyện chuyển cảnh / nhảy thời gian đột ngột, tự động bổ sung câu dẫn chuyển mạch mượt mà hợp ngữ cảnh (ví dụ: *"Một lúc sau,"*, *"Không lâu sau đó,"*, *"Tại một nơi nào đó,"*, *"Cùng lúc ấy, ở một nơi khác,"*, *"Sáng hôm sau,"*).

            ## 2. KHO CÂU THOẠI HAY & TRENDING MẠNG XÃ HỘI VIỆT NAM THEO NGỮ CẢNH
            - “Không tìm đường chết thì cũng đang trên đường tìm đường chết.” *(Cà khịa / Lật kèo)*
            - “Đứng hình mất năm giây, não bộ nhất thời chưa kịp xử lý thông tin này.” *(Hài hước / Bất ngờ)*
            - “Nghe thì vô lý nhưng lại rất thuyết phục.” *(Tung hứng tự nhiên)*
            - “Đừng lấy sự tử tế của tôi ra làm cái cớ để được đằng chân lân đằng đầu.” *(Tổng tài / Đô thị vả mặt)*

            ## 3. HỒ SƠ PHONG CÁCH RIÊNG CỦA BỘ TRUYỆN & THOẠI ĐẮT TỰ CẬP NHẬT

            {BookStyleStartMarker}
            *(Chưa khóa phong cách bộ truyện cụ thể — Hệ thống sẽ tự động phân tích các chương đầu tiên ngay khi dịch và lưu cố định tại đây).*
            {BookStyleEndMarker}

            {TrendingQuotesStartMarker}
            ### Các câu thoại đắt giá & cách diễn đạt Trending thu hoạch từ truyện:
            {TrendingQuotesEndMarker}
            """;
    }
}
