using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace YiboEcho;

internal sealed partial class ChatWindow
{
    private static async Task<string> SubmitWithAttachmentsAsync(Pane pane, string message, DraftAttachment[] batch)
    {
        var core = pane.View.CoreWebView2;
        if (core is null || pane.Navigating || pane.View.Source is not { } page || !pane.Service.CanCompose(page))
            return "请先打开官网聊天页";

        var navigation = pane.NavigationId;
        var slot = JsonSerializer.Serialize($"YiboEchoUpload_{Guid.NewGuid():N}");
        var staged = false;
        try
        {
            if (pane.PendingUpload is { } pending && !pending.SequenceEqual(batch))
                return "官网仍有上轮附件，请手动清除并刷新后重试";

            if (pane.PendingUpload is null)
            {
                var start = await core.ExecuteScriptAsync(AttachmentScript.Start(pane.Service, page, slot, batch));
                if (start != "\"ready\"")
                    return JsonSerializer.Deserialize<string>(start) ?? "请在官网检查附件入口";
                staged = true;
            }

            var prepared = await core.ExecuteScriptAsync(ComposerScript.Build(pane.Service, page, message, ComposerAction.Prepare));
            if (prepared != "\"filled\"")
                return JsonSerializer.Deserialize<string>(prepared) ?? "请检查官网输入框";

            if (staged)
            {
                var buffer = new byte[512 * 1024];
                foreach (var item in batch)
                {
                    var name = JsonSerializer.Serialize(item.Name);
                    var type = JsonSerializer.Serialize(item.MediaType);
                    using var stream = item.Open();
                    int count;
                    while ((count = await stream.ReadAsync(buffer.AsMemory())) > 0)
                    {
                        if (pane.View.IsDisposed || pane.Navigating || pane.NavigationId != navigation)
                            return "页面已切换，请重试";

                        var data = JsonSerializer.Serialize(Convert.ToBase64String(buffer, 0, count));
                        var accepted = await core.ExecuteScriptAsync($$"""
                            (() => {
                              const state = window[{{slot}}];
                              if (!state?.input.isConnected) return false;
                              state.chunks.push(Uint8Array.from(atob({{data}}), value => value.charCodeAt(0)));
                              return true;
                            })()
                            """);
                        if (accepted != "true")
                            return "官网附件入口发生变化，请刷新后重试";
                    }
                    var added = await core.ExecuteScriptAsync($$"""
                        (() => {
                          const state = window[{{slot}}];
                          if (!state?.input.isConnected) return false;
                          state.files.items.add(new File(state.chunks, {{name}}, { type: {{type}} }));
                          state.chunks = [];
                          return true;
                        })()
                        """);
                    if (added != "true")
                        return "官网附件入口发生变化，请刷新后重试";
                }
                if (pane.View.IsDisposed || pane.Navigating || pane.NavigationId != navigation)
                    return "页面已切换，请重试";

                pane.PendingUpload = batch;
                var attached = await core.ExecuteScriptAsync($$"""
                    (() => {
                      const state = window[{{slot}}];
                      delete window[{{slot}}];
                      if (!state?.input.isConnected || state.input.disabled) return false;
                      state.input.files = state.files.files;
                      state.input.dispatchEvent(new Event('input', { bubbles: true }));
                      state.input.dispatchEvent(new Event('change', { bubbles: true }));
                      return true;
                    })()
                    """);
                staged = false;
                if (attached == "false")
                {
                    pane.PendingUpload = null;
                    return "官网附件入口发生变化，请刷新后重试";
                }
                if (attached != "true")
                    return "官网附件状态未知，请检查官网";
            }

            var names = batch.Select(item => item.Name).ToArray();
            var timer = Stopwatch.StartNew();
            var clicks = 0;
            while (timer.Elapsed < TimeSpan.FromSeconds(60) && !pane.View.IsDisposed &&
                !pane.Navigating && pane.NavigationId == navigation)
            {
                var result = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(
                    ComposerScript.Build(pane.Service, page, message, ComposerAction.Submit, names)));
                if (result == "已点击发送")
                {
                    clicks++;
                    // Some sites accept the click while the upload is still processing and silently ignore it.
                    // Treat the send as done only once the official composer has been emptied.
                    if (await ConfirmSentAsync(pane, page, message, navigation))
                    {
                        pane.PendingUpload = null;
                        return result;
                    }
                    if (clicks >= 3)
                        return "已点击发送，但官网未清空输入框，请在官网确认";
                    continue;
                }
                if (clicks > 0 && result is "输入框内容已改变，请手动发送" or "未找到唯一输入框，请检查登录或手动发送")
                {
                    // The previous click went through after all.
                    pane.PendingUpload = null;
                    return "已点击发送";
                }
                if (result is not ("附件仍待确认" or "已填入，请在官网确认发送"))
                    return result ?? "请检查官网输入框和附件";
                await Task.Delay(500);
            }
            return clicks > 0 ? "已点击发送，但官网未清空输入框，请在官网确认" : "官网附件或发送按钮尚未就绪，请在官网检查";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"附件读取失败：{ex.Message}";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or COMException)
        {
            return "附件发送中断，请查看官网";
        }
        finally
        {
            if (staged && !pane.View.IsDisposed && pane.NavigationId == navigation)
            {
                try { await core.ExecuteScriptAsync($"delete window[{slot}]"); }
                catch (Exception ex) when (ex is InvalidOperationException or COMException) { }
            }
        }
    }
}

