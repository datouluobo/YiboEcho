using System.Text.Json;
using System.Text.Json.Serialization;

namespace YiboEcho;

internal sealed record TopicConversation(string Id, string ServiceKey, string Title, string? Url)
{
    internal static TopicConversation FromHistory(HistoryEntry entry) =>
        new(entry.Id, entry.ServiceKey, entry.DisplayTitle, entry.Url);

    internal static TopicConversation FromLink(Service service, string url, string name) =>
        FromHistory(HistoryEntry.ForThread(service, url, name, "", null));

    public override string ToString() => Title;
}

internal sealed class Topic
{
    public string Name { get; set; } = "";
    public List<TopicConversation> Conversations { get; set; } = [];
    public Guid? FolderId { get; set; }
    public bool Pinned { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastPrompt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Threads { get; set; }

    public override string ToString() => Name;

    internal bool Migrate()
    {
        if (Threads is null)
            return false;

        foreach (var service in Service.All)
        {
            if (Threads.TryGetValue(service.Key, out var value) && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                service.ThreadUrl(uri) is { } url)
                Add(TopicConversation.FromLink(service, url, Name));
        }
        Threads = null;
        return true;
    }

    internal TopicConversation? Primary(Service service) =>
        Conversations.FirstOrDefault(item => item.ServiceKey == service.Key &&
            Uri.TryCreate(item.Url, UriKind.Absolute, out var url) && service.ThreadUrl(url) is not null)
        ?? Conversations.FirstOrDefault(item => item.ServiceKey == service.Key);

    internal TopicConversation? ForUrl(Service service, string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var opened) ? Conversations.Find(item =>
            item.ServiceKey == service.Key && Uri.TryCreate(item.Url, UriKind.Absolute, out var saved) &&
            service.MatchesThread(saved, opened)) : null;

    internal bool Add(TopicConversation conversation)
    {
        if (Conversations.Any(item => item.Id == conversation.Id))
            return false;

        Conversations.Add(conversation);
        return true;
    }

    internal void SetPrimary(TopicConversation conversation)
    {
        var index = Conversations.FindIndex(item => item.Id == conversation.Id);
        if (index < 0 || conversation.Url is null)
            return;

        Conversations.RemoveAt(index);
        Conversations.Insert(0, conversation);
    }
}

internal sealed partial class ChatWindow
{
    private readonly TextBox topicSearch = new() { Dock = DockStyle.Fill, PlaceholderText = "搜索话题", BorderStyle = BorderStyle.None };
    private readonly Label topicHeading = new() { Dock = DockStyle.Fill, AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft, ForeColor = RailColor };
    private readonly Label headerQuestion = new();
    private readonly DesktopButton copyQuestion = ButtonFor("", ControlHeight);
    private readonly Button platformPicker = ButtonFor("平台 ▾", 62);
    private readonly Button conversationMenu = ButtonFor("对话 ▾", 62);
    private Control? workspaceHeader;
    private readonly Dictionary<Topic, ComposerDraft> drafts = [];
    private ComposerDraft? unassignedDraft;
    private Topic? activeTopic;

    private Control BuildWorkspaceHeader()
    {
        topicHeading.Font = new Font(Font.FontFamily, 12.5f, FontStyle.Bold);
        topicHeading.Margin = Padding.Empty;
        topicHeading.UseMnemonic = false;
        headerQuestion.Margin = new Padding(8, 0, 3, 0);
        headerQuestion.ForeColor = MutedInk;
        headerQuestion.AutoEllipsis = true;
        headerQuestion.TextAlign = ContentAlignment.MiddleLeft;
        headerQuestion.Dock = DockStyle.Fill;

        // Title on top, the latest question underneath: both get the full width instead of sharing one line.
        headerQuestion.Margin = Padding.Empty;
        headerQuestion.Font = new Font(Font.FontFamily, 9);
        headerQuestion.UseMnemonic = false;
        headerQuestion.Cursor = Cursors.Hand;
        headerQuestion.Click += (_, _) => ShowFullQuestion();
        var identity = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2,
            Margin = new Padding(0, 0, 8, 0) };
        identity.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        identity.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var questionRow = new RowStyle(SizeType.Absolute, 0);
        identity.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        identity.RowStyles.Add(questionRow);
        identity.Controls.Add(topicHeading, 0, 0);
        identity.SetColumnSpan(topicHeading, 2);
        identity.Controls.Add(headerQuestion, 0, 1);
        copyQuestion.Visible = false;
        copyQuestion.Glyph = "\uE8C8";
        copyQuestion.BackColor = Paper;
        copyQuestion.ForeColor = MutedInk;
        copyQuestion.Size = copyQuestion.MinimumSize = new Size(22, 20);
        copyQuestion.Anchor = AnchorStyles.Left;
        copyQuestion.Margin = new Padding(4, 0, 0, 0);
        copyQuestion.AccessibleName = "复制本轮问题";
        copyQuestion.Click += (_, _) => CopyPrompt(activeTopic?.LastPrompt);
        hints.SetToolTip(copyQuestion, copyQuestion.AccessibleName);
        identity.Controls.Add(copyQuestion, 1, 1);
        headerQuestion.TextChanged += (_, _) =>
            questionRow.Height = headerQuestion.Text.Length > 0 ? identity.LogicalToDeviceUnits(20) : 0;

