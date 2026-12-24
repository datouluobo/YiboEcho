using System.Text;
using System.Text.Json;

namespace YiboEcho;

internal sealed partial class ChatWindow
{
    private async Task ProbeAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8));
            var report = new StringBuilder();
            foreach (var pane in panes)
            {
                report.AppendLine(await ReadProbeAsync(pane, "首页"));
                report.AppendLine(await ProbeComposerAsync(pane));
            }

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(22));
            var login = await Task.WhenAll(panes.Select(pane => ProbeLoginAsync(pane, deadline.Token)));
            foreach (var item in login)
                report.AppendLine(item);

            File.WriteAllText(probeFile!, report.ToString());
        }
        catch (Exception ex)
        {
            File.WriteAllText(probeFile!, ex.ToString());
        }

        Close();
    }

    private static async Task<string> ReadProbeAsync(Pane pane, string stage)
    {
        var details = pane.View.CoreWebView2 is { } core
            ? await core.ExecuteScriptAsync("""
                (() => {
                  const shown = el => !!el.getClientRects().length;
                  const describe = el => ({
                    tag: el.tagName, id: el.id, test: el.getAttribute('data-testid'),
                    css: typeof el.className === 'string' ? el.className.slice(0, 130) : '',
                    parentTest: el.parentElement?.closest('[data-testid]')?.getAttribute('data-testid'),
                    label: el.getAttribute('aria-label'), placeholder: el.getAttribute('placeholder'),
                    hint: el.getAttribute('data-placeholder'),
                    text: /登录|登錄|sign\s*in|log\s*in/i.test(el.innerText || '')
                        ? (el.innerText || '').trim().slice(0, 55) : undefined
                  });
                  const controls = [...document.querySelectorAll('button, a, [role=button]')].filter(shown)
                    .filter(el => /登[录錄]|sign\s*in|log\s*in|send|发送/i.test([
                      el.innerText, el.getAttribute('aria-label'), el.getAttribute('data-testid'), el.id, el.className
                    ].join(' '))).slice(0, 16).map(describe);
                  return {
                    host: location.host, path: location.pathname, title: document.title,
                    restricted: /unavailable|unsupported|not available|not supported|forbidden|verify you are human|安全验证|地区.{0,5}不可用/i.test(document.body?.innerText ?? ''),
                    authError: /disallowed_useragent|browser or app may not be secure|浏览器或应用可能不安全/i.test(document.body?.innerText ?? ''),
                    editors: [...document.querySelectorAll('textarea,[contenteditable=true]')].filter(shown).slice(0, 8).map(el => ({
                      ...describe(el), draft: (el.value ?? el.innerText ?? '').includes('原型草稿测试')
                          ? [el.innerText, el.innerHTML.slice(0, 220)] : undefined
                    })),
                    authFields: [...document.querySelectorAll('input[type=email],input[type=tel],input[type=password],input[autocomplete=username],input[name=identifier]')].filter(shown).length,
                    numberField: [...document.querySelectorAll('input')].some(el => shown(el) && /手机号|手机号码/.test(el.placeholder)),
                    controls
                  };
                })()
                """)
            : "null";
        return $"{pane.Service.Name} {stage} {pane.Load.Text} {details}";
    }

    private static async Task<string> ProbeComposerAsync(Pane pane)
    {
        if (pane.View.CoreWebView2 is not { } core || !pane.Service.CanCompose(pane.View.Source))
            return $"{pane.Service.Name} 草稿测试未到达";

        const string draft = "原型草稿测试\n第二行";
        var page = pane.View.Source!;
        var result = await core.ExecuteScriptAsync(ComposerScript.Build(pane.Service, page, draft));
        await Task.Delay(250);
        var check = await core.ExecuteScriptAsync(ComposerScript.Build(pane.Service, page, draft, ComposerAction.Verify));
        return $"{pane.Service.Name} 草稿测试 {result} / {check}{Environment.NewLine}" + await ReadProbeAsync(pane, "草稿后");
    }

    private async Task<string> ProbeLoginAsync(Pane pane, CancellationToken cancellation)
    {
        if (pane.View.CoreWebView2 is not { } core || !pane.Service.CanCompose(pane.View.Source))
            return $"{pane.Service.Name} 登录入口未到达";

        try
        {
            var clicked = await core.ExecuteScriptAsync("""
                (() => {
                   const label = /^(登[录錄]|立即登录|sign in|log in)$/i;
                   const button = [...document.querySelectorAll('button,a,[role=button]')]
                     .find(el => !!el.getClientRects().length &&
                        (label.test(el.innerText.trim()) || label.test(el.getAttribute('aria-label') ?? '')));
                   if (!button) return false;
                   button.click();
                   return true;
                })()
                """).WaitAsync(cancellation);
            await Task.Delay(TimeSpan.FromSeconds(10), cancellation);
            return await ReadProbeAsync(pane, $"登录入口 click={clicked}").WaitAsync(cancellation);
        }
        catch (OperationCanceledException)
        {
            return $"{pane.Service.Name} 登录入口测试超时";
        }
    }
}

