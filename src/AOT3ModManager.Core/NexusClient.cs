using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace AOT3ModManager.Core;

public sealed record NexusFile(string Name, string Version, string Category, long Date);

public sealed record NexusModInfo(int ModId, string Name, string? Summary, string? Author, string? Version, IReadOnlyList<NexusFile> Files)
{
    /// <summary>Other AOT3 mods listed under Requirements on the mod's page.</summary>
    public IReadOnlyList<Requirement> Requires { get; init; } = [];
}

/// <summary>
/// Reads mod names, authors, summaries and file versions from Nexus Mods' public GraphQL API
/// (api.nexusmods.com/v2/graphql). No account or API key is needed for this, and only mod ids are sent.
/// </summary>
public static class NexusClient
{
    public const string GameDomain = "attackontitan3";
    /// <summary>Nexus' numeric id for Attack on Titan 3 (seen in its image URLs: staticdelivery.nexusmods.com/mods/11367/...).</summary>
    public const int GameId = 11367;
    private const string Endpoint = "https://api.nexusmods.com/v2/graphql";

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var version = typeof(NexusClient).Assembly.GetName().Version?.ToString(3) ?? "0";
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AOT3ModManager", version));
        return http;
    }

    /// <summary>One request for all ids. Mods Nexus does not know are left out of the result.</summary>
    public static async Task<Dictionary<int, NexusModInfo>> FetchAsync(IReadOnlyCollection<int> modIds, CancellationToken ct = default)
    {
        if (modIds.Count == 0) return [];
        var body = JsonSerializer.Serialize(new { query = BuildQuery(modIds) });
        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await Http.PostAsync(Endpoint, content, ct);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct));
    }

    internal static string BuildQuery(IEnumerable<int> modIds)
    {
        var ids = modIds.Distinct().ToList();
        var sb = new StringBuilder("query { info: legacyModsByDomain(ids: [");
        sb.Append(string.Join(", ", ids.Select(id => $"{{gameDomain: \"{GameDomain}\", modId: {id}}}")));
        sb.Append("]) { nodes { modId name summary author version modRequirements { nexusRequirements { nodes { modId modName gameId } } } } }");
        foreach (var id in ids)
            sb.Append($" f{id}: modFiles(modId: {id}, gameId: {GameId}) {{ name version category date }}");
        sb.Append(" }");
        return sb.ToString();
    }

    public static Dictionary<int, NexusModInfo> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = new Dictionary<int, NexusModInfo>();
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return result;
        if (!data.TryGetProperty("info", out var info) || !info.TryGetProperty("nodes", out var nodes)) return result;

        foreach (var node in nodes.EnumerateArray())
        {
            var id = node.GetProperty("modId").GetInt32();
            var files = new List<NexusFile>();
            if (data.TryGetProperty($"f{id}", out var fileList) && fileList.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in fileList.EnumerateArray())
                    files.Add(new NexusFile(Str(f, "name") ?? "", Str(f, "version") ?? "", Str(f, "category") ?? "",
                        f.TryGetProperty("date", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : 0));
            }
            var requires = new List<Requirement>();
            if (node.TryGetProperty("modRequirements", out var reqs) && reqs.ValueKind == JsonValueKind.Object &&
                reqs.TryGetProperty("nexusRequirements", out var nexusReqs) && nexusReqs.TryGetProperty("nodes", out var reqNodes))
            {
                foreach (var r in reqNodes.EnumerateArray())
                {
                    // ids come as strings; only requirements of this game can be ticked here
                    if (!int.TryParse(Str(r, "modId"), out var reqId) || Str(r, "gameId") is { } g && g != GameId.ToString()) continue;
                    requires.Add(new Requirement { NexusId = reqId, Name = Str(r, "modName") ?? $"Nexus mod {reqId}" });
                }
            }
            result[id] = new NexusModInfo(id, Str(node, "name") ?? $"Mod {id}", Str(node, "summary"), Str(node, "author"), Str(node, "version"), files)
            {
                Requires = requires,
            };
        }
        return result;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// Copies what Nexus says into mod.json: name, author and summary (unless the user edited them),
    /// and whether a newer version of the same download exists. Returns true if anything changed.
    /// </summary>
    public static bool ApplyTo(Mod mod, NexusModInfo info, DateTime nowUtc)
    {
        var meta = mod.Meta;
        var before = (meta.Name, meta.Author, meta.Description, meta.NexusUpdate);

        if (!meta.UserEdited)
        {
            meta.Name = info.Name;
            meta.Author = info.Author ?? meta.Author;
            meta.Description = string.IsNullOrWhiteSpace(info.Summary) ? meta.Description : info.Summary;
        }
        meta.NexusUpdate = FindUpdate(meta, info);
        meta.Requires = info.Requires.ToList();
        meta.NexusCheckedUtc = nowUtc;
        return before != (meta.Name, meta.Author, meta.Description, meta.NexusUpdate);
    }

    /// <summary>
    /// The newest current version of the file this mod was installed from, if it differs from the installed one.
    /// Matched by the file's title on Nexus (from the download name), so a mod page version that differs from
    /// its file versions (page v3, file "Mod" v1) does not cause a false update.
    /// </summary>
    internal static string? FindUpdate(ModMeta meta, NexusModInfo info)
    {
        if (meta.Source == null || meta.Version == null) return null;
        var (title, _, _) = ModRepository.SplitDownloadName(meta.Source);
        var latest = info.Files
            .Where(f => f.Name.Equals(title, StringComparison.OrdinalIgnoreCase) && !IsRetired(f.Category))
            .MaxBy(f => f.Date);
        if (latest == null || SameVersion(latest.Version, meta.Version)) return null;
        return latest.Version;
    }

    private static bool IsRetired(string category) =>
        category.Equals("OLD_VERSION", StringComparison.OrdinalIgnoreCase) ||
        category.Equals("ARCHIVED", StringComparison.OrdinalIgnoreCase) ||
        category.Equals("REMOVED", StringComparison.OrdinalIgnoreCase) ||
        category.Equals("DELETED", StringComparison.OrdinalIgnoreCase);

    private static bool SameVersion(string a, string b) =>
        string.Equals(a.Trim().TrimStart('v', 'V'), b.Trim().TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase);
}
