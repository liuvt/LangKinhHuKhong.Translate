using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LangKinhHuKhong.Desktop.Engine.Models;

namespace LangKinhHuKhong.Desktop.Engine.AiClient;

public sealed class MultiProviderPoolClient : IAiTranslatorClient
{
    private sealed class AccountKeyState
    {
        public required int SlotIndex { get; init; }
        public required int KeyNumber { get; init; }
        public required string RawKey { get; init; }
        public required string MaskedKey { get; init; }
        public int CompletedChunks { get; set; }
        public int ConsecutiveQuotaStrikes { get; set; }
        public DateTimeOffset CooldownUntilUtc { get; set; } = DateTimeOffset.MinValue;
        public bool IsExhaustedForSession { get; set; }
        public string LastNote { get; set; } = string.Empty;
    }

    private readonly HttpClient _httpClient;
    private readonly Action<string>? _logger;
    private readonly Action<IReadOnlyList<KeyRuntimeStatusSnapshot>>? _healthObserver;

    private readonly Dictionary<string, AccountKeyState> _keyStates = new(StringComparer.Ordinal);
    private readonly Dictionary<int, int> _roundRobinCursorPerSlot = [];
    private int _stickySlotIndex;
    private DateTimeOffset _lastCallAt = DateTimeOffset.MinValue;
    private int _effectivePacingMs;

    public MultiProviderPoolClient(
        HttpClient httpClient,
        Action<string>? logger = null,
        Action<IReadOnlyList<KeyRuntimeStatusSnapshot>>? healthObserver = null)
    {
        _httpClient = httpClient;
        _logger = logger;
        _healthObserver = healthObserver;
    }