        var tools = new FlowLayoutPanel { Anchor = AnchorStyles.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false, Margin = Padding.Empty };
        ClipRoundedContent(platformTabs, ControlRadius);
        AddNavigation(platformTabs, "并排比较", 0);
        platformPicker.Margin = conversationMenu.Margin = new Padding(0, 0, ControlGap, 0);
        websiteSidebars.Margin = new Padding(0, 0, ControlGap, 0);
        platformManager.Margin = Padding.Empty;
        websiteSidebars.Click += (_, _) =>
        {
            websiteSidebarsOpen = !websiteSidebarsOpen;
            UpdateWebsiteSidebarButton();
            RefreshWebsiteSidebars();
        };
        platformPicker.Click += (_, _) => ShowPlatformPicker();
        conversationMenu.Click += (_, _) => ShowConversationMenu();
        platformManager.Enabled = false;
        platformManager.Click += (_, _) => ShowPlatformMenu(platformManager);
        hints.SetToolTip(platformManager, "选择工作区显示的平台");
        tools.Controls.AddRange([platformTabs, platformPicker, conversationMenu, websiteSidebars, platformManager]);

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            Margin = Padding.Empty, Padding = new Padding(0, 4, 0, 0) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        header.Controls.Add(identity, 0, 0);
        header.Controls.Add(tools, 1, 0);
        workspaceHeader = header;
        header.SizeChanged += (_, _) => FitPlatformTabs();
        return header;
    }

    private void FitPlatformTabs()
    {
        if (workspaceHeader is not { ClientSize.Width: > 0 } header || navigationButtons.Count == 0)
            return;

        var enabled = navigationButtons.Where((_, index) => index == 0 || IsPlatformEnabled(panes[index - 1].Service)).ToArray();
        var reserved = platformManager.Width + platformManager.Margin.Horizontal +
            (CanControlWebsiteSidebars ? websiteSidebars.Width + websiteSidebars.Margin.Horizontal : 0) +
            (selected > 0 ? conversationMenu.Width + conversationMenu.Margin.Horizontal : 0);
        var available = header.ClientSize.Width - reserved - LogicalToDeviceUnits(145) -
            platformTabs.Padding.Horizontal - platformTabs.Margin.Horizontal;
        var overflow = enabled.Sum(button => button.Width + button.Margin.Horizontal) > available;
        var remaining = available - (overflow ? platformPicker.Width + platformPicker.Margin.Horizontal : 0);
        platformTabs.SuspendLayout();
        foreach (var button in navigationButtons)
        {
            var width = button.Width + button.Margin.Horizontal;
            var show = enabled.Contains(button) && (button == navigationButtons[0] || width <= remaining);
            button.Visible = show;
            if (show)
                remaining -= width;
        }
        platformTabs.ResumeLayout();
        platformPicker.Visible = overflow;
        platformPicker.BackColor = overflow && !navigationButtons[selected].Visible ? Accent : SoftButton;
        platformPicker.ForeColor = platformPicker.BackColor == Accent ? Color.White : RailColor;
        platformPicker.Enabled = !busy;
        hints.SetToolTip(platformPicker, selected == 0 ? "切换平台" : $"当前平台：{panes[selected - 1].Service.Name}");
    }

    private void ShowPlatformPicker()
    {
        if (busy)
            return;
        var menu = CreateWorkspaceMenu();
        for (var i = 0; i < navigationButtons.Count; i++)
        {
            var index = i;
            if (index == 0 || IsPlatformEnabled(panes[index - 1].Service))
            {
                var item = MenuCommand(navigationButtons[index].Text);
                item.Checked = index == selected;
                item.Click += (_, _) => SelectPlatformTab(index);
                menu.Items.Add(item);
            }
        }
        DisposeMenuAfterClose(menu);
        menu.Show(platformPicker, new Point(platformPicker.Width, platformPicker.Height), ToolStripDropDownDirection.BelowLeft);
    }

