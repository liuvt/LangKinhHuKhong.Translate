using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using LangKinhHuKhong.Desktop.Engine.Models;

namespace LangKinhHuKhong.Desktop.Engine.Memory;

public sealed class CharacterRegistryItem
{
    public string SourceCn { get; set; } = string.Empty;
    public string LockedVi { get; set; } = string.Empty;
    public int BaseImportedCount { get; set; }
    public Dictionary<string, int> ChapterMentionMap { get; set; } = [];
    public string FirstSeenChapter { get; set; } = string.Empty;
    public string LastSeenChapter { get; set; } = string.Empty;
    public string RoleAndPronounNote { get; set; } = string.Empty;
    public List<string> AuthorTypoVariantsCn { get; set; } = [];
    public string AuthorTypoWarningNote { get; set; } = string.Empty;
    public bool IsSuspectAuthorTypo { get; set; }

    public int TotalMentions => BaseImportedCount + ChapterMentionMap.Values.Sum();
}

public sealed partial class CharacterRegistryStore
{
    private readonly string _markdownPath;
    private readonly string _stateJsonPath;
    private readonly Dictionary<string, CharacterRegistryItem> _items = new(StringComparer.Ordinal);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [GeneratedRegex(@"^[-*•]?\s*(?<cn>[\u4E00-\u9FFF]{1,10})\s*(?:->|=>|→|=|:|：)\s*(?<vi>[^|\(\r\n]+)(?:[|\(](?<note>[^)\r\n]+)\)?)?$")]
    private static partial Regex BulletCharacterLineRegex();

    public CharacterRegistryStore(string markdownFilePath)
    {
        _markdownPath = markdownFilePath;
        _stateJsonPath = markdownFilePath + ".state.json";
        Load();
    }

    public string FilePath => _markdownPath;

    public IReadOnlyList<CharacterRegistryItem> GetRankedCharacters()
        => _items.Values
            .OrderByDescending(x => x.TotalMentions)
            .ThenBy(x => x.IsSuspectAuthorTypo)
            .ThenBy(x => x.LockedVi, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void Load()
    {
        if (File.Exists(_stateJsonPath))
        {
            try
            {
                var rawState = File.ReadAllText(_stateJsonPath, Encoding.UTF8);
                var stateItems = JsonSerializer.Deserialize<List<CharacterRegistryItem>>(rawState, JsonOpts);
                if (stateItems is not null)
                {
                    foreach (var it in stateItems.Where(x => !string.IsNullOrWhiteSpace(x.SourceCn)))
                    {
                        if (TrySanitizeCharacterName(it.LockedVi, it.RoleAndPronounNote, out var cleanVi, out var mergedNote))
                        {
                            it.LockedVi = cleanVi;
                            it.RoleAndPronounNote = mergedNote;
                            _items[it.SourceCn.Trim()] = it;
                        }
                    }
                }
            }
            catch
            {
                // Đọc từ Markdown nếu lỗi
            }
        }

        if (File.Exists(_markdownPath))
        {
            ParseAndMergeMarkdownFile(File.ReadAllText(_markdownPath, Encoding.UTF8));
        }
    }

    public static bool TrySanitizeCharacterName(string? rawVi, string? rawNote, out string cleanVi, out string mergedNote)
    {
        cleanVi = string.Empty;
        mergedNote = rawNote?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawVi))
            return false;

        string candidate = rawVi.Trim().Trim('*', '`', '“', '”', '"');
        string extractedExtra = string.Empty;

        int parenIdx = candidate.IndexOf('(');
        if (parenIdx > 0)
        {
            extractedExtra = candidate[parenIdx..].Trim('(', ')', ' ');
            candidate = candidate[..parenIdx].Trim();
        }

