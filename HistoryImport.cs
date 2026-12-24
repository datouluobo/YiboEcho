using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace YiboEcho;

internal sealed record HistoryEntry(string Id, string ServiceKey, string Title, string? Url, string Text,
    DateTimeOffset? Updated, string Notes = "", string? CustomTitle = null)
{
    internal string DisplayTitle => CustomTitle ?? Title;

    internal static HistoryEntry ForThread(Service service, string url, string title, string text, DateTimeOffset? updated) =>
        new($"{service.Key}:{new Uri(url).Segments[^1].TrimEnd('/')}", service.Key, title, url, text, updated);
}

internal static partial class HistoryImport
{
    internal static List<HistoryEntry> Read(string path)
    {
        var found = new List<HistoryEntry>();
        using var file = File.OpenRead(path);
        if (string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = new ZipArchive(file);
            foreach (var entry in zip.Entries.Where(e => IsExportName(e.Name)))
            {
                using var content = entry.Open();
                found.AddRange(ReadJson(content));
            }
        }
        else
        {
            found.AddRange(ReadJson(file));
        }

        return found.Count > 0
            ? found
            : throw new InvalidDataException("未找到可导入的记录。请选择 ChatGPT 导出 ZIP / conversations JSON，或 Gemini Takeout 的 MyActivity.json / ZIP。Gemini 请在导出前把活动格式选成 JSON。");
    }

    private static bool IsExportName(string name) =>
        Regex.IsMatch(name, @"^((?:chatgpt[-_])?conversations(?:[-_]?\d+)?|My\s*Activity)\.json$", RegexOptions.IgnoreCase);

    private static IEnumerable<HistoryEntry> ReadJson(Stream stream)
    {
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 128 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Array)
            root = Get(root, "conversations");
        if (root.ValueKind != JsonValueKind.Array)
            return [];