internal sealed partial class ChatWindow
{
    /// <summary>
    /// Waits briefly for the official composer to be emptied (or replaced) after a send click.
    /// Attachment-only sends cannot be verified this way and are accepted as clicked.
    /// </summary>
    private static async Task<bool> ConfirmSentAsync(Pane pane, Uri page, string message, ulong navigation)
    {
        if (message.Length == 0)
            return true;
        var core = pane.View.CoreWebView2;
        if (core is null)
            return true;
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(4))
        {
            await Task.Delay(300);
            if (pane.View.IsDisposed || pane.Navigating || pane.NavigationId != navigation)
                return true; // the site navigated to the new conversation
            try
            {
                var state = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(
                    ComposerScript.Build(pane.Service, page, message, ComposerAction.Confirm)));
                if (state != "pending")
                    return true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or COMException)
            {
                return true;
            }
        }
        return false;
    }
}

internal static class AttachmentScript
{
    internal static string Start(Service service, Uri page, string slot, DraftAttachment[] batch)
    {
        var origin = JsonSerializer.Serialize(page.GetLeftPart(UriPartial.Authority));
        var path = JsonSerializer.Serialize(page.AbsolutePath);
        var editorSelector = JsonSerializer.Serialize(service.Composer);
        var files = JsonSerializer.Serialize(batch.Select(item => new { name = item.Name, type = item.MediaType }));
        return $$"""
            (() => {
              if (location.origin !== {{origin}} || location.pathname !== {{path}}) return '页面已切换，请重试';
              const editors = [...document.querySelectorAll({{editorSelector}})].filter(el =>
                el.getClientRects().length && getComputedStyle(el).visibility === 'visible' &&
                !el.disabled && !el.readOnly && !el.closest('[inert], [aria-hidden="true"]'));
              if (editors.length !== 1) return '未找到官网输入框，请检查登录状态';
              const editor = editors[0];
              const files = {{files}};
              function accepts(input, file) {
                const rules = input.accept.toLowerCase().split(',').map(value => value.trim()).filter(Boolean);
                return !rules.length || rules.some(rule =>
                  rule === '*' || rule === '*/*' ||
                  (rule.startsWith('.') ? file.name.toLowerCase().endsWith(rule) :
                    rule.endsWith('/*') ? file.type.startsWith(rule.slice(0, -1)) : file.type === rule));
              }
              const compatible = [...document.querySelectorAll('input[type=file]')].filter(input =>
                !input.disabled && !input.hasAttribute('capture') &&
                !input.closest('[inert], [role=dialog], dialog') && files.every(file => accepts(input, file)));
              const eligible = compatible.filter(input => files.length === 1 || input.multiple);
              if (!eligible.length) return compatible.length ? '官网一次只接受一个附件，请分次发送' :
                '未找到支持这些附件的上传入口，请在官网添加附件';

              function score(input) {
                let rank = 0;
                for (let area = editor.parentElement, distance = 0; area && area !== document.body && distance < 6;
                     area = area.parentElement, distance++) {
                  if (!area.contains(input)) continue;
                  rank = 6 - distance;
                  break;
                }
                const label = [input.getAttribute('aria-label'), input.title, input.getAttribute('data-testid')].join(' ');
                if (/附加文件|上传文件|添加附件|attach.files|upload.files/i.test(label)) rank += 12;
                if (/添加照片|add.photos/i.test(label) && files.every(file => file.type.startsWith('image/'))) rank += 7;
                if (/\.pdf/i.test(input.accept) && /\.png|image\//i.test(input.accept)) rank += 2;
                return rank;
              }
              const ranked = eligible.map(input => ({ input, rank: score(input) })).sort((a, b) => b.rank - a.rank);
              if (ranked.length > 1 && ranked[0].rank === ranked[1].rank)
                return '官网有多个上传入口，请手动添加附件';
              const input = ranked[0].input;
              window[{{slot}}] = { input, files: new DataTransfer(), chunks: [] };
              return 'ready';
            })()
            """;
    }