    public async Task<(ChunkTranslationPayload Payload, ApiUsageStats Usage)> TranslateChunkAsync(
        string cachedSystemPrompt,
        ChapterChunk chunk,
        TranslationOptions options,
        CancellationToken cancellationToken = default)
    {
        var activeSlots = ResolveUsableSlots(options);
        if (activeSlots.Count == 0)
        {
            throw new InvalidOperationException(
                "Chưa có Nhà cung cấp AI nào được bật kèm API Key hợp lệ! Vui lòng dán danh sách API Key vào Tab '🌐 Hồ 5-10 Tài Khoản' hoặc bật Dry-Run.");
        }

        if (_lastCallAt != DateTimeOffset.MinValue && _effectivePacingMs > 0)
        {
            var elapsed = (DateTimeOffset.UtcNow - _lastCallAt).TotalMilliseconds;
            if (elapsed < _effectivePacingMs)
                await Task.Delay((int)(_effectivePacingMs - elapsed), cancellationToken);
        }

        if (_stickySlotIndex >= activeSlots.Count)
            _stickySlotIndex = 0;

        if (chunk.ChunkIndex == 1)
        {
            for (int i = 0; i < _stickySlotIndex; i++)
            {
                var higherSlotKeys = EnsureSlotKeyStates(i, activeSlots[i]);
                if (higherSlotKeys.Any(k => !k.IsExhaustedForSession && k.CooldownUntilUtc <= DateTimeOffset.UtcNow))
                {
                    _stickySlotIndex = i;
                    break;
                }
            }
        }

        var userPrompt = DnaPromptBuilder.BuildChunkUserPrompt(chunk, options.UseLightweightTagMode);
        var aggregatedStats = new ApiUsageStats();
        var errorsEncountered = new List<string>();

        EmitHealthSnapshot(activeSlots);

        for (int offset = 0; offset < activeSlots.Count; offset++)
        {
            int slotIdx = (_stickySlotIndex + offset) % activeSlots.Count;
            var slot = activeSlots[slotIdx];
            var accountStates = EnsureSlotKeyStates(slotIdx, slot);

            if (accountStates.All(k => k.IsExhaustedForSession))
                continue;

            if (offset > 0)
            {
                aggregatedStats.ProviderFailovers++;
                _logger?.Invoke($"[CHUYỂN NGUỒN DỰ PHÒNG] Đang chuyển sang '{slot.DisplayName}' ({slot.Model})…");
            }

            int maxSlotRounds = chunk.ChunkIndex > 1 ? 3 : 2;
            var failedModelsOnThisSlot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool forceCompactSystemPromptForSlot = slot.Provider == AiProviderKind.GroqQwenFree;

            for (int round = 0; round <= maxSlotRounds; round++)
            {
                var now = DateTimeOffset.UtcNow;
                var nonExhausted = accountStates.Where(k => !k.IsExhaustedForSession).ToList();
                if (nonExhausted.Count == 0)
                    break;

                var readyNow = nonExhausted.Where(k => k.CooldownUntilUtc <= now).ToList();
                if (readyNow.Count == 0)
                {
                    var soonest = nonExhausted.Min(k => k.CooldownUntilUtc);
                    var waitSpan = soonest - now;
                    if (waitSpan <= TimeSpan.FromSeconds(65) && round < maxSlotRounds)
                    {
                        int waitSec = Math.Max(2, (int)Math.Ceiling(waitSpan.TotalSeconds));
                        aggregatedStats.SameModelCooldownWaits++;
                        _logger?.Invoke($"  [NGHỈ NHỊP GIỮ GIỌNG] Cả {nonExhausted.Count} tài khoản '{slot.Model}' đang hồi RPM -> Chờ {waitSec}s…");
                        await Task.Delay(TimeSpan.FromSeconds(waitSec), cancellationToken);
                    }
                    else
                    {
                        break;
                    }
                }

                if (!_roundRobinCursorPerSlot.TryGetValue(slotIdx, out int cursor))
                    cursor = 0;

                bool triedAnyInRound = false;

                for (int kOffset = 0; kOffset < accountStates.Count; kOffset++)
                {
                    int keyIdx = (cursor + kOffset) % accountStates.Count;
                    var acc = accountStates[keyIdx];

                    if (acc.IsExhaustedForSession || acc.CooldownUntilUtc > DateTimeOffset.UtcNow)
                        continue;

                    triedAnyInRound = true;
                    if (kOffset > 0)
                        aggregatedStats.SameModelKeyRotations++;

                    var endpoint = $"{slot.BaseUrl.TrimEnd('/')}/chat/completions";
                    bool allowDsWebSearch = options.EnableDeepSeekWebSearch && slot.Provider == AiProviderKind.DeepSeekOfficial;
                    int safeMaxTokens = slot.Provider == AiProviderKind.GroqQwenFree
                        ? Math.Min(options.MaxOutputTokens, 4096)
                        : options.MaxOutputTokens;

                    string sysPromptToUse = forceCompactSystemPromptForSlot
                        ? DnaPromptBuilder.BuildImmutableSystemPrompt(string.Empty, options, forceCompactKernel: true)
                        : cachedSystemPrompt;

                    var requestJson = BuildOpenAiCompatibleRequestJson(
                        sysPromptToUse,
                        userPrompt,
                        slot.Model,
                        options.Temperature,
                        safeMaxTokens,
                        useJsonObjectFormat: !options.UseLightweightTagMode,
                        enableDeepSeekWebSearch: allowDsWebSearch);

                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
                        if (!string.IsNullOrWhiteSpace(acc.RawKey) && acc.RawKey != "local-no-key")
                            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", acc.RawKey);

                        if (slot.Provider == AiProviderKind.OpenRouterFree)
                        {
                            req.Headers.TryAddWithoutValidation("HTTP-Referer", "https://langkinhhukhong.studio");
                            req.Headers.TryAddWithoutValidation("X-Title", "LangKinhHuKhong Novel Studio");
                        }

                        req.Content = new StringContent(requestJson, Encoding.UTF8, "application/json");

                        using var resp = await _httpClient.SendAsync(req, cancellationToken);
                        var rawBody = await resp.Content.ReadAsStringAsync(cancellationToken);

                        if (resp.IsSuccessStatusCode)
                        {
                            var (payload, callUsage) = ParseChatCompletionResponse(rawBody);

                            acc.CompletedChunks++;
                            acc.ConsecutiveQuotaStrikes = 0;
                            acc.CooldownUntilUtc = DateTimeOffset.MinValue;
                            acc.LastNote = "Hoạt động tốt";

                            _stickySlotIndex = slotIdx;
                            _roundRobinCursorPerSlot[slotIdx] = (keyIdx + 1) % accountStates.Count;
                            _lastCallAt = DateTimeOffset.UtcNow;

                            int healthyKeyCount = Math.Max(1, accountStates.Count(k => !k.IsExhaustedForSession));
                            _effectivePacingMs = healthyKeyCount >= 3
                                ? Math.Min(400, slot.PacingDelayMs / healthyKeyCount)
                                : Math.Max(0, slot.PacingDelayMs);

                            EmitHealthSnapshot(activeSlots);

                            callUsage.SameModelKeyRotations = aggregatedStats.SameModelKeyRotations;
                            callUsage.SameModelCooldownWaits = aggregatedStats.SameModelCooldownWaits;
                            callUsage.ProviderFailovers = aggregatedStats.ProviderFailovers;
                            callUsage.LastActiveProviderSummary = $"{slot.Model} [Acc #{acc.KeyNumber}/{accountStates.Count}]";
                            return (payload, callUsage);
                        }

                        int code = (int)resp.StatusCode;
                        string shortErr = SummarizeError(rawBody);
                        errorsEncountered.Add($"{slot.DisplayName} [Acc #{acc.KeyNumber}] HTTP {code}: {shortErr}");

                        if (resp.StatusCode == HttpStatusCode.RequestEntityTooLarge ||
                            rawBody.Contains("Request too large", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!forceCompactSystemPromptForSlot)
                            {
                                forceCompactSystemPromptForSlot = true;
                                _logger?.Invoke($"  [TỰ NÉN PROMPT CHỐNG 413] {slot.DisplayName} báo Request Too Large -> Chuyển sang Hạt nhân DNA cô đọng và thử lại ngay!");
                                kOffset--;
                                continue;
                            }

                            acc.CooldownUntilUtc = DateTimeOffset.UtcNow.AddSeconds(25);
                            acc.LastNote = "413 Quá cỡ TPM (nghỉ 25s)";
                            EmitHealthSnapshot(activeSlots);
                            continue;
                        }

                        if (resp.StatusCode is HttpStatusCode.PaymentRequired or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ||
                            IsHardBalanceError(rawBody))
                        {
                            acc.IsExhaustedForSession = true;
                            acc.LastNote = $"Khóa ({code}: Hết số dư / Sai Key)";
                            _logger?.Invoke($"  [KHÓA TÀI KHOẢN #{acc.KeyNumber}] {slot.DisplayName} báo {code} -> Chuyển ngay sang tài khoản kế tiếp!");
                            EmitHealthSnapshot(activeSlots);
                            continue;
                        }

                        if ((int)resp.StatusCode >= 500)
                        {
                            acc.CooldownUntilUtc = DateTimeOffset.UtcNow.AddSeconds(12);
                            acc.LastNote = $"HTTP {code} Server đông (nghỉ 12s)";
                            _roundRobinCursorPerSlot[slotIdx] = (keyIdx + 1) % accountStates.Count;
                            EmitHealthSnapshot(activeSlots);
                            continue;
                        }

                        if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                        {
                            acc.ConsecutiveQuotaStrikes++;
                            bool looksDaily = IsExplicitDailyLimitMessage(rawBody);
                            int maxStrikesAllowed = looksDaily ? 2 : 3;

                            if (acc.ConsecutiveQuotaStrikes >= maxStrikesAllowed)
                            {
                                acc.IsExhaustedForSession = true;
                                acc.LastNote = "Đã hết sạch Quota ngày (RPD/TPD)";
                                _logger?.Invoke($"  [HẾT QUOTA NGÀY] {slot.DisplayName} Acc #{acc.KeyNumber} đã cạn hạn mức hôm nay.");
                            }
                            else
                            {
                                int coolSec = ExtractRetryAfterSeconds(resp)
                                              ?? Math.Max(15, slot.SameModelCooldownSeconds * acc.ConsecutiveQuotaStrikes);
                                acc.CooldownUntilUtc = DateTimeOffset.UtcNow.AddSeconds(coolSec);
                                acc.LastNote = $"Tạm nghỉ {coolSec}s (429 RPM lần {acc.ConsecutiveQuotaStrikes})";
                            }

                            _roundRobinCursorPerSlot[slotIdx] = (keyIdx + 1) % accountStates.Count;
                            EmitHealthSnapshot(activeSlots);
                            continue;
                        }

                        if ((resp.StatusCode == HttpStatusCode.NotFound || IsModelRetiredOrNotFoundError(rawBody)) &&
                            failedModelsOnThisSlot.Count < 3)
                        {
                            failedModelsOnThisSlot.Add(slot.Model);
                            var liveModels = await ModelCatalogDiscovery.FetchAvailableModelsAsync(_httpClient, slot, acc.RawKey, cancellationToken);
                            var unseenModels = liveModels.Where(m => !failedModelsOnThisSlot.Contains(m)).ToList();
                            var replacement = ModelCatalogDiscovery.PickBestFallbackModel(slot.Provider, unseenModels, slot.Model);

                            if (!string.IsNullOrWhiteSpace(replacement) && !failedModelsOnThisSlot.Contains(replacement))
                            {
                                _logger?.Invoke($"  [ĐÃ CẬP NHẬT MODEL] Chuyển tự động '{slot.Model}' -> '{replacement}' cho {slot.DisplayName}!");
                                slot.Model = replacement;
                                kOffset--;
                                continue;
                            }
                        }

                        acc.LastNote = $"Lỗi {code}: {shortErr}";
                        EmitHealthSnapshot(activeSlots);
                        break;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        acc.CooldownUntilUtc = DateTimeOffset.UtcNow.AddSeconds(10);
                        acc.LastNote = "Lỗi mạng (nghỉ 10s)";
                        errorsEncountered.Add($"{slot.DisplayName} [Acc #{acc.KeyNumber}]: {ex.Message}");
                        EmitHealthSnapshot(activeSlots);
                    }
                }

                if (!triedAnyInRound)
                    break;
            }
        }

