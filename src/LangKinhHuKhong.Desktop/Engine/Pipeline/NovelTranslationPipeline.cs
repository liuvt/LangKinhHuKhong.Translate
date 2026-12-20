using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using LangKinhHuKhong.Desktop.Engine.AiClient;
using LangKinhHuKhong.Desktop.Engine.Memory;
using LangKinhHuKhong.Desktop.Engine.Models;
using LangKinhHuKhong.Desktop.Engine.PostProcessing;
using LangKinhHuKhong.Desktop.Engine.Preprocessing;

namespace LangKinhHuKhong.Desktop.Engine.Pipeline;

public sealed partial class NovelTranslationPipeline
{
    private readonly IAiTranslatorClient _client;
    private static readonly Encoding Utf8Clean = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [GeneratedRegex(@"^@@L(?<idx>\d+)\s*:\s*(?<val>.+)$")]
    private static partial Regex RescueLineIndexRegex();

    public NovelTranslationPipeline(IAiTranslatorClient client)
    {
        _client = client;
    }

    public async Task<PipelineExecutionResult> ExecuteDetailedAsync(
        string rawInputText,
        string outputBaseName,
        TranslationOptions options,
        Action<string>? progressLogger = null,
        Action<int, int>? chunkProgressCallback = null,
        Action<TranslatedChapter, ApiUsageStats>? chapterCompletedLiveCallback = null,
        Action<ChapterCheckpointRecord>? chapterCheckpointChangedCallback = null,
        CancellationToken cancellationToken = default)
    {
        // Tự động khởi tạo hoặc chuẩn bị file Style truyện (DNA) duy nhất (không tạo thêm file phụ nào khác)
        var dnaMarkdown = StoryStyleDnaStore.EnsureStyleFileReady(options.DnaFilePath);
        bool needsStyleAnalysis = !StoryStyleDnaStore.HasAnalyzedStyleForBook(dnaMarkdown, outputBaseName);
        var immutableSystemPrompt = DnaPromptBuilder.BuildImmutableSystemPrompt(
            dnaMarkdown,
            options,
            requestInitialStyleAnalysis: needsStyleAnalysis);

        if (needsStyleAnalysis)
        {
            progressLogger?.Invoke($"🎨 [STYLE TRUYỆN DNA] Chưa có hồ sơ phong cách riêng cho '{outputBaseName}' -> Tự động phân tích các chương đầu và khóa trực tiếp vào file Style DNA.");
        }

        var report = new QaReport
        {
            DnaVersion = "3.0-LIVING-DNA-TTS",
            Series = options.Series
        };

        var (allSourceChapters, batchWarnings) = SourceCleanerAndParser.ParseAndMergeChapters(rawInputText);
        foreach (var warn in batchWarnings)
        {
            report.Issues.Add(new QaIssue
            {
                Severity = QaSeverity.Warning,
                RuleCode = "CHAPTER_SEQUENCE",
                Message = warn,
                AffectedCount = 1
            });
        }

        var sourceChapters = FilterByChapterRange(allSourceChapters, options.StartChapterNumber, options.EndChapterNumber);

        // Hợp nhất tập chương chỉ định từ Checkbox (TargetedChapterHashes) VÀ ô nhập biểu thức "#4, #8, #9-#15, #50" (TargetChaptersSpec)
        var effectiveTargetedHashes = new HashSet<string>(options.TargetedChapterHashes, StringComparer.Ordinal);
        var specNumbers = ChapterSelectionParser.ParseChapterSpec(options.TargetChaptersSpec);
        if (specNumbers.Count > 0)
        {
            for (int i = 0; i < sourceChapters.Count; i++)
            {
                int seqNum = i + 1;
                int chNum = sourceChapters[i].ChapterNumber ?? seqNum;
                if (specNumbers.Contains(seqNum) || specNumbers.Contains(chNum))
                {
                    effectiveTargetedHashes.Add(sourceChapters[i].ContentHash);
                }
            }
        }

        bool isTargetedMode = effectiveTargetedHashes.Count > 0;

        if (isTargetedMode)
        {
            progressLogger?.Invoke(
                $"🔁 [DỊCH LẠI / DỊCH CHỈ ĐỊNH CÓ NỐI MẠCH 2 ĐẦU]: Đã khóa {effectiveTargetedHashes.Count} chương mục tiêu{(options.ForceRetranslateTargetedChapters ? " (xóa vị trí cũ & ghi đè bản dịch mới)" : "")}.");
        }
        else if (options.StartChapterNumber.HasValue || options.EndChapterNumber.HasValue)
        {
            progressLogger?.Invoke(
                $"Lọc phạm vi chương [{options.StartChapterNumber?.ToString() ?? "Đầu"} → {options.EndChapterNumber?.ToString() ?? "Cuối"}]: Chọn {sourceChapters.Count}/{allSourceChapters.Count} chương.");
        }

        Directory.CreateDirectory(options.OutputDirectory);
        string cacheDir = string.IsNullOrWhiteSpace(options.ChapterCacheDirectory)
            ? Path.Combine(options.OutputDirectory, "chapters_cache")
            : options.ChapterCacheDirectory;

        var workspaceStore = new ChapterWorkspaceStore(cacheDir);

        string charRegistryPath = !string.IsNullOrWhiteSpace(options.CharacterRegistryMarkdownPath)
            ? options.CharacterRegistryMarkdownPath
            : Path.Combine(options.OutputDirectory, $"{outputBaseName}.characters.md");

        string storylinePath = !string.IsNullOrWhiteSpace(options.StorylineMarkdownPath)
            ? options.StorylineMarkdownPath
            : Path.Combine(options.OutputDirectory, $"{outputBaseName}.storyline.md");

        var characterStore = new CharacterRegistryStore(charRegistryPath);
        var storylineStore = new StorylineChronicleStore(storylinePath);

        var paths = new BatchOutputPaths
        {
            NovelViMarkdownPath = Path.Combine(options.OutputDirectory, $"{outputBaseName}.vi.md"),
            CharacterRegistryMdPath = charRegistryPath,
            StorylineMdPath = storylinePath,
            QaReportJsonPath = Path.Combine(options.OutputDirectory, $"{outputBaseName}.qa.json")
        };

        var currentCheckpoints = new ChapterCheckpointRecord[sourceChapters.Count];
        for (int i = 0; i < sourceChapters.Count; i++)
        {
            var src = sourceChapters[i];
            if (isTargetedMode && options.ForceRetranslateTargetedChapters && effectiveTargetedHashes.Contains(src.ContentHash))
            {
                // Xóa sạch vị trí chương dịch trước đó để thay thế hoàn toàn bằng chương mới dịch
                workspaceStore.DeleteCheckpointForFreshRetranslate(options.Series, src.ContentHash);
            }
            currentCheckpoints[i] = workspaceStore.InspectChapterState(src, options.Series);
        }

        int totalAutoFixes = 0;
        int completedWorkChunks = 0;
        int estimatedWorkChunks = Math.Max(1, EstimateRemainingWorkChunks(sourceChapters, currentCheckpoints, options, isTargetedMode, effectiveTargetedHashes));

        bool ShouldTranslateIndex(int idx)
        {
            var src = sourceChapters[idx];
            var cp = currentCheckpoints[idx];
            return isTargetedMode
                ? effectiveTargetedHashes.Contains(src.ContentHash)
                : (!options.SkipAlreadyTranslatedChapters ||
                   cp.Status != ChapterTranslationStatus.Completed ||
                   cp.FinalChapter is null);
        }

        List<TranslatedChapter> CollectOrderedCompletedChapters()
        {
            var ordered = new List<TranslatedChapter>();
            for (int i = 0; i < currentCheckpoints.Length; i++)
            {
                if (currentCheckpoints[i].FinalChapter is { Paragraphs.Count: > 0 } fin)
                    ordered.Add(fin);
            }
            return ordered;
        }

        string finalNovelMarkdown = string.Empty;

        async Task FlushCheckpointNovelFileAsync()
        {
            var orderedCompleted = CollectOrderedCompletedChapters();
            if (orderedCompleted.Count == 0) return;

            string rawMd = ComposeCleanNovelMarkdown(orderedCompleted);
            finalNovelMarkdown = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(
                rawMd,
                options.Series,
                out _,
                enforceZeroEllipsis: true,
                stripResidualChinese: true);
            await File.WriteAllTextAsync(paths.NovelViMarkdownPath, finalNovelMarkdown, Utf8Clean, CancellationToken.None);
        }

        void RefreshStyleDnaFromChapterIfUpdated(TranslatedChapter chapter)
        {
            // Nếu chương đầu tiên chưa trả thẻ @STYLE rõ ràng, tự tổng hợp nét phong cách từ tiêu đề + diễn biến + thoại mẫu đầu tiên
            var styleNotesToSave = new List<string>(chapter.StyleNotes);
            if (needsStyleAnalysis && styleNotesToSave.Count == 0 && chapter.Paragraphs.Count > 0)
            {
                string inferredTone = chapter.Paragraphs.Any(p => p.Contains("trẫm", StringComparison.OrdinalIgnoreCase) || p.Contains("bệ hạ", StringComparison.OrdinalIgnoreCase) || p.Contains("bổn tọa", StringComparison.OrdinalIgnoreCase))
                    ? "Cổ trang / Quyền mưu — Tiên hiệp, ngôn từ sắc bén, đối thoại giữ chuẩn tôn ti cổ phong, nhịp đọc TTS dứt khoát không dấu ba chấm."
                    : "Đô thị / Ngôn tình hiện đại, nhịp văn tự nhiên giàu cảm xúc, chuyển mạch mượt mà và Việt hóa thoại bắt trend gần gũi chuẩn TTS.";
                styleNotesToSave.Add(inferredTone);
            }

            bool dnaChanged = StoryStyleDnaStore.UpdateStyleAndTrendingInPlace(
                options.DnaFilePath,
                outputBaseName,
                styleNotesToSave,
                chapter.HighlightQuotes,
                chapter.TrendingAdditions);

            if (dnaChanged)
            {
                needsStyleAnalysis = false;
                dnaMarkdown = File.ReadAllText(options.DnaFilePath, Encoding.UTF8);
                immutableSystemPrompt = DnaPromptBuilder.BuildImmutableSystemPrompt(
                    dnaMarkdown,
                    options,
                    requestInitialStyleAnalysis: false);
                progressLogger?.Invoke("   🎨 [STYLE TRUYỆN DNA] Đã tự động cập nhật phong cách & câu thoại hay/Trending trực tiếp vào file Style DNA.");
            }
        }

        async Task EnsureZeroChineseAndZeroEllipsisAsync(TranslatedChapter chapter)
        {
            var linesWithCjk = new List<(int Index, string Text)>();
            if (NovelTextNormalizer.ContainsResidualChinese(chapter.ChapterTitleVi))
                linesWithCjk.Add((-1, chapter.ChapterTitleVi));

            for (int pIdx = 0; pIdx < chapter.Paragraphs.Count; pIdx++)
            {
                if (NovelTextNormalizer.ContainsResidualChinese(chapter.Paragraphs[pIdx]))
                    linesWithCjk.Add((pIdx, chapter.Paragraphs[pIdx]));
            }

            if (linesWithCjk.Count > 0)
            {
                try
                {
                    var rescueSb = new StringBuilder();
                    rescueSb.AppendLine("Dịch hoàn toàn các dòng dưới đây sang 100% Tiếng Việt tự nhiên theo đúng ngữ cảnh truyện, TUYỆT ĐỐI KHÔNG để lại bất kỳ chữ Hán nào và KHÔNG dùng dấu '...' hay '…'. Giữ nguyên mã đầu dòng @@L<số>:");
                    for (int k = 0; k < linesWithCjk.Count; k++)
                        rescueSb.AppendLine($"@@L{k}: {linesWithCjk[k].Text}");

                    var rescueChunk = new ChapterChunk
                    {
                        ChapterNumber = chapter.ChapterNumber,
                        RawHeader = "Hậu kiểm xóa sạch chữ Hán sót",
                        ChunkIndex = 1,
                        TotalChunks = 1,
                        SourceText = rescueSb.ToString()
                    };

                    var (rescuePayload, rescueUsage) = await _client.TranslateChunkAsync(
                        immutableSystemPrompt,
                        rescueChunk,
                        options,
                        cancellationToken);

                    report.ApiUsage.Accumulate(rescueUsage);

                    foreach (var rLine in rescuePayload.Paragraphs)
                    {
                        var m = RescueLineIndexRegex().Match(rLine.Trim());
                        if (!m.Success || !int.TryParse(m.Groups["idx"].Value, out int slot) || slot < 0 || slot >= linesWithCjk.Count)
                            continue;

                        string cleanedVal = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(
                            m.Groups["val"].Value.Trim(),
                            options.Series,
                            out int rFix,
                            enforceZeroEllipsis: true,
                            stripResidualChinese: true);
                        totalAutoFixes += rFix;

                        int targetIdx = linesWithCjk[slot].Index;
                        if (targetIdx == -1 && !string.IsNullOrWhiteSpace(cleanedVal))
                            chapter.ChapterTitleVi = cleanedVal;
                        else if (targetIdx >= 0 && targetIdx < chapter.Paragraphs.Count && !string.IsNullOrWhiteSpace(cleanedVal))
                            chapter.Paragraphs[targetIdx] = cleanedVal;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Nếu lượt cứu hộ phụ bị lỗi mạng, chốt chặn cuối bên dưới vẫn quét sạch 100% ký tự CJK
                }
            }

            // Chốt chặn cứng 100%: Không bao giờ cho phép bất kỳ chữ Hán hoặc dấu "..." / "…" nào lọt xuống đĩa!
            chapter.ChapterTitleVi = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(
                chapter.ChapterTitleVi,
                options.Series,
                out int finalTitleFix,
                enforceZeroEllipsis: true,
                stripResidualChinese: true);
            totalAutoFixes += finalTitleFix;

            if (string.IsNullOrWhiteSpace(chapter.ChapterTitleVi))
                chapter.ChapterTitleVi = chapter.ChapterNumber.HasValue ? $"Chương {chapter.ChapterNumber}" : "Chương truyện";

            chapter.Paragraphs = NovelTextNormalizer.NormalizeNovelParagraphs(
                chapter.Paragraphs,
                options.Series,
                characterStore,
                out int finalParaFix,
                stripResidualChinese: true);
            totalAutoFixes += finalParaFix;
        }

        TranslatedChapter BuildNormalizedChapterFromPayload(SourceChapter src, ChunkTranslationPayload payload)
        {
            var result = new TranslatedChapter
            {
                ChapterNumber = src.ChapterNumber,
                SourceContentHash = src.ContentHash
            };

            if (!string.IsNullOrWhiteSpace(payload.ChapterTitleVi))
            {
                result.ChapterTitleVi = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(
                    payload.ChapterTitleVi.Trim(),
                    options.Series,
                    out int tFix,
                    enforceZeroEllipsis: true);
                totalAutoFixes += tFix;
            }
            else
            {
                var fallbackTitle = src.ChapterNumber.HasValue ? $"Chương {src.ChapterNumber}" : src.RawHeader;
                result.ChapterTitleVi = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(
                    fallbackTitle,
                    options.Series,
                    out int fbFix,
                    enforceZeroEllipsis: true,
                    stripResidualChinese: true);
                totalAutoFixes += fbFix;
            }

            var normalizedParas = NovelTextNormalizer.NormalizeNovelParagraphs(
                payload.Paragraphs,
                options.Series,
                characterStore,
                out int pFix,
                stripResidualChinese: false);
            totalAutoFixes += pFix;
            result.Paragraphs.AddRange(normalizedParas);

            foreach (var quote in payload.HighlightQuotes)
            {
                var cleanQuote = new HighlightQuote
                {
                    Speaker = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(quote.Speaker, options.Series, out int spFix, enforceZeroEllipsis: true, stripResidualChinese: true),
                    QuoteVi = NovelTextNormalizer.NormalizeNovelParagraphs([quote.QuoteVi], options.Series, characterStore, out int qFix, stripResidualChinese: true)
                        .FirstOrDefault() ?? quote.QuoteVi,
                    SourceCn = quote.SourceCn,
                    Category = quote.Category,
                    Score = quote.Score
                };
                totalAutoFixes += spFix + qFix;
                result.HighlightQuotes.Add(cleanQuote);
            }

            result.NewEntities.AddRange(payload.NewEntities);
            result.AuthorTypos.AddRange(payload.AuthorTypos);
            result.StyleNotes.AddRange(payload.StyleNotes);
            result.TrendingAdditions.AddRange(payload.TrendingAdditions);
            result.PlotSummary = payload.PlotSummary?.Trim() ?? string.Empty;
            result.Warnings.AddRange(payload.SourceWarnings);
            return result;
        }

        async Task PersistAndAuditCompletedChapterAsync(int idx, int totalChunks, TranslatedChapter chapterResult)
        {
            var src = sourceChapters[idx];

            // Cập nhật Sổ Nhân Vật trước để bộ quét chữ Hán có đủ tên mới nhất của chương này
            if (options.EnableLivingMemory)
            {
                var (newCharCount, typoAlertCount) = characterStore.UpdateAfterChapter(
                    src,
                    chapterResult.NewEntities,
                    chapterResult.AuthorTypos);

                if (newCharCount > 0 || typoAlertCount > 0)
                {
                    progressLogger?.Invoke(
                        $"   📘 [SỔ NHÂN VẬT & MẠCH] Ch.{src.ChapterNumber?.ToString() ?? (idx + 1).ToString()}: +{newCharCount} tên mới{(typoAlertCount > 0 ? $", ⚠️ {typoAlertCount} đánh dấu tác giả viết nhầm!" : "")}.");
                }
            }

            await EnsureZeroChineseAndZeroEllipsisAsync(chapterResult);

            if (options.EnableLivingMemory)
            {
                storylineStore.RecordCompletedChapter(src, chapterResult);
            }

            RefreshStyleDnaFromChapterIfUpdated(chapterResult);

            TranslatedChapter? prevFin = idx > 0 ? currentCheckpoints[idx - 1].FinalChapter : null;
            TranslatedChapter? nextFin = idx + 1 < currentCheckpoints.Length ? currentCheckpoints[idx + 1].FinalChapter : null;

            var continuityAudit = StoryContinuityInspector.InspectChapterContinuity(
                src,
                chapterResult,
                prevFin,
                nextFin,
                characterStore);

            foreach (var cWarn in continuityAudit.Warnings)
            {
                chapterResult.Warnings.Add($"[MẠCH TRUYỆN - {chapterResult.ChapterTitleVi}] {cWarn}");
                progressLogger?.Invoke($"   ⚠️ [CẢNH BÁO MẠCH TRUYỆN] {cWarn}");
            }

            string continuitySummary = continuityAudit.IsCoherent
                ? continuityAudit.SummaryBadge
                : $"{continuityAudit.SummaryBadge}: {string.Join(" | ", continuityAudit.Warnings)}";

            await workspaceStore.SaveCompletedChapterAsync(
                src,
                options.Series,
                totalChunks,
                chapterResult,
                continuityNote: continuitySummary,
                hasContinuityWarning: !continuityAudit.IsCoherent);

            var completedSnap = workspaceStore.InspectChapterState(src, options.Series);
            currentCheckpoints[idx] = completedSnap;
            chapterCheckpointChangedCallback?.Invoke(completedSnap);
            chapterCompletedLiveCallback?.Invoke(chapterResult, report.ApiUsage);
        }

        int maxBatchChapters = Math.Clamp(options.ChaptersPerRequest, 1, 8);
        int singleChapterLimitForBatch = Math.Max(4500, options.MaxSourceCharsPerChunk);
        int maxCombinedChineseCharsPerBatch = Math.Max(12000, maxBatchChapters * 3400);

        for (int chIdx = 0; chIdx < sourceChapters.Count; chIdx++)
        {
            var srcChapter = sourceChapters[chIdx];
            var checkpoint = currentCheckpoints[chIdx];

            foreach (var note in srcChapter.PreProcessNotes)
            {
                report.Issues.Add(new QaIssue
                {
                    Severity = srcChapter.PossibleTruncatedEnding ? QaSeverity.Warning : QaSeverity.Info,
                    RuleCode = "SOURCE_PREPROCESS",
                    Message = note,
                    AffectedCount = 1
                });
            }

            if (!ShouldTranslateIndex(chIdx))
            {
                if (checkpoint.FinalChapter is { Paragraphs.Count: > 0 } existingCompleted)
                {
                    // Đảm bảo cả những chương đọc lại từ Cache phiên cũ cũng được chuẩn hóa sạch 0 dấu "..." & 0 chữ Hán
                    existingCompleted.ChapterTitleVi = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(
                        existingCompleted.ChapterTitleVi,
                        options.Series,
                        out _,
                        enforceZeroEllipsis: true,
                        stripResidualChinese: true);
                    existingCompleted.Paragraphs = NovelTextNormalizer.NormalizeNovelParagraphs(
                        existingCompleted.Paragraphs,
                        options.Series,
                        characterStore,
                        out _,
                        stripResidualChinese: true);

                    report.SkippedDuplicateChapters++;
                    if (options.EnableLivingMemory)
                    {
                        characterStore.UpdateAfterChapter(srcChapter, existingCompleted.NewEntities, existingCompleted.AuthorTypos);
                        storylineStore.RecordCompletedChapter(srcChapter, existingCompleted);
                    }
                    chapterCompletedLiveCallback?.Invoke(existingCompleted, report.ApiUsage);
                }
                continue;
            }

            // ==================== CHẾ ĐỘ GỘP ĐA CHƯƠNG / 1 REQUEST (CÓ NỐI MẠCH N-1 & N+1) ====================
            if (maxBatchChapters >= 2 &&
                options.UseLightweightTagMode &&
                checkpoint.Status != ChapterTranslationStatus.PartialDraft &&
                srcChapter.CleanedBody.Length <= singleChapterLimitForBatch)
            {
                var batchIndices = new List<int> { chIdx };
                int combinedCnChars = srcChapter.CleanedBody.Length;

                for (int look = chIdx + 1; look < sourceChapters.Count && batchIndices.Count < maxBatchChapters; look++)
                {
                    if (!ShouldTranslateIndex(look))
                        break;
                    if (currentCheckpoints[look].Status == ChapterTranslationStatus.PartialDraft)
                        break;

                    int nextLen = sourceChapters[look].CleanedBody.Length;
                    if (nextLen > singleChapterLimitForBatch || combinedCnChars + nextLen > maxCombinedChineseCharsPerBatch)
                        break;

                    batchIndices.Add(look);
                    combinedCnChars += nextLen;
                }

                if (batchIndices.Count >= 2)
                {
                    int firstIdx = batchIndices[0];
                    int lastIdx = batchIndices[^1];
                    TranslatedChapter? prevFin = firstIdx > 0 ? currentCheckpoints[firstIdx - 1].FinalChapter : null;
                    TranslatedChapter? afterBatchFin = lastIdx + 1 < currentCheckpoints.Length ? currentCheckpoints[lastIdx + 1].FinalChapter : null;

                    string preBridge = prevFin is not null
                        ? StoryContinuityInspector.ExtractPrecedingChapterBridge(prevFin, options.SlidingContextParagraphs)
                        : storylineStore.TryGetPrecedingClosingBridge(sourceChapters[firstIdx].ChapterNumber);

                    string postAnchor = StoryContinuityInspector.ExtractFollowingChapterAnchor(afterBatchFin, headParagraphCount: 3);
                    string storyCtx = options.EnableLivingMemory
                        ? storylineStore.BuildStorylinePromptContext(sourceChapters[firstIdx].ChapterNumber)
                        : string.Empty;

                    string glossaryCtx = string.Empty;
                    if (options.EnableLivingMemory)
                    {
                        var combinedSourceForScan = string.Join("\n", batchIndices.Select(i => sourceChapters[i].RawHeader + "\n" + sourceChapters[i].CleanedBody));
                        glossaryCtx = characterStore.BuildCharacterPromptBlock(combinedSourceForScan);
                    }

                    var batchReq = new MultiChapterBatchRequest
                    {
                        Chapters = batchIndices.Select(i => sourceChapters[i]).ToList(),
                        PreviousTranslatedTail = preBridge,
                        NextChapterAnchorHead = postAnchor,
                        StorylineContextBlock = storyCtx,
                        CharacterGlossaryBlock = glossaryCtx
                    };

                    string batchRangeDesc = $"{sourceChapters[firstIdx].RawHeader} → {sourceChapters[lastIdx].RawHeader}";
                    progressLogger?.Invoke(
                        $"⚡ [GỘP {batchIndices.Count} CHƯƠNG / 1 REQUEST TIẾT KIỆM RPD] Đang dịch liền mạch ({batchRangeDesc} • tổng {combinedCnChars:N0} chữ Hán)…");

                    try
                    {
                        var (batchPayloads, batchUsage) = await _client.TranslateMultiChapterBatchAsync(
                            immutableSystemPrompt,
                            batchReq,
                            options,
                            cancellationToken);

                        report.ApiUsage.Accumulate(batchUsage);

                        int acceptedInBatch = 0;
                        for (int b = 0; b < batchIndices.Count; b++)
                        {
                            int targetIdx = batchIndices[b];
                            var targetSrc = sourceChapters[targetIdx];

                            if (b >= batchPayloads.Count)
                            {
                                progressLogger?.Invoke($"   ⚠️ Gói gộp thiếu phần đầu ra của {targetSrc.RawHeader} -> Sẽ tự tách dịch đơn lẻ chương này.");
                                break;
                            }

                            var candidateChapter = BuildNormalizedChapterFromPayload(targetSrc, batchPayloads[b]);
                            int viChars = ChapterWorkspaceStore.CalculateTranslatedViChars(candidateChapter);

                            if (candidateChapter.Paragraphs.Count == 0 ||
                                ChapterWorkspaceStore.IsSuspectIncompleteTranslation(targetSrc.CleanedBody.Length, viChars))
                            {
                                progressLogger?.Invoke(
                                    $"   ⚠️ {targetSrc.RawHeader} trong gói gộp chưa đủ độ dài ({viChars:N0} ký tự Việt / {targetSrc.CleanedBody.Length:N0} chữ Trung) -> Tự động chuyển sang dịch đơn lẻ 1-1!");
                                break;
                            }

                            await PersistAndAuditCompletedChapterAsync(targetIdx, totalChunks: 1, candidateChapter);
                            acceptedInBatch++;
                        }

                        if (acceptedInBatch > 0)
                        {
                            string providerTag = string.IsNullOrWhiteSpace(batchUsage.LastActiveProviderSummary) ? "AI" : batchUsage.LastActiveProviderSummary;
                            progressLogger?.Invoke(
                                $"   ✓ Xong gói {acceptedInBatch}/{batchIndices.Count} chương chỉ với 1 Request [{providerTag}] | In: {batchUsage.PromptTokens} (Cache: {batchUsage.PromptCacheHitTokens}) | Out: {batchUsage.CompletionTokens}");

                            await FlushCheckpointNovelFileAsync();
                            completedWorkChunks += acceptedInBatch;
                            chunkProgressCallback?.Invoke(completedWorkChunks, Math.Max(completedWorkChunks, estimatedWorkChunks));

                            chIdx += acceptedInBatch - 1;
                            continue;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        await workspaceStore.SaveFailedChapterAsync(srcChapter, options.Series, 1, "Đã tạm dừng bởi người dùng.");
                        var pausedSnap = workspaceStore.InspectChapterState(srcChapter, options.Series);
                        currentCheckpoints[chIdx] = pausedSnap;
                        chapterCheckpointChangedCallback?.Invoke(pausedSnap);
                        throw;
                    }
                    catch (Exception ex)
                    {
                        await workspaceStore.SaveFailedChapterAsync(srcChapter, options.Series, 1, ex.Message);
                        var failedSnap = workspaceStore.InspectChapterState(srcChapter, options.Series);
                        currentCheckpoints[chIdx] = failedSnap;
                        chapterCheckpointChangedCallback?.Invoke(failedSnap);
                        throw;
                    }
                }
            }

            // ==================== CHẾ ĐỘ DỊCH ĐƠN LẺ CÓ NỐI MẠCH CHƯƠNG TRƯỚC (N-1) & CHƯƠNG SAU (N+1) ====================
            TranslatedChapter? prevCompleted = chIdx > 0 ? currentCheckpoints[chIdx - 1].FinalChapter : null;
            TranslatedChapter? nextCompleted = chIdx + 1 < currentCheckpoints.Length ? currentCheckpoints[chIdx + 1].FinalChapter : null;

            string precedingBridge = prevCompleted is not null
                ? StoryContinuityInspector.ExtractPrecedingChapterBridge(prevCompleted, options.SlidingContextParagraphs)
                : storylineStore.TryGetPrecedingClosingBridge(srcChapter.ChapterNumber);

            string followingAnchor = StoryContinuityInspector.ExtractFollowingChapterAnchor(nextCompleted, headParagraphCount: 3);
            string chapterStorylineContext = options.EnableLivingMemory
                ? storylineStore.BuildStorylinePromptContext(srcChapter.ChapterNumber)
                : string.Empty;

            var chunks = SmartChunker.SplitChapterIntoChunks(srcChapter, options.MaxSourceCharsPerChunk);
            _client.NotifyChapterBoundary(srcChapter.ChapterNumber);

            string continuityLogTag = (prevCompleted is not null || nextCompleted is not null || !string.IsNullOrWhiteSpace(precedingBridge))
                ? $" [Nối mạch: {(prevCompleted is not null ? $"←Ch.{prevCompleted.ChapterNumber}" : "Từ Hồ sơ mạch")} | {(nextCompleted is not null ? $"Ch.{nextCompleted.ChapterNumber}→" : "Cuối")}]"
                : string.Empty;

            progressLogger?.Invoke($"[#{chIdx + 1}/{sourceChapters.Count}] Đang dịch {srcChapter.RawHeader} ({srcChapter.CleanedBody.Length} chữ -> {chunks.Count} phần){continuityLogTag}");

            var chapterResult = new TranslatedChapter
            {
                ChapterNumber = srcChapter.ChapterNumber,
                SourceContentHash = srcChapter.ContentHash
            };

            string rollingTailContext = precedingBridge;

            try
            {
                foreach (var chunk in chunks)
                {
                    ChunkTranslationPayload payload;

                    if (!options.ForceRetranslateTargetedChapters &&
                        checkpoint.Status == ChapterTranslationStatus.PartialDraft &&
                        checkpoint.CompletedChunks.TryGetValue(chunk.ChunkIndex, out var savedDraftPayload) &&
                        savedDraftPayload.Paragraphs.Count > 0)
                    {
                        payload = savedDraftPayload;
                        progressLogger?.Invoke($"   ↺ Khôi phục phần lưu tạm {chunk.ChunkIndex}/{chunk.TotalChunks} từ đĩa (0 tốn token).");
                    }
                    else
                    {
                        chunk.PreviousTranslatedTail = rollingTailContext;
                        chunk.StorylineContextBlock = chapterStorylineContext;

                        if (chunk.ChunkIndex == chunk.TotalChunks && !string.IsNullOrWhiteSpace(followingAnchor))
                        {
                            chunk.NextChapterAnchorHead = followingAnchor;
                        }

                        if (options.EnableLivingMemory)
                        {
                            string combinedScanSource = chunk.SourceText;
                            if (chIdx > 0) combinedScanSource += "\n" + sourceChapters[chIdx - 1].RawTitle;
                            if (chIdx + 1 < sourceChapters.Count) combinedScanSource += "\n" + sourceChapters[chIdx + 1].RawTitle;
                            chunk.CharacterGlossaryBlock = characterStore.BuildCharacterPromptBlock(combinedScanSource);
                        }

                        var (livePayload, usage) = await _client.TranslateChunkAsync(
                            immutableSystemPrompt,
                            chunk,
                            options,
                            cancellationToken);

                        payload = livePayload;
                        report.ApiUsage.Accumulate(usage);
                        completedWorkChunks++;
                        chunkProgressCallback?.Invoke(completedWorkChunks, Math.Max(completedWorkChunks, estimatedWorkChunks));

                        if (chunks.Count > 1)
                        {
                            await workspaceStore.SavePartialChunkDraftAsync(srcChapter, options.Series, chunks.Count, chunk.ChunkIndex, payload);
                            var draftSnap = workspaceStore.InspectChapterState(srcChapter, options.Series);
                            currentCheckpoints[chIdx] = draftSnap;
                            chapterCheckpointChangedCallback?.Invoke(draftSnap);
                        }

                        string providerTag = string.IsNullOrWhiteSpace(usage.LastActiveProviderSummary) ? "AI" : usage.LastActiveProviderSummary;
                        progressLogger?.Invoke(
                            $"   ✓ Xong phần {chunk.ChunkIndex}/{chunk.TotalChunks} [{providerTag}] | In: {usage.PromptTokens} (Cache: {usage.PromptCacheHitTokens}) | Out: {usage.CompletionTokens}");
                    }

                    if (string.IsNullOrWhiteSpace(chapterResult.ChapterTitleVi) && !string.IsNullOrWhiteSpace(payload.ChapterTitleVi))
                    {
                        chapterResult.ChapterTitleVi = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(
                            payload.ChapterTitleVi.Trim(),
                            options.Series,
                            out int titleFixes,
                            enforceZeroEllipsis: true);
                        totalAutoFixes += titleFixes;
                    }

                    var normalizedParas = NovelTextNormalizer.NormalizeNovelParagraphs(
                        payload.Paragraphs,
                        options.Series,
                        characterStore,
                        out int paraFixes,
                        stripResidualChinese: false);
                    totalAutoFixes += paraFixes;
                    chapterResult.Paragraphs.AddRange(normalizedParas);

                    foreach (var quote in payload.HighlightQuotes)
                    {
                        var cleanQuote = new HighlightQuote
                        {
                            Speaker = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(quote.Speaker, options.Series, out int spFix, enforceZeroEllipsis: true, stripResidualChinese: true),
                            QuoteVi = NovelTextNormalizer.NormalizeNovelParagraphs([quote.QuoteVi], options.Series, characterStore, out int qFix, stripResidualChinese: true)
                                .FirstOrDefault() ?? quote.QuoteVi,
                            SourceCn = quote.SourceCn,
                            Category = quote.Category,
                            Score = quote.Score
                        };
                        totalAutoFixes += spFix + qFix;
                        chapterResult.HighlightQuotes.Add(cleanQuote);
                    }

                    chapterResult.NewEntities.AddRange(payload.NewEntities);
                    chapterResult.AuthorTypos.AddRange(payload.AuthorTypos);
                    chapterResult.StyleNotes.AddRange(payload.StyleNotes);
                    chapterResult.TrendingAdditions.AddRange(payload.TrendingAdditions);
                    if (!string.IsNullOrWhiteSpace(payload.PlotSummary))
                    {
                        chapterResult.PlotSummary = string.IsNullOrWhiteSpace(chapterResult.PlotSummary)
                            ? payload.PlotSummary.Trim()
                            : $"{chapterResult.PlotSummary} {payload.PlotSummary.Trim()}";
                    }

                    chapterResult.Warnings.AddRange(payload.SourceWarnings);

                    if (normalizedParas.Count > 0 && options.SlidingContextParagraphs > 0)
                    {
                        rollingTailContext = string.Join("\n", normalizedParas.TakeLast(options.SlidingContextParagraphs));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                await workspaceStore.SaveFailedChapterAsync(srcChapter, options.Series, chunks.Count, "Đã tạm dừng bởi người dùng.");
                var pausedSnap = workspaceStore.InspectChapterState(srcChapter, options.Series);
                currentCheckpoints[chIdx] = pausedSnap;
                chapterCheckpointChangedCallback?.Invoke(pausedSnap);
                throw;
            }
            catch (Exception ex)
            {
                await workspaceStore.SaveFailedChapterAsync(srcChapter, options.Series, chunks.Count, ex.Message);
                var failedSnap = workspaceStore.InspectChapterState(srcChapter, options.Series);
                currentCheckpoints[chIdx] = failedSnap;
                chapterCheckpointChangedCallback?.Invoke(failedSnap);
                throw;
            }

            if (string.IsNullOrWhiteSpace(chapterResult.ChapterTitleVi))
            {
                var fallbackTitle = srcChapter.ChapterNumber.HasValue
                    ? $"Chương {srcChapter.ChapterNumber}"
                    : srcChapter.RawHeader;
                chapterResult.ChapterTitleVi = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(
                    fallbackTitle,
                    options.Series,
                    out int fbFixes,
                    enforceZeroEllipsis: true,
                    stripResidualChinese: true);
                totalAutoFixes += fbFixes;
            }

            await PersistAndAuditCompletedChapterAsync(chIdx, chunks.Count, chapterResult);
            await FlushCheckpointNovelFileAsync();
        }

        var allCompletedChapters = CollectOrderedCompletedChapters();
        report.TotalChaptersProcessed = allCompletedChapters.Count;
        report.CandidateGlossaryAdditions = allCompletedChapters
            .SelectMany(c => c.NewEntities)
            .Where(e => !string.IsNullOrWhiteSpace(e.Cn))
            .DistinctBy(e => e.Cn)
            .ToList();

        foreach (var warn in allCompletedChapters.SelectMany(c => c.Warnings).Where(w => !string.IsNullOrWhiteSpace(w)))
        {
            report.Issues.Add(new QaIssue
            {
                Severity = QaSeverity.Warning,
                RuleCode = "CONTINUITY_AND_SOURCE_CHECK",
                Message = warn,
                AffectedCount = 1
            });
        }

        string rawFinalNovel = ComposeCleanNovelMarkdown(allCompletedChapters);
        finalNovelMarkdown = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(
            rawFinalNovel,
            options.Series,
            out int postMergeFixes,
            enforceZeroEllipsis: true,
            stripResidualChinese: true);
        totalAutoFixes += postMergeFixes;

        if (totalAutoFixes > 0)
        {
            report.Issues.Add(new QaIssue
            {
                Severity = QaSeverity.Info,
                RuleCode = "AUTO_NORMALIZED",
                Message = $"Đã tự động chuẩn hóa {totalAutoFixes} điểm danh xưng, dấu câu TTS & dọn sạch dấu ba chấm/chữ Hán.",
                AffectedCount = totalAutoFixes
            });
        }

        NovelQaValidator.ValidateFinalNovelOutput(finalNovelMarkdown, options.Series, report);

        await File.WriteAllTextAsync(paths.NovelViMarkdownPath, finalNovelMarkdown, Utf8Clean, CancellationToken.None);
        await File.WriteAllTextAsync(paths.QaReportJsonPath, JsonSerializer.Serialize(report, PrettyJson), Utf8Clean, CancellationToken.None);

        return new PipelineExecutionResult
        {
            Paths = paths,
            Report = report,
            Chapters = allCompletedChapters,
            FinalNovelMarkdown = finalNovelMarkdown
        };
    }

    public static string ComposeCleanNovelMarkdown(IReadOnlyList<TranslatedChapter> chapters)
    {
        if (chapters.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        for (int i = 0; i < chapters.Count; i++)
        {
            var ch = chapters[i];
            if (i > 0)
            {
                sb.AppendLine();
            }

            sb.AppendLine($"## {ch.ChapterTitleVi}");
            sb.AppendLine();

            foreach (var p in ch.Paragraphs.Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                sb.AppendLine(p);
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    private static int EstimateRemainingWorkChunks(
        List<SourceChapter> chapters,
        ChapterCheckpointRecord[] checkpoints,
        TranslationOptions options,
        bool isTargetedMode,
        HashSet<string> effectiveTargetedHashes)
    {
        int total = 0;
        int chunkSize = Math.Max(500, options.MaxSourceCharsPerChunk);

        for (int i = 0; i < chapters.Count; i++)
        {
            bool willRun = isTargetedMode
                ? effectiveTargetedHashes.Contains(chapters[i].ContentHash)
                : (!options.SkipAlreadyTranslatedChapters || checkpoints[i].Status != ChapterTranslationStatus.Completed);

            if (!willRun) continue;

            int est = Math.Max(1, (int)Math.Ceiling((double)Math.Max(1, chapters[i].CleanedBody.Length) / chunkSize));
            if (!options.ForceRetranslateTargetedChapters && checkpoints[i].Status == ChapterTranslationStatus.PartialDraft)
                est = Math.Max(1, est - checkpoints[i].CompletedChunks.Count);
            total += est;
        }
        return total;
    }

    private static List<SourceChapter> FilterByChapterRange(List<SourceChapter> all, int? startChapter, int? endChapter)
    {
        int? min = startChapter is > 0 ? startChapter : null;
        int? max = endChapter is > 0 ? endChapter : null;
        if (!min.HasValue && !max.HasValue)
            return all;

        var filtered = new List<SourceChapter>();
        for (int i = 0; i < all.Count; i++)
        {
            var ch = all[i];
            int effectiveNumber = ch.ChapterNumber ?? (i + 1);
            if (min.HasValue && effectiveNumber < min.Value) continue;
            if (max.HasValue && effectiveNumber > max.Value) continue;
            filtered.Add(ch);
        }
        return filtered;
    }
}
