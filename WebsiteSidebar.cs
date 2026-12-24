using System.Runtime.InteropServices;
using System.Text.Json;

namespace YiboEcho;

internal sealed partial class ChatWindow
{
    private readonly DesktopButton websiteSidebars = ButtonFor("官网侧栏", 90);
    private readonly System.Windows.Forms.Timer sidebarResizeDelay = new() { Interval = 250 };
    private bool websiteSidebarsOpen;

    private bool CanControlWebsiteSidebars => selected == 0 && panes.Any(pane =>
        IsPlatformEnabled(pane.Service) && WebsiteSidebar.Supports(pane.Service));

    private void UpdateWebsiteSidebarButton()
    {
        websiteSidebars.Visible = CanControlWebsiteSidebars;
        websiteSidebars.IsCurrentTab = websiteSidebarsOpen;
        websiteSidebars.BackColor = websiteSidebarsOpen ? SelectionFill : SoftButton;
        websiteSidebars.ForeColor = websiteSidebarsOpen ? AccentInk : RailColor;
        var action = websiteSidebarsOpen ? "收起官网侧栏" : "展开官网侧栏";
        websiteSidebars.AccessibleName = action;
        hints.SetToolTip(websiteSidebars, action);
        websiteSidebars.Invalidate();
    }

    private void RefreshWebsiteSidebars()
    {
        foreach (var pane in panes)
            _ = RefreshWebsiteSidebarAsync(pane);
    }

    private async Task RefreshWebsiteSidebarAsync(Pane pane)
    {
        if (busy || !WebsiteSidebar.Supports(pane.Service) || pane.Navigating || pane.View.IsDisposed ||
            pane.View.CoreWebView2 is not { } core || pane.View.Source is not { } page || !pane.Service.Owns(page))
            return;

        bool? desired = selected == 0 && IsPlatformEnabled(pane.Service) && pane.Service.CanCompose(page)
            ? websiteSidebarsOpen : null;
        try
        {
            await core.ExecuteScriptAsync(WebsiteSidebar.Build(pane.Service, page, desired, ++pane.SidebarRevision));
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            // The current page or its WebView was replaced during the update.
        }
    }
}

internal static class WebsiteSidebar
{
    internal static bool Supports(Service service) => service.Key is "chatgpt" or "gemini" or "doubao" or "deepseek";

    internal static string Build(Service service, Uri page, bool? desired, long revision)
    {
        var origin = JsonSerializer.Serialize(service.Home.GetLeftPart(UriPartial.Authority));
        var path = JsonSerializer.Serialize(page.AbsolutePath);
        var platform = JsonSerializer.Serialize(service.Key);
        var target = JsonSerializer.Serialize(desired);
        return $$"""
            (() => {
              if (location.origin !== {{origin}} || location.pathname !== {{path}}) return;
              const key = '__yiboEchoSidebar';
              const state = window[key] || { revision: 0, original: null, pending: 0 };
              if ({{revision}} < state.revision) return;
              clearTimeout(state.pending);
              state.revision = {{revision}};
              window[key] = state;

              const target = {{target}};
              const platform = {{platform}};
              const path = location.pathname;
              const visible = element => element.getClientRects().length > 0 &&
                getComputedStyle(element).visibility === 'visible' &&
                !element.closest('[aria-hidden="true"],[inert]');
              const unique = (selector, root = document) => {
                const elements = [...root.querySelectorAll(selector)].filter(visible);
                return elements.length === 1 ? elements[0] : null;
              };

              function locate() {
                if (platform === 'chatgpt') {
                  const button = unique('button[data-app-shell-sidebar-toggle][aria-controls="app-shell-sidebar"][aria-expanded]') ||
                    unique('button[aria-controls="app-shell-sidebar"][aria-expanded]');
                  if (button) return { button, expanded: button.getAttribute('aria-expanded') === 'true' };
                  const close = unique('button[data-testid="close-sidebar-button"],button[aria-label="隐藏侧边栏"],' +
                    'button[aria-label="关闭侧边栏"],button[aria-label="Close sidebar" i],button[aria-label="Hide sidebar" i]');
                  const open = unique('button[data-testid="open-sidebar-button"],button[aria-label="显示侧边栏"],' +
                    'button[aria-label="打开侧边栏"],button[aria-label="展开侧边栏"],button[aria-label="Open sidebar" i],button[aria-label="Show sidebar" i]');
                  if (!!open !== !!close) return { button: close || open, expanded: !!close };
                }
                if (platform === 'gemini') {
                  const drawer = document.querySelector('mat-sidenav[data-lcp-region="sidenav"],mat-sidenav');
                  const expanded = drawer?.classList.contains('mat-drawer-opened');
                  const button = unique('button[aria-label="主菜单"],button[aria-label="Main menu" i]') ||
                    (expanded && unique('.mat-drawer-backdrop.mat-drawer-shown'));
                  if (button && drawer) return { button, expanded };
                }
                if (platform === 'doubao') {
                  const close = unique('button[data-testid="siderbar_close_btn"],button[aria-label="收起侧栏"]');
                  const open = unique('button[data-testid="siderbar_closed_status_btn"],button[data-testid="siderbar_open_btn"],' +
                    'button[aria-label="显示侧栏"],button[aria-label="展开侧栏"]');
                  if (!!open !== !!close) return { button: close || open, expanded: !!close };
                }
                if (platform === 'deepseek') {
                  const button = unique('[role="button"].ds-button:has(svg path[d^="M9.67272 0.522841"])');
                  if (button?.classList.contains('ds-button--iconLabelTertiary')) return { button, expanded: true };
                  if (button?.classList.contains('ds-button--iconLabelPrimary')) return { button, expanded: false };
                }
                return null;
              }

              function apply(remaining) {
                if (state.revision !== {{revision}} || location.pathname !== path) return;
                if (target === null && state.original === null) return;
                const result = locate();
                if (result) {
                  if (state.original === null) state.original = result.expanded;
                  const shouldOpen = target ?? state.original;
                  if (target === null) state.original = null;
                  if (result.expanded !== shouldOpen) result.button.click();
                } else if (remaining > 0) {
                  state.pending = setTimeout(() => apply(remaining - 1), 180);
                }
              }
              apply(10);
            })()
            """;
    }
}