        var entries = root.EnumerateArray().ToArray();
        return entries.Where(item => Get(item, "mapping").ValueKind == JsonValueKind.Object)
            .Select(ReadChatGpt).OfType<HistoryEntry>().Concat(ReadGemini(entries)).ToArray();
    }

    private static HistoryEntry? ReadChatGpt(JsonElement chat)
    {
        var service = Service.All[0];
        var id = Str(chat, "conversation_id") ?? Str(chat, "id");
        if (id is null || !Regex.IsMatch(id, @"^[\w-]+$"))
            return null;
        var mapping = Get(chat, "mapping");
        var current = Str(chat, "current_node");
        var branch = new List<JsonElement>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (current is not null && visited.Add(current) && mapping.TryGetProperty(current, out var node))
        {
            branch.Add(Get(node, "message"));
            current = Str(node, "parent");
        }

        var messages = branch.Count > 0
            ? branch.AsEnumerable().Reverse()
            : mapping.EnumerateObject().Select(node => Get(node.Value, "message"))
                .OrderBy(message => Number(message, "create_time"));
        var transcript = new List<string>();
        foreach (var msg in messages)
        {
            var role = Str(Get(msg, "author"), "role");
            if (role is not ("user" or "assistant") ||
                Get(Get(msg, "metadata"), "is_visually_hidden_from_conversation").ValueKind == JsonValueKind.True ||
                Str(msg, "recipient") is { } recipient && recipient != "all")
                continue;

            var parts = Get(Get(msg, "content"), "parts");
            if (parts.ValueKind != JsonValueKind.Array)
                continue;
            var text = string.Join("\n", parts.EnumerateArray()
                .Select(part => part.ValueKind == JsonValueKind.String ? part.GetString() : Str(part, "text"))
                .Where(part => !string.IsNullOrWhiteSpace(part)));
            if (text.Length > 0)
                transcript.Add((role == "user" ? "你" : "ChatGPT") + "\n" + text);
        }

        var url = new Uri(service.Home, "c/" + Uri.EscapeDataString(id)).AbsoluteUri;
        var title = Str(chat, "title");
        return HistoryEntry.ForThread(service, url, string.IsNullOrWhiteSpace(title) ? "ChatGPT 对话" : title,
            string.Join("\n\n", transcript), UnixTime(Number(chat, "update_time") ?? Number(chat, "create_time")));
    }

    private static IEnumerable<HistoryEntry> ReadGemini(IEnumerable<JsonElement> entries)
    {
        var service = Service.All[1];
        var turns = new List<(string Key, string? Url, string Prompt, string Reply, DateTimeOffset? Time)>();
        foreach (var item in entries)
        {
            var title = Str(item, "title");
            if (title is null)
                continue;
            var details = Get(item, "details");
            var url = AsThread(service, Str(item, "titleUrl"));
            if (url is null && details.ValueKind == JsonValueKind.Array)
                url = details.EnumerateArray().Select(detail => AsThread(service, Str(detail, "url"))).FirstOrDefault(x => x is not null);

            var products = Get(item, "products");
            var isGemini = products.ValueKind == JsonValueKind.Array && products.EnumerateArray().Any(product =>
                product.ValueKind == JsonValueKind.String &&
                (product.GetString()!.Contains("Gemini", StringComparison.OrdinalIgnoreCase) || product.GetString() == "Bard"));
            var header = Str(item, "header");
            if (url is null && !isGemini && !(header?.Contains("Gemini", StringComparison.OrdinalIgnoreCase) ?? false))
                continue;

            var match = Regex.Match(title, @"^(?:Prompted|提示词|提示|发送了提示|向 Gemini 提问|提问)(?:\s*[:：]\s*|\s+)(?<prompt>[\s\S]+)$",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            if (!match.Success)
                continue;
            var prompt = match.Groups["prompt"].Value.Trim();
            var answer = Get(item, "safeHtmlItem");
            var reply = answer.ValueKind == JsonValueKind.Array
                ? string.Join("\n\n", answer.EnumerateArray().Select(value => PlainHtml(Str(value, "html") ?? "")))
                : Str(item, "description") ?? "";
            var rawTime = Str(item, "time");
            DateTimeOffset? time = DateTimeOffset.TryParse(rawTime, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
            var key = url is null
                ? "gemini:activity:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{rawTime}\n{prompt}")))
                : HistoryEntry.ForThread(service, url, "", "", null).Id;
            turns.Add((key, url, prompt, reply.Trim(), time));
        }

        foreach (var group in turns.GroupBy(turn => turn.Key))
        {
            var ordered = group.OrderBy(turn => turn.Time).DistinctBy(turn => (turn.Prompt, turn.Reply, turn.Time)).ToArray();
            var first = ordered[0];
            var transcript = string.Join("\n\n", ordered.Select(turn =>
                $"你\n{turn.Prompt}" + (turn.Reply.Length == 0 ? "" : $"\n\nGemini\n{turn.Reply}")));
            var title = first.Prompt.Split('\n')[0].Trim();
            if (title.Length > 100)
                title = title[..100] + "…";
            yield return new HistoryEntry(group.Key, service.Key, title, first.Url, transcript, ordered[^1].Time);
        }
    }

    private static string? AsThread(Service service, string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? service.ThreadUrl(uri) : null;

    private static JsonElement Get(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

    private static string? Str(JsonElement parent, string name)
    {
        var element = Get(parent, name);
        return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    }

    private static double? Number(JsonElement parent, string name)
    {
        var value = Get(parent, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : null;
    }

    private static DateTimeOffset? UnixTime(double? value)
    {
        if (value is not double seconds || !double.IsFinite(seconds))
            return null;

        try { return DateTimeOffset.UnixEpoch.AddSeconds(seconds); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static string PlainHtml(string html)
    {
        // Export HTML is shown only as inert text in the native history preview.
        html = Regex.Replace(html, @"<(script|style)\b[^>]*>[\s\S]*?</\1\s*>", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"(?:<br\b[^>]*>|</(?:p|div|li|pre|h[1-6]|tr)>)", "\n", RegexOptions.IgnoreCase);
        return WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", "")).Trim();
    }
}