        throw new InvalidOperationException(
            "Tất cả các tài khoản & Nhà cung cấp trong Pool hiện đều đã hết quota ngày hoặc gặp lỗi:\n- " +
            string.Join("\n- ", errorsEncountered.Distinct().TakeLast(6)));
    }

    public static string BuildOpenAiCompatibleRequestJson(
        string systemPrompt,
        string userPrompt,
        string model,
        double temperature,
        int maxOutputTokens,
        bool useJsonObjectFormat,
        bool enableDeepSeekWebSearch)
    {
        var root = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = systemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = userPrompt }
            },
            ["max_tokens"] = maxOutputTokens
        };

        bool isReasoner = model.Contains("reasoner", StringComparison.OrdinalIgnoreCase) ||
                          model.Contains("deepseek-r1", StringComparison.OrdinalIgnoreCase);

        if (!isReasoner)
        {
            root["temperature"] = temperature;
            if (useJsonObjectFormat)
                root["response_format"] = new JsonObject { ["type"] = "json_object" };
        }

        if (enableDeepSeekWebSearch)
            root["tools"] = new JsonArray { new JsonObject { ["type"] = "deepseek_web_search" } };

        return root.ToJsonString();
    }

    public static (ChunkTranslationPayload Payload, ApiUsageStats Usage) ParseChatCompletionResponse(string rawApiResponse)
    {
        using var doc = JsonDocument.Parse(rawApiResponse);
        var root = doc.RootElement;

        var usage = new ApiUsageStats { TotalRequests = 1 };
        if (root.TryGetProperty("usage", out var usageEl))
        {
            if (usageEl.TryGetProperty("prompt_tokens", out var pt))
                usage.PromptTokens = pt.GetInt32();
            if (usageEl.TryGetProperty("completion_tokens", out var ct))
                usage.CompletionTokens = ct.GetInt32();

            if (usageEl.TryGetProperty("prompt_cache_hit_tokens", out var hit))
            {
                usage.PromptCacheHitTokens = hit.GetInt32();
                usage.PromptCacheMissTokens = usageEl.TryGetProperty("prompt_cache_miss_tokens", out var miss)
                    ? miss.GetInt32()
                    : Math.Max(0, usage.PromptTokens - usage.PromptCacheHitTokens);
            }
            else if (usageEl.TryGetProperty("prompt_tokens_details", out var details) &&
                     details.ValueKind == JsonValueKind.Object &&
                     details.TryGetProperty("cached_tokens", out var cachedTok))
            {
                usage.PromptCacheHitTokens = cachedTok.GetInt32();
                usage.PromptCacheMissTokens = Math.Max(0, usage.PromptTokens - usage.PromptCacheHitTokens);
            }
            else
            {
                usage.PromptCacheMissTokens = usage.PromptTokens;
            }
        }

        var content = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
        return (CompactTagStreamParser.ParseModelContent(content), usage);
    }

    private static int? ExtractRetryAfterSeconds(HttpResponseMessage response)
        => response.Headers.RetryAfter?.Delta is TimeSpan delta
            ? Math.Clamp((int)Math.Ceiling(delta.TotalSeconds), 1, 90)
            : null;

    private List<AccountKeyState> EnsureSlotKeyStates(int slotIdx, ProviderEndpointSlot slot)
    {
        var keys = GetEffectiveKeys(slot);
        var list = new List<AccountKeyState>(keys.Count);
        for (int i = 0; i < keys.Count; i++)
        {
            string rawKey = keys[i];
            string stateId = $"{slotIdx}::{rawKey}";
            if (!_keyStates.TryGetValue(stateId, out var state))
            {
                state = new AccountKeyState
                {
                    SlotIndex = slotIdx,
                    KeyNumber = i + 1,
                    RawKey = rawKey,
                    MaskedKey = MaskApiKey(rawKey),
                    LastNote = "Sẵn sàng"
                };
                _keyStates[stateId] = state;
            }
            list.Add(state);
        }
        return list;
    }

    private void EmitHealthSnapshot(List<ProviderEndpointSlot> activeSlots)
    {
        if (_healthObserver is null) return;

        var now = DateTimeOffset.UtcNow;
        var list = new List<KeyRuntimeStatusSnapshot>();

        for (int sIdx = 0; sIdx < activeSlots.Count; sIdx++)
        {
            var slot = activeSlots[sIdx];
            foreach (var st in EnsureSlotKeyStates(sIdx, slot))
            {
                string label;
                string color;
                if (st.IsExhaustedForSession)
                {
                    label = "Hết quota / Khóa";
                    color = "#EF4444";
                }
                else if (st.CooldownUntilUtc > now)
                {
                    int rem = Math.Max(1, (int)Math.Ceiling((st.CooldownUntilUtc - now).TotalSeconds));
                    label = $"Nghỉ hồi RPM ({rem}s)";
                    color = "#F59E0B";
                }
                else
                {
                    label = "Sẵn sàng";
                    color = "#10B981";
                }

                list.Add(new KeyRuntimeStatusSnapshot
                {
                    ProviderName = slot.DisplayName,
                    Model = slot.Model,
                    KeyNumber = st.KeyNumber,
                    MaskedKey = st.MaskedKey,
                    StateLabel = label,
                    StateColorHex = color,
                    CompletedChunks = st.CompletedChunks,
                    LastErrorNote = st.LastNote
                });
            }
        }

        _healthObserver.Invoke(list);
    }

    public static string MaskApiKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key == "local-no-key")
            return "Local/No-Key";
        var trimmed = key.Trim();
        return trimmed.Length <= 10 ? new string('*', trimmed.Length) : $"{trimmed[..6]}...{trimmed[^4..]}";
    }

    private static List<ProviderEndpointSlot> ResolveUsableSlots(TranslationOptions options)
    {
        if (options.UseMultiProviderPool && options.ProviderPool.Count > 0)
        {
            var valid = options.ProviderPool
                .Where(s => s.Enabled && !string.IsNullOrWhiteSpace(s.BaseUrl) && !string.IsNullOrWhiteSpace(s.Model))
                .Where(s => s.Provider == AiProviderKind.CustomColabOrLocal || GetEffectiveKeys(s).Count > 0)
                .ToList();
            if (valid.Count > 0) return valid;
        }

        if (!string.IsNullOrWhiteSpace(options.ApiKey))
        {
            return
            [
                new ProviderEndpointSlot
                {
                    Provider = AiProviderKind.DeepSeekOfficial,
                    DisplayName = options.Model,
                    Enabled = true,
                    BaseUrl = options.BaseUrl,
                    Model = options.Model,
                    ApiKeys = SplitKeys(options.ApiKey),
                    SameModelCooldownSeconds = 8,
                    PacingDelayMs = options.MinDelayBetweenRequestsMs
                }
            ];
        }

        return [];
    }

    public static List<string> SplitKeys(string? rawKeys)
        => string.IsNullOrWhiteSpace(rawKeys)
            ? []
            : rawKeys.Split(['\r', '\n', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Distinct(StringComparer.Ordinal)
                .ToList();

    private static List<string> GetEffectiveKeys(ProviderEndpointSlot slot)
    {
        var keys = slot.ApiKeys.SelectMany(SplitKeys).Distinct(StringComparer.Ordinal).ToList();
        if (keys.Count == 0 && slot.Provider == AiProviderKind.CustomColabOrLocal)
            keys.Add("local-no-key");
        return keys;
    }

    private static bool IsModelRetiredOrNotFoundError(string rawBody)
        => !string.IsNullOrWhiteSpace(rawBody) && (
            rawBody.Contains("model_not_found", StringComparison.OrdinalIgnoreCase) ||
            rawBody.Contains("no longer available", StringComparison.OrdinalIgnoreCase) ||
            rawBody.Contains("unavailable for free", StringComparison.OrdinalIgnoreCase) ||
            rawBody.Contains("does not exist", StringComparison.OrdinalIgnoreCase));

    private static bool IsHardBalanceError(string rawBody)
        => !string.IsNullOrWhiteSpace(rawBody) && (
            rawBody.Contains("insufficient_balance", StringComparison.OrdinalIgnoreCase) ||
            rawBody.Contains("Insufficient Balance", StringComparison.OrdinalIgnoreCase) ||
            rawBody.Contains("billing_hard_limit", StringComparison.OrdinalIgnoreCase) ||
            rawBody.Contains("API key not valid", StringComparison.OrdinalIgnoreCase) ||
            rawBody.Contains("Invalid API Key", StringComparison.OrdinalIgnoreCase));

    private static bool IsExplicitDailyLimitMessage(string rawBody)
        => !string.IsNullOrWhiteSpace(rawBody) && (
            rawBody.Contains("requests per day", StringComparison.OrdinalIgnoreCase) ||
            rawBody.Contains("tokens per day", StringComparison.OrdinalIgnoreCase) ||
            rawBody.Contains("free-models-per-day", StringComparison.OrdinalIgnoreCase) ||
            rawBody.Contains("PerDay", StringComparison.OrdinalIgnoreCase));

    private static string SummarizeError(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody)) return "Không có phản hồi chi tiết";
        var singleLine = rawBody.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= 160 ? singleLine : singleLine[..160] + "…";
    }
}

