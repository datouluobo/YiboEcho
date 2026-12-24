using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;

namespace YiboEcho;

internal sealed partial class ChatWindow
{
    private sealed class TopicRoute(Uri target, bool linked)
    {
        internal Uri Target { get; } = target;
        internal bool Linked { get; } = linked;
        internal ulong? NavigationId { get; set; }
        internal bool Retried { get; set; }
        internal bool Failed { get; set; }

        internal bool Matches(Service service, Uri? page) => Linked ? service.MatchesThread(Target, page) :
            service.SupportsBroadcast ? service.IsChatHome(page) : service.Owns(page);
    }

    private void FollowTopicRoute(Pane pane, Uri target, bool linked)
    {
        var previous = pane.Following;
        if (previous is { Failed: false } && previous.Target == target)
            return;

        var route = new TopicRoute(target, linked);
        if (!pane.Navigating && previous is null && (linked ? route.Matches(pane.Service, pane.View.Source) :
                pane.Service.IsChatHome(pane.View.Source)))
        {
            if (!pane.Submitting && pane.View.Source is { } page)
                RefreshPageBadge(pane, page.AbsoluteUri);
            return;
        }

        pane.Following = route;
        NavigateTopicRoute(pane, route);
    }

    private static void NavigateTopicRoute(Pane pane, TopicRoute route)
    {
        if (pane.View.CoreWebView2 is not { } core)
        {
            // The initialization path will apply the latest selected topic.
            pane.Following = null;
            return;
        }
        route.NavigationId = null;
        pane.Navigating = true;
        if (!pane.Submitting)
            pane.SetStatus("切换话题", PaneTone.Working);
        try
        {
            core.Navigate(route.Target.AbsoluteUri);
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            pane.Navigating = false;
            FailTopicRoute(pane, route, "未能打开该话题的官网页面，可点刷新重试。");
        }
    }

    private static bool AcceptTopicNavigation(Pane pane, Uri url, CoreWebView2NavigationStartingEventArgs args)
    {
        if (pane.Following is not { } route)
            return true;
        if (route.Failed)
        {
            if (args.IsUserInitiated)
                pane.Following = null;
            return true;
        }
        if (route.NavigationId is null)
        {
            if (args.IsRedirected || url != route.Target)
                return false;
        }
        else if (args.NavigationId != route.NavigationId && args.IsUserInitiated)
        {
            pane.Following = null;
            return true;
        }
        route.NavigationId = args.NavigationId;
        return true;
    }

    private async Task SettleTopicRouteAsync(Pane pane, TopicRoute route, ulong navigationId, bool succeeded, int httpStatus)
    {
        // Some official pages replace their URL after WebView2 reports the document loaded.
        if (succeeded)
            await Task.Delay(420);
        if (IsDisposed || pane.View.IsDisposed || pane.Following != route || route.NavigationId != navigationId)
            return;

        var page = pane.View.Source;
        if (succeeded && route.Matches(pane.Service, page))
        {
            pane.Following = null;
            if (!pane.Submitting && page is not null)
                RefreshPageBadge(pane, page.AbsoluteUri);
            return;
        }

        if (!route.Retried && pane.Service.Owns(page) &&
            (succeeded && (pane.Service.IsChatHome(page) || pane.Service.ThreadUrl(page) is not null ||
                pane.Service.IsProvisionalThread(page)) || !succeeded && httpStatus == 0))
        {
            route.Retried = true;
            NavigateTopicRoute(pane, route);
            return;
        }

        var detail = httpStatus >= 400 ? $"官网返回 HTTP {httpStatus}。可点刷新重试，或在浏览器打开原链接。" :
            "官网未停留在此话题的目标页面。请检查登录状态，或点刷新重试原链接。";
        FailTopicRoute(pane, route, detail);
    }

    private static void FailTopicRoute(Pane pane, TopicRoute route, string detail)
    {
        route.Failed = true;
        pane.SetStatus(route.Linked ? "关联未打开" : "页面未打开", PaneTone.Warning, detail);
    }

    private void RefreshPane(Pane pane)
    {
        if (pane.Following is { } route)
        {
            var retry = new TopicRoute(route.Target, route.Linked);
            pane.Following = retry;
            NavigateTopicRoute(pane, retry);
        }
        else
            pane.View.CoreWebView2?.Reload();
    }
}