    internal static string CheckPreviews(string[] names, string sendSelector) => $$"""
        const names = {{JsonSerializer.Serialize(names)}};
        const sendSelector = {{sendSelector}};
        let area = editor.parentElement;
        let scope = editor.closest('form');
        for (let depth = 0; area && area !== document.body && depth < 7; depth++, area = area.parentElement) {
          if (area.querySelector(sendSelector)) {
            scope = area;
            // Some composers render the preview above their footer, within the enclosing form.
            const form = editor.closest('form');
            if (form?.contains(area)) scope = form;
            break;
          }
        }
        if (!scope) return '附件仍待确认';
        const leaves = [...scope.querySelectorAll('*')].filter(el => visible(el) && !editor.contains(el));
        // Official sites often show a shortened name, the name without extension, or only a thumbnail.
        const stem = name => name.replace(/\.[^.]{1,8}$/, '');
        const labelMatches = (label, name) => {
          label = (label || '').trim();
          if (!label) return false;
          if (label === name || label === stem(name)) return true;
          const cut = label.replace(/(…|\.\.\.)$/, '').trim();
          return cut !== label && cut.length >= 4 && name.startsWith(cut);
        };
        const named = (el, name) => ['alt', 'title', 'aria-label', 'data-file-name', 'data-filename']
          .some(attr => labelMatches(el.getAttribute(attr), name)) ||
          (!el.children.length && labelMatches(el.textContent, name));
        const isImage = name => /\.(png|jpe?g|jfif|gif|webp|bmp|avif|heic|tiff?|ico|svg)$/i.test(name);
        let unnamedImages = 0;
        const filesVisible = [...new Set(names)].every(name => {
          const matching = leaves.filter(el => named(el, name));
          const representations = matching.filter(el => !matching.some(other => other !== el && other.contains(el)));
          const needed = names.filter(item => item === name).length;
          if (representations.length >= needed) return true;
          if (!isImage(name)) return false;
          unnamedImages += needed - representations.length;
          return true;
        });
        if (!filesVisible) return '附件仍待确认';
        if (unnamedImages > 0) {
          const thumbnails = leaves.filter(el => el.tagName === 'IMG' && el.complete && el.naturalWidth > 0 &&
            /^(blob:|data:image\/|https:)/.test(el.currentSrc || el.src || ''));
          if (thumbnails.length < unnamedImages) return '附件仍待确认';
        }
        """;
}
