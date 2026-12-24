using System.Runtime.InteropServices;
using System.Text.Json;

namespace YiboEcho;

internal sealed partial class ChatWindow
{
    private async Task RefreshWebsiteComposerAsync(Pane pane, bool revealOnFailure = false)
    {
        if (pane.View.IsDisposed || pane.Navigating || pane.View.CoreWebView2 is not { } core ||
            pane.View.Source is not { } page || !pane.Service.Owns(page))
            return;

        var compare = selected == 0 && IsPlatformEnabled(pane.Service) &&
            pane.Branch is not { Url: null } && (!pane.Service.SupportsBroadcast || pane.Service.CanCompose(page));
        try
        {
            await core.ExecuteScriptAsync(WebsiteComposerFold.Build(
                pane.Service, page, compare, pane.WebsiteComposerBusy, revealOnFailure, ++pane.WebsiteComposerRevision));
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            // Navigation and WebView disposal can invalidate an in-flight visual update.
        }
    }
}

internal static class WebsiteComposerFold
{
    private static (string Editor, string[] Roots) Profile(string key) => key switch
    {
        "chatgpt" => ("", ["form[data-thread-find-composer]", "form[data-type='unified-composer']",
            "form[data-testid='composer']", "form:has(#prompt-textarea)"]),
        "gemini" => ("", ["input-area-v2", "fieldset.input-area-fieldset", ".text-input-field.simplified-input-area",
            "form:has([data-test-id='prompt-input'])"]),
        "doubao" => ("", ["[data-testid='chat_input']", "[data-testid='chat_input_container']", ".guidance-input-content"]),
        "deepseek" => ("", ["div:has(> div > div > textarea[placeholder*='DeepSeek' i])",
            "div:has(> div > textarea[placeholder*='DeepSeek' i])"]),
        "kimi" => (".chat-input-editor[contenteditable]", ["[data-testid='chat-editor']", ".chat-editor-content"]),
        "qianwen" => ("[data-testid='chat-input-content-measure'] [contenteditable]",
            ["[class*='border-line-heavier'][class*='bg-capsule']:has([data-testid='chat-input-content-measure'])"]),
        "yuanbao" => ("#search-bar .ql-editor[contenteditable]", [".app-search-bar:has(#search-bar)"]),
        "wenxin" => ("textarea#chat-textarea", ["#ci-main", ".ci-container"]),
        "chatglm" => (".chat-textarea textarea", [".chat-sender", ".input-box-wrapper"]),
        "grok" => ("[data-testid='chat-input'] [role='textbox'][contenteditable]", ["form:has([data-testid='chat-input'])"]),
        "mistral" => (".click-focus-input .ProseMirror[contenteditable]", [".click-focus-input"]),
        _ => ("", [])
    };

