using System.Security;
using System.Text.RegularExpressions;

namespace YiboEcho;

internal sealed record CustomPlatform(Guid Id, string Name, string Address, string ConversationPrefix, string Composer, string Send)
{
    internal Service? ToService()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) ||
            !Uri.TryCreate(Address, UriKind.Absolute, out var url) ||
            url.Scheme != Uri.UriSchemeHttps || url.Host.Length == 0 || url.UserInfo.Length > 0)
            return null;

        var prefix = ConversationPrefix.TrimEnd('/');
        if (prefix.Length > 0 && !Regex.IsMatch(prefix, @"^(/[a-zA-Z0-9_-]+)+$"))
            return null;

        var pattern = prefix.Length == 0 ? "" : "^" + Regex.Escape(prefix) + @"/[a-zA-Z0-9_-]+/?$";
        return new Service(Name, $"custom-{Id:N}", url, pattern, Composer.Trim(), Send.Trim());
    }
}

internal sealed partial class ChatWindow
{
    private SettingsWindow? openedSettings;

    private IEnumerable<Service> RegisteredServices() =>
        Service.All.Concat(settings.AddedCatalogPlatforms.Select(PlatformCatalog.Find).OfType<Service>())
            .Concat(settings.CustomPlatforms.Select(platform => platform.ToService()).OfType<Service>())
            .DistinctBy(service => service.Key);

    private void ShowSettings(bool platformPage = false)
    {
        if (busy || IsDisposed)
            return;
        if (openedSettings is not null)
        {
            if (platformPage)
                openedSettings.ShowPlatforms();
            openedSettings.Activate();
            return;
        }

        using var window = new SettingsWindow(this, platformPage);
        openedSettings = window;
        try { window.ShowDialog(this); }
        finally { openedSettings = null; }
    }

    private async Task<string?> AddCustomPlatformAsync(CustomPlatform config)
    {
        var service = config.ToService();
        if (service is null)
            return "请填写有效的 HTTPS 网页地址和对话路径。";
        if (panes.Any(pane => pane.Service.Home == service.Home ||
            pane.Service.Name.Equals(service.Name, StringComparison.CurrentCultureIgnoreCase)))
            return "已有同名平台或同一网页地址。";

        return await AddConfiguredPlatformAsync(service, () => settings.CustomPlatforms.Add(config),
            () => settings.CustomPlatforms.Remove(config));
    }

    private Pane? FindCatalogPane(Service service)
    {
        return panes.Find(pane => pane.Service.Key == service.Key) ??
            panes.Find(pane => pane.Service.Key.StartsWith("custom-", StringComparison.Ordinal) && pane.Service.Owns(service.Home));
    }

    private async Task<string?> EnableCatalogPlatformAsync(Service service)
    {
        if (FindCatalogPane(service) is { } existing)
            return IsPlatformEnabled(existing.Service) || await SetPlatformEnabledAsync(existing, true)
                ? null : notice.Text;

        return await AddConfiguredPlatformAsync(service, () => settings.AddedCatalogPlatforms.Add(service.Key),
            () => settings.AddedCatalogPlatforms.Remove(service.Key));
    }

    private async Task<string?> AddConfiguredPlatformAsync(Service service, Action storePlatform, Action undoStore)
    {
        if (!settingsAvailable || busy)
            return "工作区设置暂时无法写入。";

        var oldEnabled = settings.EnabledPlatforms;
        settings.EnabledPlatforms = [.. panes.Where(pane => IsPlatformEnabled(pane.Service)).Select(pane => pane.Service.Key), service.Key];
        storePlatform();
        if (!PersistWorkspaceSettings())
        {
            undoStore();
            settings.EnabledPlatforms = oldEnabled;
            return notice.Text;
        }

        var added = AddPlatformPane(service);
        RefreshPlatformUi();
        if (environment is not null)
        {
            await EnsurePaneAsync(added);
            if (IsDisposed)
                return null;
            ShowBranch(added, activeTopic?.Primary(service));
        }
        return null;
    }

