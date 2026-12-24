namespace YiboEcho;

internal sealed partial class ChatWindow
{
    private sealed partial class SettingsWindow
    {
        private async Task OpenPlatformCatalogAsync()
        {
            using var catalog = new CatalogWindow(owner);
            var result = catalog.ShowDialog(this);
            FillPlatforms(catalog.LastEnabledKey);
            if (catalog.LastEnabledKey is not null)
            {
                aiStatus.Text = "平台已加入工作区。";
                if (owner.selected != 0)
                {
                    var index = owner.panes.FindIndex(pane => pane.Service.Key == catalog.LastEnabledKey);
                    if (index >= 0)
                    {
                        owner.selected = index + 1;
                        owner.RefreshPlatformUi();
                    }
                }
            }
            if (result == DialogResult.Retry)
                await AddCustomAsync();
        }
    }

    private sealed class CatalogWindow : Form
    {
        private readonly ChatWindow owner;
        private readonly Label status = new()
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, ForeColor = RailColor
        };
        private readonly Dictionary<DesktopButton, Service> actions = [];
        private readonly Button custom = ButtonFor("自定义网站…", 126);
        private readonly Button done = ButtonFor("完成", 84);
        private bool loading;
        internal string? LastEnabledKey { get; private set; }

        internal CatalogWindow(ChatWindow owner)
        {
            this.owner = owner;
            Text = "添加 AI";
            Font = owner.Font;
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            BackColor = Paper;
            Icon = owner.Icon;
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(625, 610);
            MinimumSize = new Size(520, 470);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(14) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlRowHeight));
            var tabs = new TabControl { Dock = DockStyle.Fill, ItemSize = new Size(82, ControlHeight) };
            tabs.TabPages.Add(BuildRegion("国内", domestic: true));
            tabs.TabPages.Add(BuildRegion("国际", domestic: false));
            layout.Controls.Add(tabs, 0, 0);
            layout.Controls.Add(status, 0, 1);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            custom.Anchor = AnchorStyles.Left;
            custom.Click += (_, _) => DialogResult = DialogResult.Retry;
            done.Anchor = AnchorStyles.Right;
            done.Margin = Padding.Empty;
            done.DialogResult = DialogResult.OK;
            footer.Controls.Add(custom, 0, 0);
            footer.Controls.Add(done, 1, 0);
            layout.Controls.Add(footer, 0, 2);
            Controls.Add(layout);
            CancelButton = done;
            ActiveControl = tabs;
            UpdateButtons();
            ResumeLayout(performLayout: true);
        }

        private TabPage BuildRegion(string label, bool domestic)
        {
            var tab = new TabPage(label) { BackColor = Paper, Padding = new Padding(4) };
            var rows = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                Padding = new Padding(5)
            };
            foreach (var entry in PlatformCatalog.Entries.Where(item => item.Domestic == domestic))
            {
                var service = entry.Service;
                var row = new TableLayoutPanel
                {
                    ColumnCount = 2, RowCount = 1, Height = 54, BackColor = Color.White,
                    Padding = new Padding(8, 1, 8, 1), Margin = new Padding(0, 0, 0, 4)
                };
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                var identity = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
                identity.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                identity.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
                identity.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
                identity.Controls.Add(new Label
                {
                    Text = service.Name, Dock = DockStyle.Fill, AutoEllipsis = true,
                    TextAlign = ContentAlignment.BottomLeft, ForeColor = RailColor, Margin = Padding.Empty
                }, 0, 0);
                identity.Controls.Add(new Label
                {
                    Text = service.Home.Host + (service.SupportsBroadcast ? " · 支持群发" : " · 官网聊天"),
                    Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
                    ForeColor = MutedInk, Margin = Padding.Empty
                }, 0, 1);
                var action = ButtonFor("添加", 95, primary: true);
                action.Anchor = AnchorStyles.None;
                action.Margin = new Padding(4, 0, 0, 0);
                action.AccessibleName = $"添加或启用 {service.Name}";
                action.Click += async (_, _) => await EnableAsync(service);
                actions.Add(action, service);
                row.Controls.Add(identity, 0, 0);
                row.Controls.Add(action, 1, 0);
                rows.Controls.Add(row);
            }
            rows.Resize += (_, _) =>
            {
                var width = Math.Max(0, rows.ClientSize.Width - rows.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
                foreach (Control row in rows.Controls)
                    row.Width = width;
            };
            tab.Controls.Add(rows);
            return tab;
        }

        private void UpdateButtons()
        {
            foreach (var (button, service) in actions)
            {
                var pane = owner.FindCatalogPane(service);
                var enabled = pane is not null && owner.IsPlatformEnabled(pane.Service);
                button.Text = enabled ? "已启用" : pane is null ? "添加" : "启用";
                button.Enabled = !enabled && !loading && owner.settingsAvailable;
                button.BackColor = enabled ? SoftButton : Accent;
                button.ForeColor = enabled ? RailColor : Color.White;
            }
            custom.Enabled = !loading && owner.settingsAvailable;
            done.Enabled = !loading;
        }

        private async Task EnableAsync(Service service)
        {
            if (loading)
                return;
            loading = true;
            UpdateButtons();
            status.Text = $"正在打开 {service.Name}…";
            try
            {
                var error = await owner.EnableCatalogPlatformAsync(service);
                status.Text = error ?? $"{service.Name} 已加入工作区。";
                if (error is null)
                    LastEnabledKey = owner.FindCatalogPane(service)?.Service.Key;
            }
            finally
            {
                loading = false;
                if (!IsDisposed)
                    UpdateButtons();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (loading && e.CloseReason == CloseReason.UserClosing)
                e.Cancel = true;
        }
    }
}