    internal static string Build(Service service, Uri page, bool compare, bool sending, bool revealOnFailure, long revision)
    {
        var origin = JsonSerializer.Serialize(service.Home.GetLeftPart(UriPartial.Authority));
        var path = JsonSerializer.Serialize(page.AbsolutePath);
        var (siteEditor, roots) = Profile(service.Key);
        var rootSelectors = JsonSerializer.Serialize(roots);
        var editorSelector = JsonSerializer.Serialize(service.Composer.Length > 0 ? service.Composer : siteEditor);
        var sendSelector = JsonSerializer.Serialize(service.Send);
        var mode = JsonSerializer.Serialize(!compare ? "off" : sending ? "sending" : "compare");
        var reveal = revealOnFailure ? "true" : "false";
        return $$"""
            (() => {
              if (location.origin !== {{origin}} || location.pathname !== {{path}} || !document.body) return;
              const key = '__yiboEchoComposerFold';
              const marker = 'data-yiboecho-composer-folded';
              const mode = {{mode}};
              const previous = window[key];
              if (previous && previous.path !== location.pathname) previous.stop();
              if (mode === 'off' || window[key]) {
                window[key]?.configure(mode, {{reveal}}, {{revision}});
                return;
              }
              if (mode === 'sending') return;

              const rootSelectors = {{rootSelectors}};
              const editorSelector = {{editorSelector}};
              const sendSelector = {{sendSelector}};
              const actions = 'button,[role=button],input[type=submit]';
              const genericEditor = 'textarea,[contenteditable="true"],[contenteditable="plaintext-only"]';
              const exclude = '[inert],[aria-hidden="true"],dialog,[role="dialog"],[aria-modal="true"],nav,[role="navigation"]';
              const excludedContents = 'main,article,[role="log"],[data-message-author-role],input[type=password],input[type=email]';
              const composerName = /composer|chat[-_ ]?(input|editor|sender)|message[-_ ]?input|prompt[-_ ]?input|query[-_ ]?input/i;
              const sendName = /^(发送(消息|问题|提示词)?|传送|提交问题|send(\s+(a\s+)?(message|prompt|query))?|submit (prompt|question|query))$/i;
              const promptHint = /message|prompt|ask(\s|$)|发送消息|提问|问我|聊聊|问点什么|输入问题/i;
              const stylesheet = document.createElement('style');
              stylesheet.textContent = '[' + marker + ']{display:none!important}';
              document.head.append(stylesheet);
              if (!stylesheet.sheet) {
                stylesheet.remove();
                return;
              }

              const host = document.createElement('div');
              host.setAttribute('data-yiboecho-composer-toggle', '');
              const shadow = host.attachShadow({ mode: 'open' });
              const styles = document.createElement('style');
              styles.textContent = `
                :host { position:fixed; right:14px; z-index:50; color-scheme:light; line-height:1; }
                button { box-sizing:border-box; display:grid; place-items:center; width:34px; height:34px;
                  border:1px solid #e0e2e7; border-radius:9px; background:#ffffff; color:#22262f;
                  box-shadow:0 1px 3px rgba(25,28,34,.12);
                  cursor:pointer; padding:0; font:19px "Segoe UI Symbol",sans-serif; }
                button:hover { background:#f3f4f6; border-color:#ced2da; }
                button:focus-visible { outline:2px solid #22262f; outline-offset:2px; }
                @media (forced-colors:active) { button { forced-color-adjust:auto; } }`;
              const button = document.createElement('button');
              button.type = 'button';
              shadow.append(styles, button);

              let root = null;
              let editor = null;
              let expanded = false;
              let paused = false;
              let frame = 0;
              let lastRevision = {{revision}};
              const pagePath = location.pathname;
              const visible = element => element.getClientRects().length && getComputedStyle(element).visibility === 'visible';
              const observer = new MutationObserver(schedule);
              const resize = new ResizeObserver(schedule);

              // Inline !important beats site stylesheets that also use !important (atomic/utility CSS).
              function hide(element) {
                if (element.hasAttribute(marker)) return;
                element.setAttribute(marker, element.style.getPropertyValue('display') + '|' +
                  element.style.getPropertyPriority('display'));
                element.style.setProperty('display', 'none', 'important');
              }
              function show(element) {
                if (!element?.hasAttribute(marker)) return;
                const [value, priority] = (element.getAttribute(marker) || '|').split('|');
                element.removeAttribute(marker);
                if (value) element.style.setProperty('display', value, priority);
                else element.style.removeProperty('display');
              }

              function clearRoot() {
                show(root);
                resize.disconnect();
                root = null;
                editor = null;
                host.remove();
              }

              function stop() {
                observer.disconnect();
                resize.disconnect();
                clearInterval(retry);
                if (frame) cancelAnimationFrame(frame);
                window.removeEventListener('resize', schedule);
                window.removeEventListener('popstate', sync);
                clearRoot();
                stylesheet.remove();
                if (window[key]?.stop === stop) delete window[key];
              }

              function eligibleEditor(node) {
                if (node.disabled || node.readOnly || node.getAttribute('contenteditable') === 'false' ||
                    node.closest(exclude)) return false;
                if (root?.hasAttribute(marker) && root.contains(node)) return true;
                const bounds = node.getBoundingClientRect();
                return bounds.width >= 58 && bounds.height >= 12 && visible(node);
              }

              function suitable(container) {
                if (container.matches('html,body,main,article') || container.closest(exclude) ||
                    container.querySelector(excludedContents)) return false;
                if (root === container && container.hasAttribute(marker)) return true;
                const bounds = container.getBoundingClientRect();
                return bounds.width >= 90 && bounds.height >= 20 &&
                    bounds.height <= Math.min(420, innerHeight * .65) && bounds.bottom >= innerHeight * .42;
              }

              function fallbackRoot(input) {
                const hint = [input.getAttribute('placeholder'), input.getAttribute('data-placeholder'),
                  input.getAttribute('aria-label')].join(' ');
                for (let area = input.parentElement, depth = 0; area && depth < 8; area = area.parentElement, depth++) {
                  if (!suitable(area)) continue;
                  const identity = [area.id, area.getAttribute('data-testid'), area.getAttribute('aria-label'),
                    area.getAttribute('class')].join(' ');
                  if (!composerName.test(identity) && !(area.matches('form,footer,[role="form"]') && promptHint.test(hint))) continue;
                  if (sendSelector && area.querySelector(sendSelector)) return area;
                  if ([...area.querySelectorAll(actions)].some(button =>
                      ['aria-label','title','data-testid'].some(attribute =>
                        sendName.test((button.getAttribute(attribute) || '').trim().replace(/[-_]/g, ' '))) ||
                      sendName.test((button.textContent || '').trim()))) return area;
                }
                return null;
              }

              function locate() {
                let editors = editorSelector ? [...document.querySelectorAll(editorSelector)].filter(eligibleEditor) : [];
                const matchedProfile = editors.length > 0;
                if (!editors.length) editors = [...document.querySelectorAll(genericEditor)].filter(eligibleEditor);
                if (editors.length !== 1) return null;
                const input = editors[0];
                const named = matchedProfile && rootSelectors.map(selector => input.closest(selector))
                  .find(container => container && container !== input && suitable(container) && container.querySelector(actions));
                const container = named || fallbackRoot(input);
                return container ? { container, input } : null;
              }

              function sync() {
                if (location.pathname !== pagePath || stylesheet.parentNode !== document.head) {
                  stop();
                  return;
                }
                if (paused || [...document.querySelectorAll('dialog[open],[aria-modal="true"]')].some(visible)) {
                  clearRoot();
                  return;
                }

                const match = locate();
                if (!match) {
                  clearRoot();
                  return;
                }
                if (root !== match.container) {
                  clearRoot();
                  root = match.container;
                  resize.observe(root);
                }
                editor = match.input;
                if (expanded) show(root);
                else hide(root);

                if (!expanded && getComputedStyle(root).display !== 'none') {
                  // The site keeps forcing it visible; leave it alone rather than fight every frame.
                  clearRoot();
                  return;
                }
                const openLabel = expanded ? '收起官网输入框' : '展开官网输入框';
                const glyph = expanded ? '⌄' : '✎';
                if (button.textContent !== glyph) {
                  button.textContent = glyph;
                  button.title = openLabel;
                  button.setAttribute('aria-label', openLabel);
                  button.setAttribute('aria-expanded', String(expanded));
                }
                const bottom = expanded
                  ? Math.min(innerHeight - 42, Math.max(12, innerHeight - root.getBoundingClientRect().top + 8)) : 13;
                const offset = Math.round(bottom) + 'px';
                if (host.style.bottom !== offset) host.style.bottom = offset;
                if (!host.isConnected) document.body.append(host);
              }

              function schedule() {
                if (!frame) frame = requestAnimationFrame(() => { frame = 0; sync(); });
              }

              function configure(nextMode, keepOpen, sequence) {
                if (sequence < lastRevision) return;
                lastRevision = sequence;
                if (nextMode === 'off') {
                  stop();
                  return;
                }
                if (keepOpen) expanded = true;
                paused = nextMode === 'sending';
                sync();
              }

              button.addEventListener('click', () => {
                expanded = !expanded;
                sync();
                if (expanded) editor?.focus({ preventScroll:true });
              });
              window[key] = { path: pagePath, stop, configure };
              observer.observe(document.body, {
                subtree:true, childList:true, attributes:true,
                attributeFilter:['class','contenteditable','disabled','aria-hidden','aria-modal','open']
              });
              window.addEventListener('resize', schedule);
              window.addEventListener('popstate', sync);
              // A composer that renders late (or a page that stops mutating) must still get folded.
              const retry = setInterval(() => { if (!root && !paused) schedule(); }, 1200);
              sync();
            })()
            """;
    }
}