    private string? SaveDesktopPreferences(bool startAtSignIn, DesktopPreferences preferences)
    {
        if (!settingsAvailable)
            return "工作区设置暂时无法写入。";

        try
        {
            var oldCommand = WindowsStartup.Read();
            var command = startAtSignIn ? WindowsStartup.CommandFor(Application.ExecutablePath) : null;
            var oldPreferences = settings.Desktop;
            if (oldCommand != command)
                WindowsStartup.Write(command);
            settings.Desktop = preferences;
            if (PersistWorkspaceSettings())
                return null;

            settings.Desktop = oldPreferences;
            if (oldCommand != command)
                WindowsStartup.Write(oldCommand);
            return notice.Text;
        }
        catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException or InvalidOperationException)
        {
            return $"无法保存 Windows 启动设置 · {ex.Message}";
        }
    }

    private sealed partial class SettingsWindow : Form
    {
        private readonly ChatWindow owner;
        private readonly TabControl tabs = new() { Dock = DockStyle.Fill, ItemSize = new Size(82, ControlHeight) };
        private readonly ListView aiList = new() { Dock = DockStyle.Fill, View = System.Windows.Forms.View.Details,
            FullRowSelect = true, MultiSelect = false, HideSelection = false, ShowItemToolTips = true };
        private readonly Button toggle = ButtonFor("启用 / 停用", 111);
        private readonly Button addPlatform = ButtonFor("＋ 添加 AI", 116, primary: true);
        private readonly Label aiStatus = new() { Dock = DockStyle.Fill, ForeColor = RailColor, AutoEllipsis = true };
        private bool changingPlatforms;

        internal SettingsWindow(ChatWindow owner, bool platformPage)
        {
            this.owner = owner;
            Text = "设置 · 回响";
            Font = owner.Font;
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            Icon = owner.Icon;
            BackColor = Paper;
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(675, 540);
            MinimumSize = new Size(595, 480);
            Controls.Add(tabs);
            tabs.TabPages.Add(new TabPage("常规") { BackColor = Paper });
            tabs.TabPages.Add(new TabPage("AI 平台") { BackColor = Paper });
            tabs.TabPages[0].Controls.Add(BuildGeneral());
            tabs.TabPages[1].Controls.Add(BuildPlatforms());
            ResumeLayout(performLayout: true);
            if (platformPage)
                ShowPlatforms();
        }

        internal void ShowPlatforms() => tabs.SelectedIndex = 1;

        private Control BuildGeneral()
        {
            var layout = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill,
                Padding = new Padding(18, 16, 18, 10), AutoScroll = true };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 143));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var i = 0; i < 5; i++)
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlRowHeight));
            var start = new WorkspaceToggle { Text = "登录 Windows 时启动回响", AutoSize = true,
                Anchor = AnchorStyles.Left, Cursor = Cursors.Hand };
            var inTray = new WorkspaceToggle { Text = "启动后隐藏到托盘", Checked = owner.settings.Desktop.StartInTray,
                AutoSize = true, Anchor = AnchorStyles.Left, Cursor = Cursors.Hand };
            var minimize = Choice("保留在任务栏", "隐藏到托盘");
            var close = Choice("退出回响", "隐藏到托盘");
            minimize.SelectedIndex = owner.settings.Desktop.MinimizeToTray ? 1 : 0;
            close.SelectedIndex = owner.settings.Desktop.CloseToTray ? 1 : 0;
            var status = new Label { Text = "托盘图标可打开回响、进入设置或退出。", AutoSize = true,
                ForeColor = RailColor, Margin = new Padding(0, 8, 0, 0) };
            try { start.Checked = WindowsStartup.Read() is not null; }
            catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
            {
                start.Enabled = false;
                status.Text = "当前无法读取 Windows 启动项。";
            }
            inTray.Enabled = start.Checked && start.Enabled;
            start.CheckedChanged += (_, _) => inTray.Enabled = start.Checked && start.Enabled;
            var save = ButtonFor("保存设置", 113, primary: true);
            save.Anchor = AnchorStyles.Left;
            save.Enabled = owner.settingsAvailable && start.Enabled;
            save.Click += (_, _) =>
            {
                var options = new DesktopPreferences(minimize.SelectedIndex == 1, close.SelectedIndex == 1,
                    start.Checked && inTray.Checked);
                status.Text = owner.SaveDesktopPreferences(start.Checked, options) ?? "设置已保存。";
            };
            void Row(int row, string label, Control control)
            {
                layout.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                    ForeColor = RailColor }, 0, row);
                layout.Controls.Add(control, 1, row);
            }
            Row(0, "开机启动", start);
            Row(1, "启动方式", inTray);
            Row(2, "最小化窗口", minimize);
            Row(3, "关闭窗口", close);
            layout.Controls.Add(save, 1, 4);
            layout.Controls.Add(status, 0, 5);
            layout.SetColumnSpan(status, 2);
            return layout;
        }

        private static ComboBox Choice(params string[] options)
        {
            var box = new ComboBox { Width = 225, Anchor = AnchorStyles.Left, DropDownStyle = ComboBoxStyle.DropDownList };
            StyleChoice(box);
            box.Items.AddRange(options);
            return box;
        }

        private Control BuildPlatforms()
        {
            var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill,
                Padding = new Padding(16, 14, 16, 10) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlRowHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            aiList.Columns.Add("名称", 122);
            aiList.Columns.Add("网页", 190);
            aiList.Columns.Add("状态", 78);
            aiList.Columns.Add("聊天方式", 106);
            aiList.SelectedIndexChanged += (_, _) => RefreshButtons();
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false,
                Margin = Padding.Empty, Padding = new Padding(0, ControlGap, 0, 0) };
            actions.Controls.AddRange([addPlatform, toggle]);
            layout.Controls.Add(aiList, 0, 0);
            layout.Controls.Add(actions, 0, 1);
            layout.Controls.Add(aiStatus, 0, 2);
            addPlatform.Click += async (_, _) => await OpenPlatformCatalogAsync();
            toggle.Click += async (_, _) =>
            {
                if (aiList.SelectedItems.Count != 1 || aiList.SelectedItems[0].Tag is not Pane pane)
                    return;
                changingPlatforms = true;
                RefreshButtons();
                try
                {
                    var enabled = !owner.IsPlatformEnabled(pane.Service);
                    aiStatus.Text = await owner.SetPlatformEnabledAsync(pane, enabled)
                        ? enabled ? "平台已启用。" : "平台已停用。"
                        : owner.notice.Text;
                }
                finally
                {
                    changingPlatforms = false;
                    if (!IsDisposed)
                        FillPlatforms(pane.Service.Key);
                }
            };
            FillPlatforms();
            return layout;
        }

        private void RefreshButtons()
        {
            addPlatform.Enabled = owner.settingsAvailable && !changingPlatforms;
            var pane = aiList.SelectedItems.Count == 1 ? aiList.SelectedItems[0].Tag as Pane : null;
            toggle.Enabled = pane is not null && owner.settingsAvailable && !changingPlatforms;
            toggle.Text = pane is null ? "启用 / 停用" : owner.IsPlatformEnabled(pane.Service) ? "停用" : "启用";
        }

        private void FillPlatforms(string? selectedKey = null)
        {
            aiList.BeginUpdate();
            try
            {
                aiList.Items.Clear();
                foreach (var pane in owner.panes)
                {
                    var service = pane.Service;
                    var row = new ListViewItem([service.Name, service.Home.Authority,
                        owner.IsPlatformEnabled(service) ? "已启用" : "已停用", service.SupportsBroadcast ? "网页 · 群发" : "网页聊天"])
                        { Tag = pane, ToolTipText = service.Home.AbsoluteUri };
                    aiList.Items.Add(row);
                    if (service.Key == selectedKey)
                        row.Selected = true;
                }
            }
            finally
            {
                aiList.EndUpdate();
            }
            RefreshButtons();
        }

        private async Task AddCustomAsync()
        {
            var item = PromptPlatform();
            if (item is null)
                return;
            changingPlatforms = true;
            RefreshButtons();
            try
            {
                aiStatus.Text = await owner.AddCustomPlatformAsync(item) ?? "AI 已加入工作区。";
            }
            finally
            {
                changingPlatforms = false;
                if (!IsDisposed)
                    FillPlatforms(item.ToService()?.Key);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (changingPlatforms && e.CloseReason == CloseReason.UserClosing)
                e.Cancel = true;
        }

        private CustomPlatform? PromptPlatform()
        {
            using var dialog = new Form { Text = "自定义网站", StartPosition = FormStartPosition.CenterParent,
                Font = Font, BackColor = Paper, ClientSize = new Size(583, 365), MinimumSize = new Size(550, 395) };
            dialog.SuspendLayout();
            dialog.AutoScaleMode = AutoScaleMode.Dpi;
            dialog.AutoScaleDimensions = new SizeF(96, 96);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 8,
                Padding = new Padding(14), AutoScroll = true };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var i = 0; i < 8; i++)
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlRowHeight));
            TextBox Input(string hint, int max = 300) => new()
            {
                PlaceholderText = hint, MaxLength = max, Anchor = AnchorStyles.Left | AnchorStyles.Right
            };
            var title = Input("例如 我的 AI", 36);
            var address = Input("https://…", 1024);
            var prefix = Input("例如 /chat（可选）", 120);
            var composer = Input("例如 textarea");
            var sendButton = Input("例如 button[type=submit]");
            var advanced = new WorkspaceToggle { Text = "配置网页群发", AutoSize = true, Anchor = AnchorStyles.Left, Cursor = Cursors.Hand };
            composer.Enabled = sendButton.Enabled = false;
            advanced.CheckedChanged += (_, _) => composer.Enabled = sendButton.Enabled = advanced.Checked;
            var notice = new Label { AutoSize = true, ForeColor = RailColor, Anchor = AnchorStyles.Left };
            var add = ButtonFor("添加到工作区", 132, primary: true);
            add.Anchor = AnchorStyles.Right;
            CustomPlatform? result = null;
            add.Click += (_, _) =>
            {
                if (advanced.Checked && (string.IsNullOrWhiteSpace(composer.Text) || string.IsNullOrWhiteSpace(sendButton.Text)))
                {
                    notice.Text = "启用群发时，请填写两个 CSS 选择器。";
                    return;
                }

                var item = new CustomPlatform(Guid.NewGuid(), title.Text.Trim(), address.Text.Trim(), prefix.Text.Trim(),
                    advanced.Checked ? composer.Text.Trim() : "", advanced.Checked ? sendButton.Text.Trim() : "");
                if (item.ToService() is null)
                {
                    notice.Text = "请检查名称、HTTPS 地址和对话路径前缀。";
                    return;
                }
                result = item;
                dialog.DialogResult = DialogResult.OK;
            };
            void Row(int row, string label, TextBox input)
            {
                layout.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                    ForeColor = RailColor }, 0, row);
                input.AccessibleName = label;
                var field = TextField(input);
                field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                field.Margin = Padding.Empty;
                layout.Controls.Add(field, 1, row);
            }
            Row(0, "平台名称", title);
            Row(1, "聊天网址", address);
            Row(2, "对话路径前缀", prefix);
            layout.Controls.Add(advanced, 1, 3);
            Row(4, "输入框选择器", composer);
            Row(5, "发送按钮选择器", sendButton);
            layout.Controls.Add(notice, 0, 6);
            layout.SetColumnSpan(notice, 2);
            layout.Controls.Add(add, 1, 7);
            dialog.Controls.Add(layout);
            dialog.AcceptButton = add;
            dialog.ResumeLayout(performLayout: true);
            return dialog.ShowDialog(this) == DialogResult.OK ? result : null;
        }
    }
}

