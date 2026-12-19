using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LangKinhHuKhong.Desktop.Engine.AiClient;
using LangKinhHuKhong.Desktop.Engine.Memory;
using LangKinhHuKhong.Desktop.Engine.Models;
using LangKinhHuKhong.Desktop.Engine.PostProcessing;
using LangKinhHuKhong.Desktop.Engine.Preprocessing;

namespace LangKinhHuKhong.Desktop.Engine.Pipeline;

public sealed class NovelTranslationPipeline
{
    private readonly IAiTranslatorClient _client;
    private static readonly Encoding Utf8Clean = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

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
        if (!File.Exists(options.DnaFilePath))
            throw new FileNotFoundException($"Không tìm thấy file DNA đầu vào tại: {options.DnaFilePath}");

        var dnaMarkdown = await File.ReadAllTextAsync(options.DnaFilePath, Encoding.UTF8, cancellationToken);
        var immutableSystemPrompt = DnaPromptBuilder.BuildImmutableSystemPrompt(dnaMarkdown, options);

        var report = new QaReport
        {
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
        bool isTargetedMode = options.TargetedChapterHashes.Count > 0;

        if (isTargetedMode)
        {
            progressLogger?.Invoke($"[DỊCH RIÊNG LẺ / DỊCH BÙ CÓ NỐI MẠCH]: Chỉ định {options.TargetedChapterHashes.Count} chương mục tiêu.");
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
            if (isTargetedMode && options.ForceRetranslateTargetedChapters && options.TargetedChapterHashes.Contains(src.ContentHash))
            {
                workspaceStore.DeleteCheckpointForFreshRetranslate(options.Series, src.ContentHash);
            }
            currentCheckpoints[i] = workspaceStore.InspectChapterState(src, options.Series);
        }

        int totalAutoFixes = 0;
        int completedWorkChunks = 0;
        int estimatedWorkChunks = Math.Max(1, EstimateRemainingWorkChunks(sourceChapters, currentCheckpoints, options, isTargetedMode));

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
            finalNovelMarkdown = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(rawMd, options.Series, out _);
            await File.WriteAllTextAsync(paths.NovelViMarkdownPath, finalNovelMarkdown, Utf8Clean, CancellationToken.None);
        }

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

            bool shouldTranslateThisChapter = isTargetedMode
                ? options.TargetedChapterHashes.Contains(srcChapter.ContentHash)
                : (!options.SkipAlreadyTranslatedChapters ||
                   checkpoint.Status != ChapterTranslationStatus.Completed ||
                   checkpoint.FinalChapter is null);

            if (!shouldTranslateThisChapter)
            {
                if (checkpoint.FinalChapter is { Paragraphs.Count: > 0 } existingCompleted)
                {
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

            progressLogger?.Invoke($"[{chIdx + 1}/{sourceChapters.Count}] Đang dịch {srcChapter.RawHeader} ({srcChapter.CleanedBody.Length} chữ -> {chunks.Count} phần){continuityLogTag}…");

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
                            out int titleFixes);
                        totalAutoFixes += titleFixes;
                    }

                    var normalizedParas = NovelTextNormalizer.NormalizeNovelParagraphs(
                        payload.Paragraphs,
                        options.Series,
                        characterStore,
                        out int paraFixes);
                    totalAutoFixes += paraFixes;
                    chapterResult.Paragraphs.AddRange(normalizedParas);

                    foreach (var quote in payload.HighlightQuotes)
                    {
                        var cleanQuote = new HighlightQuote
                        {
                            Speaker = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(quote.Speaker, options.Series, out int spFix),
                            QuoteVi = NovelTextNormalizer.NormalizeNovelParagraphs([quote.QuoteVi], options.Series, characterStore, out int qFix)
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
                    fallbackTitle, options.Series, out int fbFixes);
                totalAutoFixes += fbFixes;
            }

            if (options.EnableLivingMemory)
            {
                var (newCharCount, typoAlertCount) = characterStore.UpdateAfterChapter(
                    srcChapter,
                    chapterResult.NewEntities,
                    chapterResult.AuthorTypos);

                storylineStore.RecordCompletedChapter(srcChapter, chapterResult);

                if (newCharCount > 0 || typoAlertCount > 0)
                {
                    progressLogger?.Invoke(
                        $"   📘 [SỔ NHÂN VẬT & MẠCH TRUYỆN] Cập nhật số lần gọi (+{newCharCount} tên mới{(typoAlertCount > 0 ? $", ⚠️ {typoAlertCount} đánh dấu tác giả viết nhầm!" : "")}).");
                }
            }

            var continuityAudit = StoryContinuityInspector.InspectChapterContinuity(
                srcChapter,
                chapterResult,
                prevCompleted,
                nextCompleted,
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
                srcChapter,
                options.Series,
                chunks.Count,
                chapterResult,
                continuityNote: continuitySummary,
                hasContinuityWarning: !continuityAudit.IsCoherent);

            var completedSnap = workspaceStore.InspectChapterState(srcChapter, options.Series);
            currentCheckpoints[chIdx] = completedSnap;
            chapterCheckpointChangedCallback?.Invoke(completedSnap);

            await FlushCheckpointNovelFileAsync();
            chapterCompletedLiveCallback?.Invoke(chapterResult, report.ApiUsage);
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
        finalNovelMarkdown = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(rawFinalNovel, options.Series, out int postMergeFixes);
        totalAutoFixes += postMergeFixes;

        if (totalAutoFixes > 0)
        {
            report.Issues.Add(new QaIssue
            {
                Severity = QaSeverity.Info,
                RuleCode = "AUTO_NORMALIZED",
                Message = $"Đã tự động chuẩn hóa {totalAutoFixes} điểm danh xưng & dấu câu văn học.",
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
                sb.AppendLine("---");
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
        bool isTargetedMode)
    {
        int total = 0;
        int chunkSize = Math.Max(500, options.MaxSourceCharsPerChunk);

        for (int i = 0; i < chapters.Count; i++)
        {
            bool willRun = isTargetedMode
                ? options.TargetedChapterHashes.Contains(chapters[i].ContentHash)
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