    private void UpdateTopicHeading()
    {
        var folder = settings.Folders.Find(item => item.Id == activeTopic?.FolderId);
        var name = activeTopic?.Name ?? "对话浏览";
        topicHeading.Text = folder is null ? name : $"{folder.Name} / {name}";
        hints.SetToolTip(topicHeading, topicHeading.Text);

        var question = activeTopic?.LastPrompt;
        headerQuestion.Text = string.IsNullOrWhiteSpace(question) ? "" :
            $"本轮问题：{question.ReplaceLineEndings(" ")}";
        copyQuestion.Visible = headerQuestion.Text.Length > 0;
        hints.SetToolTip(headerQuestion, string.IsNullOrWhiteSpace(question) ? null : "点击查看完整问题");
    }

    private void ShowFullQuestion()
    {
        if (activeTopic?.LastPrompt is not { Length: > 0 } question)
            return;
        var menu = new ToolStripDropDown { Padding = new Padding(1), BackColor = Surface, AutoClose = true };
        var text = new TextBox
        {
            Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Surface, ForeColor = RailColor,
            Font = Font, WordWrap = true, Text = question.ReplaceLineEndings(Environment.NewLine),
            Width = Math.Min(LogicalToDeviceUnits(560), Math.Max(LogicalToDeviceUnits(260), headerQuestion.Width))
        };
        var measured = TextRenderer.MeasureText(text.Text, Font, new Size(text.Width - 8, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;
        text.Height = Math.Min(LogicalToDeviceUnits(320), measured + LogicalToDeviceUnits(8));
        text.ScrollBars = measured + LogicalToDeviceUnits(8) > text.Height ? ScrollBars.Vertical : ScrollBars.None;
        var host = new Panel { Padding = new Padding(LogicalToDeviceUnits(10)), BackColor = Surface,
            Size = new Size(text.Width + LogicalToDeviceUnits(20), text.Height + LogicalToDeviceUnits(20)) };
        text.Dock = DockStyle.Fill;
        host.Controls.Add(text);
        menu.Items.Add(new ToolStripControlHost(host) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = host.Size });
        menu.Closed += (_, _) => BeginInvoke((Action)menu.Dispose);
        menu.Show(headerQuestion, new Point(0, headerQuestion.Height));
    }

    private string? AskTopicName(IWin32Window owner, string? current = null, bool folder = false)
    {
        var item = folder ? "文件夹" : "话题";
        using var dialog = new Form { Text = current is null ? $"新建{item}" : $"重命名{item}", ClientSize = new Size(330, 100), Font = Font,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false, MinimizeBox = false };
        dialog.SuspendLayout();
        dialog.AutoScaleMode = AutoScaleMode.Dpi;
        dialog.AutoScaleDimensions = new SizeF(96, 96);
        var input = new TextBox { Width = 300, PlaceholderText = $"{item}名称", MaxLength = 80,
            Text = current ?? "" };
        var field = TextField(input);
        field.Location = new Point(14, 14);
        var ok = ButtonFor(current is null ? "创建" : "保存", 90, primary: true);
        ok.Location = new Point(224, 54);
        ok.Enabled = !string.IsNullOrWhiteSpace(input.Text);
        ok.DialogResult = DialogResult.OK;
        input.TextChanged += (_, _) => ok.Enabled = !string.IsNullOrWhiteSpace(input.Text);
        dialog.Controls.AddRange([field, ok]);
        dialog.AcceptButton = ok;
        dialog.ActiveControl = input;
        input.SelectAll();
        dialog.ResumeLayout(performLayout: true);
        return dialog.ShowDialog(owner) == DialogResult.OK ? input.Text.Trim() : null;
    }

    private Topic? SaveNewTopic(string name, IEnumerable<TopicConversation>? conversations = null, Guid? folderId = null)
    {
        var topic = new Topic { Name = name, FolderId = folderId };
        if (conversations is not null)
            foreach (var conversation in conversations)
                topic.Add(conversation);
        topics.Insert(0, topic);
        if (PersistTopics())
            return topic;

        topics.Remove(topic);
        return null;
    }

    private void SaveMigration()
    {
        var path = Path.Combine(root, "topics.json");
        var backup = Path.Combine(root, "topics.v1.json");
        try
        {
            if (!File.Exists(backup))
                File.Copy(path, backup);
            PersistTopics();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notice.Text = $"话题已载入，旧格式备份暂未保存 · {ex.Message}";
        }
    }

    private void SelectTopic(Topic? topic, bool refreshSidebar = true)
    {
        if (topic != activeTopic)
        {
            var draft = new ComposerDraft(prompt.Text, attachments.ToArray(),
                panes.Where(pane => pane.Target.Checked).Select(pane => pane.Service.Key).ToArray());
            if (activeTopic is null)
                unassignedDraft = draft;
            else
                drafts[activeTopic] = draft;
            foreach (var pane in panes)
            {
                if (!pane.Navigating)
                    CapturePendingThread(pane);
                pane.PendingTopic = null;
            }
            activeTopic = topic;
            var incoming = topic is null ? unassignedDraft : drafts.GetValueOrDefault(topic);
            prompt.Text = incoming?.Text ?? "";
            attachments.Clear();
            if (incoming is not null)
                attachments.AddRange(incoming.Attachments);
            RefreshAttachments();
            foreach (var pane in panes)
                pane.Target.Checked = pane.Service.SupportsBroadcast && IsPlatformEnabled(pane.Service) &&
                    (incoming is null || incoming.Targets.Contains(pane.Service.Key));
            if (ready)
            {
                ApplyTopic();
                if (!busy)
                    notice.Text = "";
            }
        }
        UpdateTopicHeading();
        if (refreshSidebar)
            RefreshTopicList();
        else
            topicList.Invalidate();
        UpdateNavigation();
        UpdateBranchControls();
        UpdateSendButton();
    }

    private void ApplyTopic()
    {
        foreach (var pane in panes.Where(pane => IsPlatformEnabled(pane.Service)))
            ShowBranch(pane, activeTopic?.Primary(pane.Service));
        UpdateBranchControls();
    }

    private void ShowBranch(Pane pane, TopicConversation? branch)
    {
        pane.Branch = branch;
        if (branch is { Url: null })
        {
            pane.Following = null;
            if (pane.Navigating)
                pane.View.CoreWebView2?.Stop();
            pane.SetStatus("本地记录", PaneTone.Linked);
            pane.LocalPreview.Text = ReadLocalConversation(branch);
            pane.View.Hide();
            pane.LocalPreview.Show();
            return;
        }

        pane.LocalPreview.Hide();
        pane.View.Show();
        var linked = Uri.TryCreate(branch?.Url, UriKind.Absolute, out var saved) && pane.Service.ThreadUrl(saved) is not null;
        FollowTopicRoute(pane, linked ? saved! : pane.Service.Home, linked);
    }

    private string ReadLocalConversation(TopicConversation branch)
    {
        try
        {
            var history = ReadHistory().Find(entry => entry.Id == branch.Id);
            return history is null ? "在历史对话中查看这条本地记录。" :
                FormatHistory(history);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return "本地历史记录暂时无法读取。";
        }
    }

    private List<HistoryEntry> ReadHistory()
    {
        var path = Path.Combine(root, "history.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(path)) ?? [] : [];
    }

    private static string FormatHistory(HistoryEntry entry) => string.Join("\n\n",
        new[] { entry.Text, entry.Notes.Length > 0 ? "本地备注 / 摘录\n" + entry.Notes : "" }
            .Where(part => part.Length > 0)).ReplaceLineEndings(Environment.NewLine);

    private void UpdateBranchControls()
    {
        conversationMenu.Visible = selected > 0;
        conversationMenu.Enabled = !busy;
        FitPlatformTabs();
    }

    private void ShowConversationMenu()
    {
        if (busy || selected == 0)
            return;

        var pane = panes[selected - 1];
        var menu = CreateWorkspaceMenu();
        menu.Items.Add(MenuCommand("新对话", "\uE710", (_, _) => ShowBranch(pane, null)));
        if (activeTopic is { } topic)
        {
            var primary = topic.Primary(pane.Service);
            var url = pane.Service.ThreadUrl(pane.View.Source);
            var current = pane.Branch is { Url: null } || pane.Navigating ? pane.Branch :
                url is null ? null : topic.ForUrl(pane.Service, url);
            if (current?.Url is not null)
            {
                var setPrimary = MenuCommand(primary?.Id == current.Id ? "当前为主对话" : "设为主对话", "\uE718",
                    (_, _) => SetPrimaryBranch(topic, current));
                setPrimary.Enabled = primary?.Id != current.Id;
                menu.Items.Add(setPrimary);
            }

            var branches = topic.Conversations.Where(entry => entry.ServiceKey == pane.Service.Key);
            if (branches.Any())
                menu.Items.Add(new ToolStripSeparator());
            foreach (var branch in branches)
            {
                var caption = ShortPromptTitle(branch.Title);
                var item = MenuCommand(branch.Id == primary?.Id ? $"{caption}（主对话）" : caption, "\uE8BD");
                item.Checked = branch.Id == current?.Id;
                item.ToolTipText = branch.Title;
                item.Click += (_, _) => ShowBranch(pane, branch);
                menu.Items.Add(item);
            }
        }
        DisposeMenuAfterClose(menu);
        menu.Show(conversationMenu, new Point(conversationMenu.Width, conversationMenu.Height), ToolStripDropDownDirection.BelowLeft);
    }

    private void SetPrimaryBranch(Topic topic, TopicConversation branch)
    {
        if (busy || activeTopic != topic)
            return;

        var original = topic.Conversations.ToList();
        topic.SetPrimary(branch);
        if (!PersistTopics())
            topic.Conversations = original;
        else
            notice.Text = $"已将「{branch.Title}」设为主对话。";
    }
}
