using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LangKinhHuKhong.Desktop.Engine.AiClient;
using LangKinhHuKhong.Desktop.Engine.Memory;
using LangKinhHuKhong.Desktop.Engine.Models;
using LangKinhHuKhong.Desktop.Engine.Pipeline;
using LangKinhHuKhong.Desktop.Engine.PostProcessing;
using LangKinhHuKhong.Desktop.Engine.Preprocessing;

namespace LangKinhHuKhong.Tests;

public sealed class DnaPipelineTests
{
    [Fact]
    public void SourceCleaner_RemovesWebAds_PreservesDialogue_AndMergesSplitChaptersWithoutOverlap()
    {
        string raw = """
            溫馨提示：請退出閱讀模式！
            VIP會員免廣告暢讀
            <script>alert('ad');</script>
            第1915章 活閻王出手 (1/2)
            高陽笑道：「這張VIP雅座，今日歸本官了。」
            崔星河心頭一震。

            第1915章 活閻王出手 (2/2)
            崔星河心頭一震。
            武曌淡淡道：「准奏。」
            """;

        var (chapters, warnings) = SourceCleanerAndParser.ParseAndMergeChapters(raw);

        Assert.Empty(warnings);
        Assert.Single(chapters);
        Assert.Equal(1915, chapters[0].ChapterNumber);
        Assert.DoesNotContain("溫馨提示", chapters[0].CleanedBody);
        Assert.DoesNotContain("免廣告", chapters[0].CleanedBody);
        Assert.Contains("這張VIP雅座", chapters[0].CleanedBody);

        int countOverlapLine = chapters[0].CleanedBody.Split("崔星河心頭一震。").Length - 1;
        Assert.Equal(1, countOverlapLine);
    }

    [Fact]
    public void ChineseNumeralChapterHeading_ParsesCorrectly()
    {
        Assert.Equal(1912, SourceCleanerAndParser.TryParseChineseOrArabicNumber("一千九百一十二"));
        Assert.Equal(12, SourceCleanerAndParser.TryParseChineseOrArabicNumber("十二"));
        Assert.Equal(2005, SourceCleanerAndParser.TryParseChineseOrArabicNumber("兩千零五"));
    }

    [Fact]
    public void NaturalStringComparer_OrdersDroppedChapterFilesNumerically()
    {
        var files = new[] { "chuong_10.txt", "chuong_2.txt", "chuong_1912_2.txt", "chuong_1912_1.txt", "chuong_1.txt" };
        var sorted = files.OrderBy(x => x, NaturalStringComparer.Instance).ToArray();

        Assert.Equal(["chuong_1.txt", "chuong_2.txt", "chuong_10.txt", "chuong_1912_1.txt", "chuong_1912_2.txt"], sorted);
    }

