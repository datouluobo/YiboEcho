namespace YiboEcho;

internal sealed record CatalogPlatform(Service Service, bool Domestic);

internal static class PlatformCatalog
{
    internal static readonly CatalogPlatform[] Entries =
    [
        new(Service.All[2], true),
        new(new Service("DeepSeek", "deepseek", new Uri("https://chat.deepseek.com/"),
            @"(?i)^/a/chat/s/[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}/?$",
            "textarea[placeholder*='DeepSeek' i]",
            "div:has(> div > textarea[placeholder*='DeepSeek' i]) " +
            "[role='button'].ds-button--primary.ds-button--filled.ds-button--circle:not(.ds-button--disabled)" +
            ":has(svg path[d^='M8.3125 0.980206'])"), true),
        Web("Kimi", "kimi", "https://www.kimi.com/", true),
        Web("千问", "qianwen", "https://www.qianwen.com/chat/", true),
        Web("腾讯元宝", "yuanbao", "https://yuanbao.tencent.com/", true),
        Web("文心助手", "wenxin", "https://wenxin.baidu.com/", true),
        Web("智谱清言", "chatglm", "https://chatglm.cn/main/", true),
        new(Service.All[0], false),
        new(Service.All[1], false),
        Web("Claude", "claude", "https://claude.ai/new", false),
        Web("Microsoft Copilot", "copilot", "https://copilot.com/", false),
        Web("Perplexity", "perplexity", "https://www.perplexity.ai/", false),
        Web("Grok", "grok", "https://grok.com/", false),
        Web("Mistral Vibe", "mistral", "https://chat.mistral.ai/work", false)
    ];

    internal static Service? Find(string key) =>
        Entries.FirstOrDefault(entry => entry.Service.Key == key)?.Service;

    private static CatalogPlatform Web(string name, string key, string address, bool domestic) =>
        new(new Service(name, key, new Uri(address), "", "", ""), domestic);
}