        foreach (var sep in new[] { " - ", " – ", " — ", ": ", "：", ", " })
        {
            int idx = candidate.IndexOf(sep, StringComparison.Ordinal);
            if (idx > 0)
            {
                string tail = candidate[(idx + sep.Length)..].Trim();
                extractedExtra = string.IsNullOrWhiteSpace(extractedExtra) ? tail : $"{tail}; {extractedExtra}";
                candidate = candidate[..idx].Trim();
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(candidate) ||
            candidate.Length > 30 ||
            candidate.Contains('"') ||
            candidate.Contains('“') ||
            candidate.Contains("xưng ", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("Nữ chính", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("Nam chính", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("Nhân vật", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("Vai ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        cleanVi = candidate;
        if (!string.IsNullOrWhiteSpace(extractedExtra))
        {
            mergedNote = string.IsNullOrWhiteSpace(mergedNote)
                ? extractedExtra
                : (mergedNote.Contains(extractedExtra, StringComparison.OrdinalIgnoreCase) ? mergedNote : $"{extractedExtra} • {mergedNote}");
        }
        return true;
    }

    private void ParseAndMergeMarkdownFile(string mdContent)
    {
        var lines = mdContent.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith('>'))
                continue;

            if (line.StartsWith('|') && line.EndsWith('|'))
            {
                var cells = line.Trim('|').Split('|', StringSplitOptions.TrimEntries);
                if (cells.Length < 2) continue;

                string cn = cells[0].Trim('*', ' ', '`');
                string vi = cells[1].Trim('*', ' ', '`');

                if (string.IsNullOrEmpty(cn) || cn.Contains("---") ||
                    cn.Contains("Tiếng Trung", StringComparison.OrdinalIgnoreCase) ||
                    cn.Contains("Gốc", StringComparison.OrdinalIgnoreCase))
                    continue;

                var variants = new List<string>();
                int parenIdx = cn.IndexOf('(');
                if (parenIdx > 0)
                {
                    string extra = cn[parenIdx..];
                    foreach (Match m in Regex.Matches(extra, @"[\u4E00-\u9FFF]{2,8}"))
                        variants.Add(m.Value);
                    cn = cn[..parenIdx].Trim();
                }

                int parsedMentions = 0;
                if (cells.Length >= 3)
                {
                    var digits = Regex.Replace(cells[2], @"[^\d]", "");
                    int.TryParse(digits, out parsedMentions);
                }

                string roleNote = cells.Length >= 5 ? cells[4] : (cells.Length == 4 ? cells[3] : string.Empty);
                string typoWarn = cells.Length >= 6 ? cells[5] : string.Empty;
                if (typoWarn is "—" or "-") typoWarn = string.Empty;
                if (roleNote is "—" or "-") roleNote = string.Empty;

                UpsertFromMarkdown(cn, vi, parsedMentions, roleNote, variants, typoWarn);
                continue;
            }

            var bulletMatch = BulletCharacterLineRegex().Match(line);
            if (bulletMatch.Success)
            {
                string cn = bulletMatch.Groups["cn"].Value.Trim();
                string vi = bulletMatch.Groups["vi"].Value.Trim();
                string note = bulletMatch.Groups["note"].Success ? bulletMatch.Groups["note"].Value.Trim() : string.Empty;
                UpsertFromMarkdown(cn, vi, 0, note, [], string.Empty);
            }
        }
    }

    private void UpsertFromMarkdown(string cn, string vi, int mdMentions, string roleNote, List<string> variants, string typoWarn)
    {
        if (string.IsNullOrWhiteSpace(cn) || !TrySanitizeCharacterName(vi, roleNote, out var cleanVi, out var cleanRoleNote))
            return;
        vi = cleanVi;
        roleNote = cleanRoleNote;

        if (!_items.TryGetValue(cn, out var existing))
        {
            _items[cn] = new CharacterRegistryItem
            {
                SourceCn = cn,
                LockedVi = vi,
                BaseImportedCount = mdMentions,
                RoleAndPronounNote = roleNote,
                AuthorTypoVariantsCn = variants,
                AuthorTypoWarningNote = typoWarn,
                IsSuspectAuthorTypo = typoWarn.Contains("⚠️") || typoWarn.Contains("nhầm", StringComparison.OrdinalIgnoreCase)
            };
        }
        else
        {
            existing.LockedVi = vi;
            if (!string.IsNullOrWhiteSpace(roleNote))
                existing.RoleAndPronounNote = roleNote;
            if (!string.IsNullOrWhiteSpace(typoWarn))
            {
                existing.AuthorTypoWarningNote = typoWarn;
                existing.IsSuspectAuthorTypo = typoWarn.Contains("⚠️") || typoWarn.Contains("nhầm", StringComparison.OrdinalIgnoreCase);
            }
            foreach (var v in variants.Where(v => !existing.AuthorTypoVariantsCn.Contains(v)))
                existing.AuthorTypoVariantsCn.Add(v);

            if (existing.ChapterMentionMap.Count == 0 && mdMentions > existing.BaseImportedCount)
                existing.BaseImportedCount = mdMentions;
        }
    }

    public (int NewNamesAdded, int TypoAlertsDetected) UpdateAfterChapter(
        SourceChapter sourceChapter,
        IEnumerable<DetectedEntity> newEntities,
        IEnumerable<AuthorTypoAlert> aiTypoAlerts)
    {
        string chapterKey = sourceChapter.ChapterNumber.HasValue
            ? $"Ch.{sourceChapter.ChapterNumber.Value}"
            : sourceChapter.ContentHash[..Math.Min(10, sourceChapter.ContentHash.Length)];

        int newNames = 0;
        int typoAlerts = 0;

        foreach (var typo in aiTypoAlerts)
        {
            string typoCn = typo.TypoCn?.Trim() ?? string.Empty;
            string canonCn = typo.CanonicalCn?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(typoCn) || string.IsNullOrEmpty(canonCn) || typoCn == canonCn)
                continue;

            if (!_items.TryGetValue(canonCn, out var canonItem))
            {
                if (string.IsNullOrWhiteSpace(typo.CanonicalVi))
                    continue;
                canonItem = new CharacterRegistryItem
                {
                    SourceCn = canonCn,
                    LockedVi = typo.CanonicalVi.Trim(),
                    FirstSeenChapter = chapterKey,
                    LastSeenChapter = chapterKey
                };
                _items[canonCn] = canonItem;
                newNames++;
            }

            if (!canonItem.AuthorTypoVariantsCn.Contains(typoCn))
            {
                canonItem.AuthorTypoVariantsCn.Add(typoCn);
                string reason = string.IsNullOrWhiteSpace(typo.Reason) ? "Tác giả viết nhầm chữ đồng âm/gần nét" : typo.Reason.Trim();
                canonItem.AuthorTypoWarningNote = $"⚠️ Tác giả từng gõ nhầm thành '{typoCn}' ở {chapterKey} ({reason}) -> Khóa cứng dịch là '{canonItem.LockedVi}'";
                typoAlerts++;
            }

            _items.Remove(typoCn);
        }

        var knownTypoVariants = _items.Values
            .SelectMany(i => i.AuthorTypoVariantsCn.Select(v => (Variant: v, Canon: i)))
            .ToDictionary(x => x.Variant, x => x.Canon, StringComparer.Ordinal);

        foreach (var ent in newEntities)
        {
            string cn = ent.Cn?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(cn) || !TrySanitizeCharacterName(ent.Vi, ent.Note, out var vi, out var sanitizedNote))
                continue;

            if (knownTypoVariants.ContainsKey(cn))
                continue;

            if (_items.TryGetValue(cn, out var existing))
            {
                if (!string.IsNullOrWhiteSpace(sanitizedNote) && string.IsNullOrWhiteSpace(existing.RoleAndPronounNote))
                    existing.RoleAndPronounNote = sanitizedNote;
                existing.LastSeenChapter = chapterKey;
                continue;
            }

            var suspectedCanon = FindSuspectedAuthorTypoTarget(cn, vi);
            var newItem = new CharacterRegistryItem
            {
                SourceCn = cn,
                LockedVi = vi,
                FirstSeenChapter = chapterKey,
                LastSeenChapter = chapterKey,
                RoleAndPronounNote = sanitizedNote
            };

            if (suspectedCanon is not null)
            {
                if (string.Equals(vi, suspectedCanon.LockedVi, StringComparison.OrdinalIgnoreCase))
                {
                    if (!suspectedCanon.AuthorTypoVariantsCn.Contains(cn))
                        suspectedCanon.AuthorTypoVariantsCn.Add(cn);

                    suspectedCanon.AuthorTypoWarningNote =
                        $"⚠️ Tác giả viết nhầm chữ đồng âm '{cn}' ở {chapterKey} (gốc chuẩn: '{suspectedCanon.SourceCn}', đã gọi {suspectedCanon.TotalMentions} lần) -> Giữ nguyên '{suspectedCanon.LockedVi}'";
                    knownTypoVariants[cn] = suspectedCanon;
                    typoAlerts++;
                    continue;
                }

                newItem.IsSuspectAuthorTypo = true;
                newItem.AuthorTypoWarningNote =
                    $"⚠️ NGHI TÁC GIẢ VIẾT NHẦM từ '{suspectedCanon.SourceCn} → {suspectedCanon.LockedVi}' (đã gọi {suspectedCanon.TotalMentions} lần)! Kiểm tra ngữ cảnh tránh lầm 2 người.";
                typoAlerts++;
            }

            _items[cn] = newItem;
            newNames++;
        }

        string bodyCn = sourceChapter.CleanedBody;
        foreach (var item in _items.Values)
        {
            int mentionsInThisChapter = CountSubstringOccurrences(bodyCn, item.SourceCn);
            foreach (var typoVar in item.AuthorTypoVariantsCn)
            {
                mentionsInThisChapter += CountSubstringOccurrences(bodyCn, typoVar);
            }

            if (mentionsInThisChapter > 0)
            {
                item.ChapterMentionMap[chapterKey] = mentionsInThisChapter;
                if (string.IsNullOrWhiteSpace(item.FirstSeenChapter))
                    item.FirstSeenChapter = chapterKey;
                item.LastSeenChapter = chapterKey;
            }
            else
            {
                item.ChapterMentionMap.Remove(chapterKey);
            }
        }

        Save();
        return (newNames, typoAlerts);
    }

    public void AddOrUpdateManualCharacter(string cn, string vi, string roleAndPronounNote)
    {
        if (string.IsNullOrWhiteSpace(cn) || string.IsNullOrWhiteSpace(vi))
            return;

        cn = cn.Trim();
        vi = vi.Trim();
        if (!_items.TryGetValue(cn, out var existing))
        {
            _items[cn] = new CharacterRegistryItem
            {
                SourceCn = cn,
                LockedVi = vi,
                BaseImportedCount = 1,
                FirstSeenChapter = "Khóa tay",
                LastSeenChapter = "Khóa tay",
                RoleAndPronounNote = roleAndPronounNote?.Trim() ?? string.Empty
            };
        }
        else
        {
            existing.LockedVi = vi;
            if (!string.IsNullOrWhiteSpace(roleAndPronounNote))
                existing.RoleAndPronounNote = roleAndPronounNote.Trim();
        }

        Save();
    }

    public void Clear()
    {
        _items.Clear();
        if (File.Exists(_markdownPath)) File.Delete(_markdownPath);
        if (File.Exists(_stateJsonPath)) File.Delete(_stateJsonPath);
    }

    public string BuildCharacterPromptBlock(string currentSourceCnText, int maxCoreCastCount = 30)
    {
        if (_items.Count == 0)
            return string.Empty;

        var ranked = GetRankedCharacters();

        var directlyPresent = ranked
            .Where(c => currentSourceCnText.Contains(c.SourceCn, StringComparison.Ordinal) ||
                        c.AuthorTypoVariantsCn.Any(v => currentSourceCnText.Contains(v, StringComparison.Ordinal)))
            .ToList();

        var coreCast = ranked
            .Except(directlyPresent)
            .Where(c => !c.IsSuspectAuthorTypo)
            .Take(maxCoreCastCount);

        var selected = directlyPresent.Concat(coreCast).Take(65).ToList();
        if (selected.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        foreach (var c in selected)
        {
            sb.Append($"- {c.SourceCn} => {c.LockedVi} [Đã gọi: {c.TotalMentions} lần]");
            if (c.AuthorTypoVariantsCn.Count > 0)
                sb.Append($" [TÁC GIẢ TỪNG VIẾT NHẦM THÀNH: {string.Join(", ", c.AuthorTypoVariantsCn)} -> VẪN DỊCH LÀ '{c.LockedVi}']");
            if (!string.IsNullOrWhiteSpace(c.RoleAndPronounNote))
                sb.Append($" ({c.RoleAndPronounNote})");
            if (c.IsSuspectAuthorTypo && !string.IsNullOrWhiteSpace(c.AuthorTypoWarningNote))
                sb.Append($" [{c.AuthorTypoWarningNote}]");
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    private CharacterRegistryItem? FindSuspectedAuthorTypoTarget(string candidateCn, string candidateVi)
    {
        if (candidateCn.Length < 2)
            return null;

        var established = _items.Values
            .Where(x => !x.IsSuspectAuthorTypo && (x.TotalMentions >= 3 || x.FirstSeenChapter == "Khóa tay"))
            .OrderByDescending(x => x.TotalMentions)
            .ToList();

        foreach (var canon in established)
        {
            if (canon.SourceCn.Length == candidateCn.Length &&
                string.Equals(canon.LockedVi, candidateVi, StringComparison.OrdinalIgnoreCase))
            {
                return canon;
            }

            if (canon.SourceCn.Length >= 3 &&
                canon.SourceCn.Length == candidateCn.Length &&
                canon.SourceCn[0] == candidateCn[0] &&
                CountDifferentChars(canon.SourceCn, candidateCn) == 1)
            {
                return canon;
            }
        }

        return null;
    }

    private static int CountDifferentChars(string a, string b)
    {
        int diff = 0;
        for (int i = 0; i < a.Length; i++)
            if (a[i] != b[i]) diff++;
        return diff;
    }

    private static int CountSubstringOccurrences(string text, string pattern)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(pattern))
            return 0;

        int count = 0;
        int idx = 0;
        while ((idx = text.IndexOf(pattern, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += pattern.Length;
        }
        return count;
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(_markdownPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var ranked = GetRankedCharacters();

        var sb = new StringBuilder();
        sb.AppendLine("# SỔ ĐĂNG BỘ TÊN NHÂN VẬT & TẦN SUẤT GỌI (TỰ ĐỘNG CẬP NHẬT)");
        sb.AppendLine();
        sb.AppendLine($"> **Tổng số tên đã ghi nhận:** `{ranked.Count}` | **Cập nhật lần cuối:** `{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}`");
        sb.AppendLine("> *Bạn có thể sửa trực tiếp cột **Tiếng Việt** hoặc **Vai trò & Xưng hô** trong bảng này; App sẽ tự động đọc lại và khóa cứng ở các chương tiếp theo.*");
        sb.AppendLine();
        sb.AppendLine("| Tiếng Trung (Gốc) | Tiếng Việt (Chuẩn) | Số lần gọi | Chương xuất hiện | Vai trò & Cặp xưng hô | Đánh dấu Tác giả viết nhầm |");
        sb.AppendLine("|---|---|---:|---|---|---|");

        foreach (var item in ranked)
        {
            string cnCell = item.AuthorTypoVariantsCn.Count > 0
                ? $"{EscapeMdCell(item.SourceCn)} (nhầm: {EscapeMdCell(string.Join(", ", item.AuthorTypoVariantsCn))})"
                : EscapeMdCell(item.SourceCn);

            string chSpan = string.IsNullOrWhiteSpace(item.FirstSeenChapter)
                ? "—"
                : item.FirstSeenChapter == item.LastSeenChapter || string.IsNullOrWhiteSpace(item.LastSeenChapter)
                    ? item.FirstSeenChapter
                    : $"{item.FirstSeenChapter} → {item.LastSeenChapter}";

            string roleCell = string.IsNullOrWhiteSpace(item.RoleAndPronounNote) ? "—" : EscapeMdCell(item.RoleAndPronounNote);
            string typoCell = string.IsNullOrWhiteSpace(item.AuthorTypoWarningNote) ? "—" : EscapeMdCell(item.AuthorTypoWarningNote);

            sb.AppendLine($"| {cnCell} | **{EscapeMdCell(item.LockedVi)}** | {item.TotalMentions} | {EscapeMdCell(chSpan)} | {roleCell} | {typoCell} |");
        }

        File.WriteAllText(_markdownPath, sb.ToString(), Encoding.UTF8);
        File.WriteAllText(_stateJsonPath, JsonSerializer.Serialize(ranked, JsonOpts), Encoding.UTF8);
    }

    private static string EscapeMdCell(string text)
        => text.Replace("|", "/").Replace("\r", " ").Replace("\n", " ").Trim();
}