    [Fact]
    public void CaoDuongHardLocks_EnforceGiaDiep_DaiYen_ThucPhaThien_AndProtectGenericSeries()
    {
        string raw = "Sứ đoàn Đại Yên do Ca Diệp, Ca Diếp, Xích Phá Thiên, Thước Phá Thiên và Yên Vô Song dẫn đầu; không thất bại thì củng đang trên đường thất bại.";

        string lockedCaoDuong = NovelTextNormalizer.ApplyGlossaryAndStyleLocks(raw, SeriesProfile.CaoDuong, out int fixes);
        Assert.True(fixes >= 6);
        Assert.DoesNotContain("Ca Diệp", lockedCaoDuong, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ca Diếp", lockedCaoDuong, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Đại Yên", lockedCaoDuong, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Xích Phá Thiên", lockedCaoDuong, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Yên Vô Song", lockedCaoDuong, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Già Diệp", lockedCaoDuong);
        Assert.Contains("Đại Yến", lockedCaoDuong);
        Assert.Contains("Thức Phá Thiên", lockedCaoDuong);
        Assert.Contains("Yến Vô Song", lockedCaoDuong);
        Assert.Contains("thì cũng đang trên đường", lockedCaoDuong);

        string generic = NovelTextNormalizer.ApplyGlossaryAndStyleLocks("Đại Yên và Ca Diệp trong truyện khác.", SeriesProfile.Generic, out _);
        Assert.Contains("Đại Yên", generic);
        Assert.Contains("Ca Diệp", generic);
    }

    [Fact]
    public void ContextualTtsNormalizer_EliminatesAllEllipses_InjectsSceneTransitionPhrases_AndStripsChineseAndMarkdownStars()
    {
        var input = new[]
        {
            "*Lời tựa: Đêm khuya sâu thẳm, anh khóa chặt cô vào thế giới riêng...*",
            "“Ngươi...... ngươi…” Hắn lắp bắp không nói nên lời. . .",
            "***",
            "Hạ Phồn Tinh (夏繁星) sững sờ: “???”"
        };

        var normalized = NovelTextNormalizer.NormalizeNovelParagraphs(
            input,
            SeriesProfile.Generic,
            characterStore: null,
            out int fixes,
            stripResidualChinese: true);
        var joined = string.Join("\n", normalized);

        Assert.True(fixes > 0);
        // Tuyệt đối không còn dấu "...", "…", dấu sao Markdown hay chữ Hán làm ảnh hưởng TTS!
        Assert.DoesNotContain("...", joined);
        Assert.DoesNotContain("…", joined);
        Assert.DoesNotContain(". . .", joined);
        Assert.DoesNotContain("*", joined);
        Assert.DoesNotContain("???", joined);
        Assert.False(NovelTextNormalizer.ContainsResidualChinese(joined));

        // Ngập ngừng giữa câu chuyển thành dấu phẩy, cắt cảnh '***' tự động thêm câu dẫn chuyển mạch "Một lúc sau."
        Assert.Contains("Ngươi, ngươi.", joined);
        Assert.Contains("Một lúc sau.", joined);
        Assert.Contains("Hạ Phồn Tinh sững sờ:", joined);
    }

    [Fact]
    public void LegacyAppsettingsJson_WithOldEnumMode_DeserializesCleanlyWithoutLosingProviderPoolKeys()
    {
        string legacyJson = """
            {
              "Mode": "DichTrungVietTts",
              "Series": "CaoDuong",
              "EnableRollingPronounMemory": true,
              "ProviderPool": [
                {
                  "Provider": "GoogleGeminiFree",
                  "DisplayName": "Gemini",
                  "Enabled": true,
                  "BaseUrl": "https://generativelanguage.googleapis.com/v1beta/openai",
                  "Model": "gemini-3.8-flash",
                  "ApiKeys": ["key_1", "key_2"]
                }
              ]
            }
            """;

        var jsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        var opts = JsonSerializer.Deserialize<TranslationOptions>(legacyJson, jsonOpts);
        Assert.NotNull(opts);
        Assert.Equal(TranslationMode.DichTruyenChu, opts!.Mode);
        Assert.Equal(SeriesProfile.CaoDuong, opts.Series);
        Assert.Single(opts.ProviderPool);
        Assert.Equal(["key_1", "key_2"], opts.ProviderPool[0].ApiKeys);
    }

    [Fact]
    public async Task EndToEndNovelPipeline_WritesCleanUtf8NovelMarkdown_AndPassesStrictQa()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LkhkNovelTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string dnaPath = Path.Combine(tempDir, "dna.md");
            await File.WriteAllTextAsync(dnaPath, "# DNA STYLE V2.0 NOVEL\nQuy chuẩn dịch truyện chữ văn học.");

            var options = new TranslationOptions
            {
                DnaFilePath = dnaPath,
                OutputDirectory = tempDir,
                ChapterCacheDirectory = Path.Combine(tempDir, "chapters_cache"),
                Series = SeriesProfile.CaoDuong
            };

            string rawCn = """
                第1912章 迦葉入大燕
                高陽看著迦葉與尺破天，淡淡一笑。

                第1913章 破局
                武曌頷首。
                """;

            var pipeline = new NovelTranslationPipeline(new FakeMultiChapterNovelClient());
            var result = await pipeline.ExecuteDetailedAsync(rawCn, "batch_novel", options);

            Assert.True(result.Report.IsCleanForPublish, string.Join("; ", result.Report.Issues.Select(i => i.Message)));
            Assert.Equal(2, result.Report.TotalChaptersProcessed);
            Assert.True(File.Exists(result.Paths.NovelViMarkdownPath));
            Assert.True(File.Exists(result.Paths.CharacterRegistryMdPath));
            Assert.True(File.Exists(result.Paths.StorylineMdPath));

            // File Markdown truyện chuẩn UTF-8 sạch không BOM
            byte[] mdBytes = await File.ReadAllBytesAsync(result.Paths.NovelViMarkdownPath);
            Assert.False(mdBytes.Length >= 3 && mdBytes[0] == 0xEF && mdBytes[1] == 0xBB && mdBytes[2] == 0xBF);

            string novelContent = await File.ReadAllTextAsync(result.Paths.NovelViMarkdownPath, Encoding.UTF8);
            Assert.Contains("## Chương 1912: Già Diệp vào Đại Yến", novelContent);
            Assert.Contains("## Chương 1913: Phá cục", novelContent);
            Assert.DoesNotContain("Ca Diệp", novelContent, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Đại Yên", novelContent, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class FakeMultiChapterNovelClient : IAiTranslatorClient
    {
        public Task<(ChunkTranslationPayload Payload, ApiUsageStats Usage)> TranslateChunkAsync(
            string cachedSystemPrompt,
            ChapterChunk chunk,
            TranslationOptions options,
            CancellationToken cancellationToken = default)
        {
            var payload = chunk.ChapterNumber == 1912
                ? new ChunkTranslationPayload
                {
                    ChapterTitleVi = "Chương 1912: Ca Diệp vào Đại Yên",
                    Paragraphs =
                    [
                        "Cao Dương nhìn Ca Diệp và Xích Phá Thiên bước vào đại điện, khóe môi khẽ nhếch lên một nụ cười sâu xa…",
                        "Không khí trong điện trầm xuống như mặt hồ trước cơn giông."
                    ],
                    PlotSummary = "Cao Dương đón sứ đoàn Già Diệp và Thức Phá Thiên tại đại điện Đại Yến.",
                    HighlightQuotes =
                    [
                        new HighlightQuote
                        {
                            Speaker = "Cao Dương",
                            QuoteVi = "Không rơi vào bẫy thì củng đang trên đường rơi vào bẫy.",
                            Category = "Đấu trí triều đường",
                            Score = 9
                        }
                    ]
                }
                : new ChunkTranslationPayload
                {
                    ChapterTitleVi = "Chương 1913: Phá cục",
                    Paragraphs =
                    [
                        "Ánh nến trong ngự thư phòng khẽ lay động theo làn gió đêm. Võ Chiếu đặt bút châu phê xuống, khẽ gật đầu chuẩn tấu."
                    ],
                    PlotSummary = "Võ Chiếu chuẩn tấu kế sách phá cục trong đêm."
                };

            return Task.FromResult((payload, new ApiUsageStats
            {
                TotalRequests = 1,
                PromptTokens = 3000,
                CompletionTokens = 200,
                PromptCacheHitTokens = 2600,
                PromptCacheMissTokens = 400
            }));
        }
    }

    [Fact]
    public void CompactTagStreamParser_StripsThinkBlocks_AndParsesLiteraryParagraphsQuotesEntitiesAndTypos()
    {
        string compactStream = """
            <think>
            Phân tích xưng hô: 叶凡 là Diệp Phàm, xưng em - chị với thiếu phụ trên tàu.
            </think>
            @TITLE: Chương 1: Thiếu phụ mỹ diễm
            “Chị đẹp ơi, chị có thể chỉ giúp em từ tiếng Anh này đọc thế nào không?”

            Trên chuyến tàu từ Ly Sơn đi thành phố Lâm Hải, một thiếu niên mặc sơ mi trắng cầm cuốn tạp chí bước tới.
            @PLOT: Diệp Phàm lần đầu xuống núi đi Lâm Hải, bắt chuyện với thiếu phụ xinh đẹp trên tàu.
            @QUOTE: Diệp Phàm | 9 | Hài hước tự nhiên | Chị đẹp ơi, chị có thể chỉ giúp em từ tiếng Anh này đọc thế nào không? | 这位姐姐，能告诉我这个单词念什么么？
            @ENTITY: 叶凡 -> Diệp Phàm | Thiếu niên 18 tuổi, xưng em - chị với người lạ; xưng cháu - dì nhỏ
            @TYPO: 苏茹雪 => 苏如雪 | Tô Như Tuyết | Tác giả gõ nhầm chữ đồng âm 茹
            """;

        var parsed = CompactTagStreamParser.ParseModelContent(compactStream);

        Assert.Equal("Chương 1: Thiếu phụ mỹ diễm", parsed.ChapterTitleVi);
        Assert.Equal(2, parsed.Paragraphs.Count);
        Assert.DoesNotContain("Phân tích xưng hô", string.Join(" ", parsed.Paragraphs));
        Assert.Contains("xuống núi đi Lâm Hải", parsed.PlotSummary);

        Assert.Single(parsed.HighlightQuotes);
        Assert.Equal("Diệp Phàm", parsed.HighlightQuotes[0].Speaker);
        Assert.Equal(9, parsed.HighlightQuotes[0].Score);

        Assert.Single(parsed.NewEntities);
        Assert.Equal("叶凡", parsed.NewEntities[0].Cn);
        Assert.Equal("Diệp Phàm", parsed.NewEntities[0].Vi);

        Assert.Single(parsed.AuthorTypos);
        Assert.Equal("苏茹雪", parsed.AuthorTypos[0].TypoCn);
        Assert.Equal("苏如雪", parsed.AuthorTypos[0].CanonicalCn);
    }

    [Fact]
    public async Task MultiProviderPoolClient_RotatesKeysOnSameModelFirst_AndFailsOverOn402BalanceExhausted()
    {
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string key = req.Headers.Authorization?.Parameter ?? string.Empty;

            if (key == "gemini_key_1")
            {
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("""{"error":{"message":"Rate limit RPM exceeded"}}""")
                };
            }

            if (key == "gemini_key_2")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {
                          "choices":[{"message":{"content":"@TITLE: Chương 1: Mở màn\nDiệp Phàm bước xuống sân ga Lâm Hải."}}],
                          "usage":{"prompt_tokens":1000,"completion_tokens":50,"prompt_tokens_details":{"cached_tokens":800}}
                        }
                        """)
                };
            }

            if (key == "deepseek_empty_balance")
            {
                return new HttpResponseMessage(HttpStatusCode.PaymentRequired)
                {
                    Content = new StringContent("""{"error":{"message":"Insufficient Balance","code":"insufficient_balance_error"}}""")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {
                      "choices":[{"message":{"content":"@TITLE: Chương 1: Đại điện\nCao Dương khẽ mỉm cười."}}],
                      "usage":{"prompt_tokens":1200,"completion_tokens":40}
                    }
                    """)
            };
        });

        using var http = new HttpClient(handler);
        var poolClient = new MultiProviderPoolClient(http);

        var optionsSameModel = new TranslationOptions
        {
            UseMultiProviderPool = true,
            ProviderPool =
            [
                new ProviderEndpointSlot
                {
                    Provider = AiProviderKind.GoogleGeminiFree,
                    DisplayName = "Gemini Free",
                    Enabled = true,
                    BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
                    Model = "gemini-3.8-flash",
                    ApiKeys = ["gemini_key_1", "gemini_key_2"],
                    SameModelCooldownSeconds = 1,
                    PacingDelayMs = 0
                },
                new ProviderEndpointSlot
                {
                    Provider = AiProviderKind.OpenRouterFree,
                    DisplayName = "OpenRouter Free",
                    Enabled = true,
                    BaseUrl = "https://openrouter.ai/api/v1",
                    Model = "openrouter/free",
                    ApiKeys = ["or_key_1"],
                    PacingDelayMs = 0
                }
            ]
        };

        var (payload1, usage1) = await poolClient.TranslateChunkAsync("SYS", new ChapterChunk { ChunkIndex = 1, TotalChunks = 1, SourceText = "叶凡下车。" }, optionsSameModel);
        Assert.Equal(1, usage1.SameModelKeyRotations);
        Assert.Equal(0, usage1.ProviderFailovers);
        Assert.Equal(800, usage1.PromptCacheHitTokens);
        Assert.Single(payload1.Paragraphs);

        var poolClient2 = new MultiProviderPoolClient(http);
        var optionsFailover402 = new TranslationOptions
        {
            UseMultiProviderPool = true,
            ProviderPool =
            [
                new ProviderEndpointSlot
                {
                    Provider = AiProviderKind.DeepSeekOfficial,
                    DisplayName = "DeepSeek Official",
                    Enabled = true,
                    BaseUrl = "https://api.deepseek.com",
                    Model = "deepseek-chat",
                    ApiKeys = ["deepseek_empty_balance"],
                    PacingDelayMs = 0
                },
                new ProviderEndpointSlot
                {
                    Provider = AiProviderKind.OpenRouterFree,
                    DisplayName = "OpenRouter Free",
                    Enabled = true,
                    BaseUrl = "https://openrouter.ai/api/v1",
                    Model = "openrouter/free",
                    ApiKeys = ["or_key_1"],
                    PacingDelayMs = 0
                }
            ]
        };

        var (payload2, usage2) = await poolClient2.TranslateChunkAsync("SYS", new ChapterChunk { ChunkIndex = 1, TotalChunks = 1, SourceText = "高陽一笑。" }, optionsFailover402);
        Assert.Equal(1, usage2.ProviderFailovers);
        Assert.Single(payload2.Paragraphs);
    }

    [Fact]
    public void MarkdownHeadings_WithBookTitlePrefix_ParseIntoIndividualChaptersNotOneGiantChunk()
    {
        string markdownBook = """
            # 好色小姨

            ## 第 1 章 美艳少妇
            “这位姐姐，能告诉我这个单词念什么么？”
            少年名叫叶凡。

            ## 第 2 章 初到临海
            列车缓缓停靠在站台。
            """;

        var (chapters, warnings) = SourceCleanerAndParser.ParseAndMergeChapters(markdownBook);

        Assert.Empty(warnings);
        Assert.Equal(2, chapters.Count);
        Assert.Equal(1, chapters[0].ChapterNumber);
        Assert.Equal("美艳少妇", chapters[0].RawTitle);
        Assert.Equal(2, chapters[1].ChapterNumber);
        Assert.Equal("初到临海", chapters[1].RawTitle);
    }

    [Fact]
    public async Task FiveAccountsRoundRobin_DistributesEvenlyAcrossAll5Keys_AndAutoCompactsOn413()
    {
        var hitKeys = new List<string>();
        bool firstCall413Triggered = false;

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string key = req.Headers.Authorization?.Parameter ?? string.Empty;
            if (key == "acc_1" && !firstCall413Triggered)
            {
                firstCall413Triggered = true;
                return new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge)
                {
                    Content = new StringContent("""{"error":{"message":"Request too large for model in organization on_demand TPM"}}""")
                };
            }

            hitKeys.Add(key);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {
                      "choices":[{"message":{"content":"@TITLE: Chương 1\nDiệp Phàm mỉm cười bước đi."}}],
                      "usage":{"prompt_tokens":950,"completion_tokens":45}
                    }
                    """)
            };
        });

        using var http = new HttpClient(handler);
        var client = new MultiProviderPoolClient(http);
        var opts = new TranslationOptions
        {
            UseMultiProviderPool = true,
            ProviderPool =
            [
                new ProviderEndpointSlot
                {
                    Provider = AiProviderKind.GoogleGeminiFree,
                    DisplayName = "Gemini 5 Accounts",
                    Enabled = true,
                    BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
                    Model = "gemini-3.8-flash",
                    ApiKeys = ["acc_1", "acc_2", "acc_3", "acc_4", "acc_5"],
                    PacingDelayMs = 0
                }
            ]
        };

        for (int i = 1; i <= 5; i++)
        {
            await client.TranslateChunkAsync("LARGE_RAW_SYS_PROMPT", new ChapterChunk { ChunkIndex = i, TotalChunks = 5, SourceText = "叶凡一笑。" }, opts);
        }

        Assert.True(firstCall413Triggered);
        Assert.Equal(["acc_1", "acc_2", "acc_3", "acc_4", "acc_5"], hitKeys);
    }

    [Fact]
    public async Task PartialDraft_WhenMultiChunkChapterFailsMidway_SavesChunk1AndResumesOnlyChunk2OnRetry()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LkhkPartial_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string dnaPath = Path.Combine(tempDir, "dna.md");
            await File.WriteAllTextAsync(dnaPath, "# DNA V2.0");

            string para1 = string.Concat(Enumerable.Repeat("高陽在御書房內侃侃而談，滿朝文武皆屏息凝神。", 18));
            string para2 = string.Concat(Enumerable.Repeat("武曌聽罷微微頷首，當場准奏此計。", 18));
            string rawLongChapter = $"## 第 10 章 連環奇計\n{para1}\n\n{para2}";

            var (parsed, _) = SourceCleanerAndParser.ParseAndMergeChapters(rawLongChapter);
            Assert.Single(parsed);

            bool shouldFailChunk2 = true;
            var calledChunkIndices = new List<int>();

            var flakyClient = new DelegateStubClient(chunk =>
            {
                calledChunkIndices.Add(chunk.ChunkIndex);
                if (chunk.ChunkIndex == 2 && shouldFailChunk2)
                    throw new HttpRequestException("Simulated quota drop on chunk 2");

                return new ChunkTranslationPayload
                {
                    ChapterTitleVi = chunk.ChunkIndex == 1 ? "Chương 10: Liên hoàn kỳ kế" : string.Empty,
                    Paragraphs = [string.Concat(Enumerable.Repeat($"Nội dung văn học đã dịch đầy đủ của phần {chunk.ChunkIndex}. ", 15))]
                };
            });

            var opts = new TranslationOptions
            {
                DnaFilePath = dnaPath,
                OutputDirectory = tempDir,
                ChapterCacheDirectory = Path.Combine(tempDir, "chapters_cache"),
                MaxSourceCharsPerChunk = 550
            };

            var pipeline = new NovelTranslationPipeline(flakyClient);

            await Assert.ThrowsAsync<HttpRequestException>(() => pipeline.ExecuteDetailedAsync(rawLongChapter, "draft_test", opts));

            var store = new ChapterWorkspaceStore(opts.ChapterCacheDirectory);
            var snapAfterCrash = store.InspectChapterState(parsed[0], opts.Series);
            Assert.Equal(ChapterTranslationStatus.PartialDraft, snapAfterCrash.Status);
            Assert.Single(snapAfterCrash.CompletedChunks);
            Assert.True(snapAfterCrash.CompletedChunks.ContainsKey(1));

            calledChunkIndices.Clear();
            shouldFailChunk2 = false;
            var resResume = await pipeline.ExecuteDetailedAsync(rawLongChapter, "draft_test", opts);

            Assert.Equal([2], calledChunkIndices);
            Assert.Single(resResume.Chapters);
            var snapAfterResume = store.InspectChapterState(parsed[0], opts.Series);
            Assert.Equal(ChapterTranslationStatus.Completed, snapAfterResume.Status);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task IsolatedRetranslation_InjectsPrevTailAndNextHeadBridges_AndDetectsRegisterDrift()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LkhkContinuity_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string dnaPath = Path.Combine(tempDir, "dna.md");
            await File.WriteAllTextAsync(dnaPath, "# DNA V2.0");

            string raw3Chapters = """
                ## 第 1 章 朝堂
                武曌冷聲開口。
                ## 第 2 章 毒計
                高陽獻上奇策。
                ## 第 3 章 破敵
                崔星河領命出征。
                """;

            var (parsed, _) = SourceCleanerAndParser.ParseAndMergeChapters(raw3Chapters);
            Assert.Equal(3, parsed.Count);

            ChapterChunk? capturedRetranslatedCh2Chunk = null;
            bool retranslatingWithModernDrift = false;

            var bridgeClient = new DelegateStubClient(chunk =>
            {
                if (chunk.ChapterNumber == 2 && retranslatingWithModernDrift)
                {
                    capturedRetranslatedCh2Chunk = chunk;
                    return new ChunkTranslationPayload
                    {
                        ChapterTitleVi = "Chương 2: Độc kế",
                        Paragraphs = ["Cao Dương mỉm cười nói: “Anh ấy và cô ấy bảo tớ với cậu cứ đi trước đi.”"]
                    };
                }

                return new ChunkTranslationPayload
                {
                    ChapterTitleVi = $"Chương {chunk.ChapterNumber}: Cổ trang chuẩn",
                    Paragraphs = [$"Võ Chiếu lạnh giọng phán: “Trẫm chuẩn tấu cho Chương {chunk.ChapterNumber}, ngươi và bản vương lập tức thi hành theo lệnh bệ hạ!”"]
                };
            });

            var baseOpts = new TranslationOptions
            {
                DnaFilePath = dnaPath,
                OutputDirectory = tempDir,
                ChapterCacheDirectory = Path.Combine(tempDir, "chapters_cache")
            };

            var pipeline = new NovelTranslationPipeline(bridgeClient);
            await pipeline.ExecuteDetailedAsync(raw3Chapters, "full3", baseOpts);

            retranslatingWithModernDrift = true;
            var isolatedOpts = new TranslationOptions
            {
                DnaFilePath = dnaPath,
                OutputDirectory = tempDir,
                ChapterCacheDirectory = Path.Combine(tempDir, "chapters_cache"),
                TargetedChapterHashes = [parsed[1].ContentHash],
                ForceRetranslateTargetedChapters = true
            };

            var isolatedRes = await pipeline.ExecuteDetailedAsync(raw3Chapters, "full3", isolatedOpts);

            Assert.NotNull(capturedRetranslatedCh2Chunk);
            Assert.Contains("Chương 1", capturedRetranslatedCh2Chunk!.PreviousTranslatedTail);
            Assert.Contains("Chương 3", capturedRetranslatedCh2Chunk!.NextChapterAnchorHead);
            Assert.Equal(3, isolatedRes.Chapters.Count);

            var store = new ChapterWorkspaceStore(baseOpts.ChapterCacheDirectory);
            var ch2Record = store.InspectChapterState(parsed[1], baseOpts.Series);
            Assert.True(ch2Record.HasContinuityWarning);
            Assert.Contains("Xung đột giọng xưng hô", ch2Record.ContinuityNote);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CharacterRegistryStore_IncrementsMentionCountsAcrossChapters_AndFlagsAuthorTyposWithoutDoubleCounting()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LkhkCharStore_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string charMdPath = Path.Combine(tempDir, "truyen.characters.md");
            File.WriteAllText(charMdPath, """
                # Danh sách nhân vật ban đầu
                - 苏如雪 -> Tô Như Tuyết | Dì nhỏ của Diệp Phàm, xưng dì - cháu
                - 崔星河 -> Thôi Tinh Hà | Trưởng lão nội môn
                """, Encoding.UTF8);

            var store = new CharacterRegistryStore(charMdPath);

            var ch1 = new SourceChapter
            {
                ChapterNumber = 1,
                ContentHash = "HASH_CH1",
                CleanedBody = "叶凡看着苏如雪。苏如雪笑了笑，对叶凡说崔星河来了。崔星河看着叶凡与苏如雪，崔星河和苏如雪向叶凡点头，崔星河转身离开，叶凡目送。"
            };

            store.UpdateAfterChapter(
                ch1,
                [new DetectedEntity { Cn = "叶凡", Vi = "Diệp Phàm", Note = "Nam chính, xưng cháu - dì với Tô Như Tuyết" }],
                []);

            var rankedAfterCh1 = store.GetRankedCharacters();
            Assert.Equal(5, rankedAfterCh1.First(c => c.SourceCn == "叶凡").TotalMentions);
            Assert.Equal(4, rankedAfterCh1.First(c => c.SourceCn == "苏如雪").TotalMentions);
            Assert.Equal(4, rankedAfterCh1.First(c => c.SourceCn == "崔星河").TotalMentions);

            var ch2 = new SourceChapter
            {
                ChapterNumber = 2,
                ContentHash = "HASH_CH2",
                CleanedBody = "叶凡走进别墅，喊了一声苏茹雪。苏茹雪看着叶凡，旁边崔星海也看向叶凡。"
            };

            var (_, typoAlerts) = store.UpdateAfterChapter(
                ch2,
                [
                    new DetectedEntity { Cn = "苏茹雪", Vi = "Tô Như Tuyết", Note = "Dì nhỏ" },
                    new DetectedEntity { Cn = "崔星海", Vi = "Thôi Tinh Hải", Note = "Trưởng lão" }
                ],
                []);

            Assert.True(typoAlerts >= 2);

            var reloaded = new CharacterRegistryStore(charMdPath);
            var rankedAfterCh2 = reloaded.GetRankedCharacters();

            var diepPham = rankedAfterCh2.First(c => c.SourceCn == "叶凡");
            Assert.Equal(8, diepPham.TotalMentions);

            var toNhuTuyet = rankedAfterCh2.First(c => c.SourceCn == "苏如雪");
            Assert.Contains("苏茹雪", toNhuTuyet.AuthorTypoVariantsCn);
            Assert.Equal(6, toNhuTuyet.TotalMentions);
            Assert.DoesNotContain(rankedAfterCh2, c => c.SourceCn == "苏茹雪");

            var suspectThoi = rankedAfterCh2.First(c => c.SourceCn == "崔星海");
            Assert.True(suspectThoi.IsSuspectAuthorTypo);
            Assert.Contains("崔星河", suspectThoi.AuthorTypoWarningNote);

            reloaded.UpdateAfterChapter(ch2, [], []);
            Assert.Equal(8, reloaded.GetRankedCharacters().First(c => c.SourceCn == "叶凡").TotalMentions);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task BrandNewSingleChapterAddedLater_AutomaticallyInheritsInsertedCharactersAndStorylineContinuity()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LkhkLivingFiles_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string dnaPath = Path.Combine(tempDir, "dna.md");
            string charMdPath = Path.Combine(tempDir, "bo_truyen.characters.md");
            string storyMdPath = Path.Combine(tempDir, "bo_truyen.storyline.md");

            await File.WriteAllTextAsync(dnaPath, "# DNA V2.0");
            await File.WriteAllTextAsync(storyMdPath, "Diệp Phàm từ núi Ly Sơn xuống thành phố Lâm Hải tìm dì nhỏ Tô Như Tuyết.");

            ChapterChunk? capturedCh2IsolatedChunk = null;

            var stubClient = new DelegateStubClient(chunk =>
            {
                if (chunk.ChapterNumber == 2)
                    capturedCh2IsolatedChunk = chunk;

                return new ChunkTranslationPayload
                {
                    ChapterTitleVi = $"Chương {chunk.ChapterNumber}: Diễn biến {chunk.ChapterNumber}",
                    PlotSummary = chunk.ChapterNumber == 1
                        ? "Diệp Phàm gặp Tô Như Tuyết trên chuyến tàu tới Lâm Hải và nhận ra chiếc tạp chí cầm ngược."
                        : "Hai dì cháu về tới biệt thự Lâm Hải.",
                    Paragraphs =
                    [
                        $"Đoạn kết của Chương {chunk.ChapterNumber}: Diệp Phàm cùng Tô Như Tuyết bước xuống sân ga Lâm Hải."
                    ],
                    NewEntities =
                    [
                        new DetectedEntity { Cn = "叶凡", Vi = "Diệp Phàm", Note = "Xưng cháu - dì nhỏ" },
                        new DetectedEntity { Cn = "苏如雪", Vi = "Tô Như Tuyết", Note = "Dì nhỏ" }
                    ]
                };
            });

            var opts = new TranslationOptions
            {
                Series = SeriesProfile.Generic,
                DnaFilePath = dnaPath,
                OutputDirectory = tempDir,
                ChapterCacheDirectory = Path.Combine(tempDir, "chapters_cache"),
                CharacterRegistryMarkdownPath = charMdPath,
                StorylineMarkdownPath = storyMdPath
            };

            var pipeline = new NovelTranslationPipeline(stubClient);

            string day1File = "## 第 1 章 列车奇遇\n叶凡看着苏如雪，叶凡笑了笑。";
            await pipeline.ExecuteDetailedAsync(day1File, "tap_1", opts);

            Assert.True(File.Exists(charMdPath));
            Assert.True(File.Exists(storyMdPath));

            string day2NewSingleChapter = "## 第 2 章 抵达别墅\n叶凡与苏如雪走进别墅。";
            await pipeline.ExecuteDetailedAsync(day2NewSingleChapter, "tap_2", opts);

            Assert.NotNull(capturedCh2IsolatedChunk);
            Assert.Contains("núi Ly Sơn", capturedCh2IsolatedChunk!.StorylineContextBlock);
            Assert.Contains("chiếc tạp chí cầm ngược", capturedCh2IsolatedChunk!.StorylineContextBlock);
            Assert.Contains("bước xuống sân ga Lâm Hải", capturedCh2IsolatedChunk!.PreviousTranslatedTail);
            Assert.Contains("叶凡 => Diệp Phàm [Đã gọi: 2 lần]", capturedCh2IsolatedChunk!.CharacterGlossaryBlock);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task MultiChapterBatching_Packs3ChaptersInto1SingleHttpRequest_AndPersistsAll3IndividuallyToCache()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LkhkMegaBatch_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            string dnaPath = Path.Combine(tempDir, "dna.md");
            await File.WriteAllTextAsync(dnaPath, "# DNA V2.0");

            string raw3Chapters = """
                ## 第 1 章 列车奇遇
                叶凡拿着一本英文杂志走到了少妇身前。
                ## 第 2 章 抵达临海
                列车缓缓停靠在临海市站台，叶凡走下车厢。
                ## 第 3 章 小姨别墅
                苏如雪打开别墅大门，微笑着看向叶凡。
                """;

            int httpChatCalls = 0;
            var handler = new StubHttpMessageHandler((req, _) =>
            {
                httpChatCalls++;
                string batchedReply = """
                    @CHAPTER_BEGIN: 1
                    @TITLE: Chương 1: Kỳ ngộ trên tàu
                    Diệp Phàm cầm một cuốn tạp chí tiếng Anh thong thả bước tới trước mặt thiếu phụ xinh đẹp trên chuyến tàu.
                    @PLOT: Diệp Phàm bắt chuyện trên tàu.
                    @ENTITY: 叶凡 -> Diệp Phàm | Thiếu niên xuống núi

                    @CHAPTER_BEGIN: 2
                    @TITLE: Chương 2: Tới thành phố Lâm Hải
                    Đoàn tàu từ từ dừng lại ở sân ga thành phố Lâm Hải, Diệp Phàm khoác túi bước xuống khỏi toa tàu đông đúc.
                    @PLOT: Diệp Phàm đặt chân tới sân ga Lâm Hải.

                    @CHAPTER_BEGIN: 3
                    @TITLE: Chương 3: Biệt thự của dì nhỏ
                    Tô Như Tuyết mở cánh cổng biệt thự sang trọng, khẽ mỉm cười dịu dàng nhìn về phía Diệp Phàm vừa tới nơi.
                    @PLOT: Diệp Phàm gặp Tô Như Tuyết tại biệt thự.
                    @ENTITY: 苏如雪 -> Tô Như Tuyết | Dì nhỏ của Diệp Phàm
                    """;

                var jsonResp = JsonSerializer.Serialize(new
                {
                    choices = new[] { new { message = new { content = batchedReply } } },
                    usage = new { prompt_tokens = 2100, completion_tokens = 380 }
                });

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(jsonResp, Encoding.UTF8, "application/json")
                };
            });

            using var http = new HttpClient(handler);
            var poolClient = new MultiProviderPoolClient(http);
            var pipeline = new NovelTranslationPipeline(poolClient);

            var opts = new TranslationOptions
            {
                DnaFilePath = dnaPath,
                OutputDirectory = tempDir,
                ChapterCacheDirectory = Path.Combine(tempDir, "chapters_cache"),
                ChaptersPerRequest = 3,
                MaxSourceCharsPerChunk = 5500,
                ProviderPool =
                [
                    new ProviderEndpointSlot
                    {
                        Provider = AiProviderKind.GoogleGeminiFree,
                        DisplayName = "Gemini 3.8 Flash",
                        Enabled = true,
                        BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
                        Model = "gemini-3.8-flash",
                        ApiKeys = ["gem_key_1"],
                        PacingDelayMs = 0
                    }
                ]
            };

            var res = await pipeline.ExecuteDetailedAsync(raw3Chapters, "mega_batch", opts);

            // Cả 3 chương được dịch trọn vẹn chỉ bằng ĐÚNG 1 REQUEST HTTP DUY NHẤT!
            Assert.Equal(1, httpChatCalls);
            Assert.Equal(1, res.Report.ApiUsage.TotalRequests);
            Assert.Equal(3, res.Chapters.Count);
            Assert.Contains("## Chương 1: Kỳ ngộ trên tàu", res.FinalNovelMarkdown);
            Assert.Contains("## Chương 2: Tới thành phố Lâm Hải", res.FinalNovelMarkdown);
            Assert.Contains("## Chương 3: Biệt thự của dì nhỏ", res.FinalNovelMarkdown);

            // Cả 3 chương đều được tách lưu riêng lẻ vào Cache trên đĩa ở trạng thái Completed
            var (parsedSources, _) = SourceCleanerAndParser.ParseAndMergeChapters(raw3Chapters);
            var ws = new ChapterWorkspaceStore(opts.ChapterCacheDirectory);
            foreach (var src in parsedSources)
            {
                Assert.Equal(ChapterTranslationStatus.Completed, ws.InspectChapterState(src, opts.Series).Status);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task GeminiPerDayExhaustion_AutomaticallyCascadesToSiblingModelBucketOnSameApiKeys()
    {
        var calledModels = new List<(string Model, string Key)>();

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.ToString();
            string key = req.Headers.Authorization?.Parameter ?? string.Empty;

            if (req.Method == HttpMethod.Get && url.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {
                          "data": [
                            {"id": "models/gemini-3.8-flash"},
                            {"id": "models/gemini-3.5-flash-lite"},
                            {"id": "models/gemma-4-31b-it"}
                          ]
                        }
                        """)
                };
            }

            string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(body);
            string model = doc.RootElement.GetProperty("model").GetString()!;
            calledModels.Add((model, key));

            if (model == "gemini-3.8-flash")
            {
                // Giả lập cả 2 Key đều chạm trần RPD ngày (PerDay) trên gemini-3.8-flash
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("""
                        {"error":{"code":429,"message":"Quota exceeded for metric: GenerateRequestsPerDayPerProjectPerModel-FreeTier"}}
                        """)
                };
            }

            // Bể RPD độc lập của gemini-3.5-flash-lite trên CHÍNH CÁC KEY ĐÓ vẫn còn nguyên và dịch thành công!
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {
                      "choices":[{"message":{"content":"@TITLE: Chương 5: Mở bể phụ\nDiệp Phàm bước vào đại sảnh Lâm Hải."}}],
                      "usage":{"prompt_tokens":900,"completion_tokens":40}
                    }
                    """)
            };
        });

        using var http = new HttpClient(handler);
        var client = new MultiProviderPoolClient(http);
        var opts = new TranslationOptions
        {
            AutoCascadeSiblingModelsOnSameKey = true,
            ProviderPool =
            [
                new ProviderEndpointSlot
                {
                    Provider = AiProviderKind.GoogleGeminiFree,
                    DisplayName = "Gemini Free",
                    Enabled = true,
                    BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai",
                    Model = "gemini-3.8-flash",
                    ApiKeys = ["gem_acc_1", "gem_acc_2"],
                    PacingDelayMs = 0
                }
            ]
        };

        var (payload, usage) = await client.TranslateChunkAsync(
            "SYS",
            new ChapterChunk { ChapterNumber = 5, ChunkIndex = 1, TotalChunks = 1, SourceText = "叶凡走进大厅。" },
            opts);

        Assert.Equal(0, usage.ProviderFailovers); // Không hề rơi sang nguồn rác khác!
        Assert.Contains("gemini-3.5-flash-lite", usage.LastActiveProviderSummary);
        Assert.Single(payload.Paragraphs);
        Assert.Contains(calledModels, x => x.Model == "gemini-3.8-flash" && x.Key == "gem_acc_1");
        Assert.Contains(calledModels, x => x.Model == "gemini-3.8-flash" && x.Key == "gem_acc_2");
        Assert.Contains(calledModels, x => x.Model == "gemini-3.5-flash-lite");
    }

    [Fact]
    public void ChapterSelectionParser_ParsesHashListAndRangesAccurately()
    {
        var parsed = ChapterSelectionParser.ParseChapterSpec("#4, #8, #9-#15, #50");
        Assert.Equal([4, 8, 9, 10, 11, 12, 13, 14, 15, 50], parsed.ToArray());

        var flexible = ChapterSelectionParser.ParseChapterSpec("2; #5 - #7, chương 12");
        Assert.Equal([2, 5, 6, 7, 12], flexible.ToArray());
    }

    [Fact]
    public async Task RetranslateWithTargetChaptersSpec_ReplacesOldChaptersInPlace_MaintainsContinuity_AndRemovesAllChineseAndEllipses()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LkhkRetranslateSpec_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            // Cố tình trỏ tới đường dẫn file Style DNA CHƯA TỒN TẠI để kiểm tra tự tạo & tự phân tích trên đúng 1 file duy nhất
            string dnaDir = Path.Combine(tempDir, "dna_only_one_file");
            string dnaPath = Path.Combine(dnaDir, "style_truyen.md");

            string raw4Chapters = """
                ## 第 1 章 初遇
                夏繁星走進房間。
                ## 第 2 章 契約
                他拿出一紙契約。
                ## 第 3 章 交鋒
                兩人目光交匯。
                ## 第 4 章 晨光
                次日清晨陽光灑落。
                """;

            bool isRetranslateRound = false;
            ChapterChunk? capturedRetranslatedCh2 = null;

            var stubClient = new DelegateStubClient(chunk =>
            {
                if (isRetranslateRound && chunk.ChapterNumber == 2)
                    capturedRetranslatedCh2 = chunk;

                string tagVersion = isRetranslateRound ? "BẢN DỊCH MỚI ĐÃ GHI ĐÈ" : "Bản dịch cũ";
                return new ChunkTranslationPayload
                {
                    // Cố tình gài dấu "..." và chữ Hán "夏繁星" để kiểm tra bộ khóa sạch 100% Tiếng Việt & 0 dấu "..."
                    ChapterTitleVi = $"Chương {chunk.ChapterNumber}: Tiêu đề {tagVersion}...",
                    Paragraphs =
                    [
                        $"Một lúc sau, Hạ Phồn Tinh (夏繁星) bước tới trong {tagVersion}…",
                        "Không lâu sau đó, câu chuyện tiếp diễn mượt mà."
                    ],
                    StyleNotes = chunk.ChapterNumber == 1
                        ? ["Ngôn tình tổng tài hiện đại, xưng anh - cô, nhịp đọc TTS dứt khoát và giàu cảm xúc."]
                        : [],
                    TrendingAdditions = chunk.ChapterNumber == 1
                        ? ["Ngôn tình cà khịa | Nghe thì vô lý nhưng lại rất thuyết phục."]
                        : [],
                    HighlightQuotes =
                    [
                        new HighlightQuote
                        {
                            Speaker = "Hạ Phồn Tinh",
                            QuoteVi = "Đừng dùng mỹ nam kế để thử thách giới hạn của tôi như thế chứ...",
                            Category = "Ngôn tình Trending",
                            Score = 9
                        }
                    ],
                    NewEntities =
                    [
                        // Cố tình kiểm tra trường hợp AI viết gộp vai trò vào cột tên -> phải tách sạch chỉ giữ "Hạ Phồn Tinh"!
                        new DetectedEntity { Cn = "夏繁星", Vi = "Hạ Phồn Tinh (Nữ chính, xưng tôi - anh)", Note = "" }
                    ]
                };
            });

            var pipeline = new NovelTranslationPipeline(stubClient);

            // Lượt 1: Dịch toàn bộ 4 chương (Gộp 1 chương/req để kiểm tra từng chương rõ ràng)
            var opts1 = new TranslationOptions
            {
                DnaFilePath = dnaPath,
                OutputDirectory = tempDir,
                ChapterCacheDirectory = Path.Combine(tempDir, "chapters_cache"),
                ChaptersPerRequest = 1
            };

            var res1 = await pipeline.ExecuteDetailedAsync(raw4Chapters, "bo_ngon_tinh", opts1);
            Assert.Equal(4, res1.Chapters.Count);

            // Kiểm tra thư mục DNA: CHỈ ĐƯỢC CÓ DUY NHẤT 1 FILE style_truyen.md (không sinh thêm file phụ nào khác!)
            var dnaFiles = Directory.GetFiles(dnaDir, "*", SearchOption.AllDirectories);
            Assert.Single(dnaFiles);
            string updatedDnaText = await File.ReadAllTextAsync(dnaPath, Encoding.UTF8);
            Assert.Contains("Ngôn tình tổng tài hiện đại", updatedDnaText);
            Assert.Contains("Đừng dùng mỹ nam kế để thử thách giới hạn của tôi như thế chứ.", updatedDnaText);

            // Lượt 2: Bấm "🔁 Dịch lại" với biểu thức "#2, #4" -> Phải xóa vị trí cũ của Ch.2 & Ch.4, thay bằng bản mới, giữ nguyên Ch.1 & Ch.3 và nối mạch hai đầu!
            isRetranslateRound = true;
            var optsRetranslate = new TranslationOptions
            {
                DnaFilePath = dnaPath,
                OutputDirectory = tempDir,
                ChapterCacheDirectory = Path.Combine(tempDir, "chapters_cache"),
                ChaptersPerRequest = 1,
                TargetChaptersSpec = "#2, #4",
                ForceRetranslateTargetedChapters = true
            };

            var res2 = await pipeline.ExecuteDetailedAsync(raw4Chapters, "bo_ngon_tinh", optsRetranslate);

            Assert.Equal(4, res2.Chapters.Count);
            Assert.Contains("Bản dịch cũ", res2.Chapters[0].ChapterTitleVi); // Ch.1 giữ nguyên
            Assert.Contains("BẢN DỊCH MỚI ĐÃ GHI ĐÈ", res2.Chapters[1].ChapterTitleVi); // Ch.2 đã xóa cũ & ghi đè mới đúng vị trí #2
            Assert.Contains("Bản dịch cũ", res2.Chapters[2].ChapterTitleVi); // Ch.3 giữ nguyên
            Assert.Contains("BẢN DỊCH MỚI ĐÃ GHI ĐÈ", res2.Chapters[3].ChapterTitleVi); // Ch.4 đã xóa cũ & ghi đè mới đúng vị trí #4

            // Kiểm tra Chương 2 khi dịch lại đã nhận đủ cầu nối liền mạch từ Chương 1 (trước) VÀ Chương 3 (sau)!
            Assert.NotNull(capturedRetranslatedCh2);
            Assert.Contains("Chương 1", capturedRetranslatedCh2!.PreviousTranslatedTail);
            Assert.Contains("Chương 3", capturedRetranslatedCh2!.NextChapterAnchorHead);

            // Kiểm tra bản dịch xuất ra 100% Tiếng Việt (0 chữ Hán), 0 dấu "..." / "…" và QA sạch bóng lỗi!
            Assert.True(res2.Report.IsCleanForPublish, string.Join(" | ", res2.Report.Issues.Select(i => i.Message)));
            Assert.False(NovelTextNormalizer.ContainsResidualChinese(res2.FinalNovelMarkdown));
            Assert.DoesNotContain("...", res2.FinalNovelMarkdown);
            Assert.DoesNotContain("…", res2.FinalNovelMarkdown);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request, cancellationToken));
    }

    private sealed class DelegateStubClient(Func<ChapterChunk, ChunkTranslationPayload> handler) : IAiTranslatorClient
    {
        public Task<(ChunkTranslationPayload Payload, ApiUsageStats Usage)> TranslateChunkAsync(
            string cachedSystemPrompt,
            ChapterChunk chunk,
            TranslationOptions options,
            CancellationToken cancellationToken = default)
        {
            var payload = handler(chunk);
            return Task.FromResult((payload, new ApiUsageStats { TotalRequests = 1, PromptTokens = 1000, CompletionTokens = 120 }));
        }
    }
}