internal enum ComposerAction { Fill, Verify, Submit, Prepare, Confirm }

internal static class ComposerScript
{
    internal static string Build(Service service, Uri page, string message, ComposerAction action = ComposerAction.Fill,
        string[]? attachmentNames = null)
    {
        var origin = JsonSerializer.Serialize(service.Home.GetLeftPart(UriPartial.Authority));
        var path = JsonSerializer.Serialize(page.AbsolutePath);
        var composer = JsonSerializer.Serialize(service.Composer);
        var send = JsonSerializer.Serialize(service.Send);
        var text = JsonSerializer.Serialize(message);
        var mode = JsonSerializer.Serialize(action.ToString());
        var previewCheck = attachmentNames is null ? "" : AttachmentScript.CheckPreviews(attachmentNames, send);
        return $$"""
            (() => {
              if (location.origin !== {{origin}} || location.pathname !== {{path}})
                return '页面已切换，请检查官网';

              const visible = el => el.getClientRects().length > 0 &&
                getComputedStyle(el).visibility === 'visible';
              const editors = [...document.querySelectorAll({{composer}})]
                .filter(el => visible(el) && !el.readOnly && !el.disabled &&
                  !el.closest('[inert], [aria-hidden="true"]'));
              if (editors.length !== 1) return '未找到唯一输入框，请检查登录或手动发送';

              const editor = editors[0];
              if ([...document.querySelectorAll('[role="dialog"],dialog[open],[aria-modal="true"]')]
                  .some(dialog => visible(dialog) && !dialog.contains(editor)))
                return '请先处理官网弹窗';

              function value() {
                if (typeof editor.value === 'string') return editor.value.replace(/\r\n/g, '\n').trim();
                const blocks = [...editor.childNodes];
                if (blocks.length && blocks.every(node => node.nodeType === 1 && /^(P|DIV)$/.test(node.tagName)))
                  return blocks.map(node => node.innerText).join('\n').trim();
                return (editor.innerText ?? '').trim();
              }
              const message = {{text}};
              const mode = {{mode}};
              // Rich editors render blank lines and spaces differently from the plain text we inserted.
              const normalize = text => text.replace(/\u00a0/g, ' ').replace(/[ \t]+\n/g, '\n')
                .replace(/\n{2,}/g, '\n').trim();
              const same = () => normalize(value()) === normalize(message);
              if (mode === 'Confirm') return value() && (same() || !message) ? 'pending' : 'sent';
              if (mode === 'Prepare' && same() && message.length > 0) return 'filled';
              if (mode !== 'Fill' && mode !== 'Prepare') {
                if (!same()) return '输入框内容已改变，请手动发送';
                const buttons = [...document.querySelectorAll({{send}})]
                  .filter(el => visible(el) && !el.disabled &&
                    !el.closest('[inert], [aria-disabled="true"], [aria-hidden="true"]') &&
                    (!editor.closest('form') || el.closest('form') === editor.closest('form')));
                if (buttons.length !== 1) return '已填入，请在官网确认发送';
                if (mode === 'Verify') return '输入框及发送按钮已就绪';
                {{previewCheck}}
                buttons[0].click();
                return '已点击发送';
              }

              if (value()) return '有未发送草稿，已保留';
              editor.focus({ preventScroll: true });
              if (document.activeElement !== editor) return '无法定位输入框，请手动发送';
              document.execCommand('insertText', false, message);
              return same() ? 'filled' : '请检查已填入的内容';
            })()
            """;
    }
}