public sealed class DryRunMockClient : IAiTranslatorClient
{
    private int _callCount;

    public async Task<(ChunkTranslationPayload Payload, ApiUsageStats Usage)> TranslateChunkAsync(
        string cachedSystemPrompt,
        ChapterChunk chunk,
        TranslationOptions options,
        CancellationToken cancellationToken = default)
    {
        await Task.Delay(200, cancellationToken);
        int callIdx = Interlocked.Increment(ref _callCount);
        int chNum = chunk.ChapterNumber ?? (1911 + callIdx);

        var payload = new ChunkTranslationPayload
        {
            ChapterTitleVi = chunk.ChunkIndex == 1
                ? $"Chương {chNum}: Độc sĩ mở miệng, cả triều đều kinh hãi trước sứ đoàn Đại Yên và Ca Diệp"
                : string.Empty,
            Paragraphs =
            [
                "Hoàng cung Đại Càn, bầu không khí trong ngự thư phòng trầm mặc đến nghẹt thở.",
                "“Báo!” Một lính truyền lệnh vội vã lao tới trước điện, hai tay dâng mật thư lên cao: “Bệ hạ, sứ đoàn Đại Yên đã tiến vào kinh thành, Ca Diệp đại sư cùng Xích Phá Thiên đang đồng hành!”",
                "Ánh mắt Võ Chiếu khẽ lạnh đi, đặt bức mật thư xuống án thư rồi quay sang nhìn Cao Dương vẫn đứng ung dung bên cạnh: “Cao khanh, Đại Yên phen này đến chẳng có ý lành, ngươi nhìn nhận thế nào?”",
                "Sắc mặt Thôi Tinh Hà khẽ biến đổi, nhất thời im lặng không nói nên lời.",
                "Giữa sự im lặng căng như dây đàn ấy, Cao Dương chỉ khẽ mỉm cười, thong thả chắp tay đáp: “Bệ hạ cứ yên tâm. Bọn họ không tìm đường chết thì củng đang trên đường tìm đường chết. Ván cược mười tỷ lượng cỏn con ấy, thần thay Đại Càn nhận rồi.”",
                "Xích Phá Thiên thoáng ngẩn người, càng nghĩ càng chẳng hiểu đối phương lấy đâu ra sự tự tin nhường ấy. Ngay bên cạnh, Ca Diệp vừa chắp hai tay định mở lời biện kinh thì chợt giật mình nhận ra cả đoàn sứ giả đã bước thẳng vào thế cục liên hoàn mà Cao Dương giăng sẵn từ lúc nào."
            ],
            PlotSummary = "Sứ đoàn Đại Yến do Già Diệp và Thức Phá Thiên dẫn đầu vào kinh thành ép cược mười tỷ lượng; Cao Dương bình thản nhận lời, cuốn đối phương vào bẫy liên hoàn.",
            HighlightQuotes =
            [
                new HighlightQuote
                {
                    Speaker = "Cao Dương",
                    QuoteVi = "Bọn họ không tìm đường chết thì củng đang trên đường tìm đường chết. Ván cược mười tỷ lượng cỏn con ấy, thần thay Đại Càn nhận rồi.",
                    SourceCn = "他們若不是在找死，就是在找死的路上。區區一百億兩的賭局，臣替大乾接了。",
                    Category = "Bá khí / Trào phúng",
                    Score = 10
                }
            ],
            NewEntities =
            [
                new DetectedEntity { Cn = "高陽", Vi = "Cao Dương", Note = "Độc sĩ Đại Càn, xưng thần với Võ Chiếu" },
                new DetectedEntity { Cn = "武曌", Vi = "Võ Chiếu", Note = "Nữ đế Đại Càn, xưng trẫm" },
                new DetectedEntity { Cn = "迦葉", Vi = "Già Diệp", Note = "Cao tăng sứ đoàn Đại Yến" },
                new DetectedEntity { Cn = "尺破天", Vi = "Thức Phá Thiên", Note = "Cao thủ đi cùng sứ đoàn Đại Yến" }
            ]
        };

        int sysTokens = Math.Max(1200, cachedSystemPrompt.Length / 3);
        var usage = new ApiUsageStats
        {
            TotalRequests = 1,
            PromptTokens = sysTokens + 340,
            CompletionTokens = 480,
            PromptCacheHitTokens = callIdx == 1 ? 0 : sysTokens,
            PromptCacheMissTokens = callIdx == 1 ? sysTokens + 340 : 340,
            LastActiveProviderSummary = "Dry-Run Mock"
        };

        return (payload, usage);
    }
}
