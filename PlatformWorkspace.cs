using System.Text.Json;

namespace YiboEcho;

internal sealed class WorkspaceSettings
{
    public List<string>? EnabledPlatforms { get; set; }
    public List<string> AddedCatalogPlatforms { get; set; } = [];
    public List<TopicFolder> Folders { get; set; } = [];
    public List<CustomPlatform> CustomPlatforms { get; set; } = [];
    public DesktopPreferences Desktop { get; set; } = new();
    public bool CtrlEnterToSend { get; set; }
}

internal sealed class TopicFolder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public override string ToString() => Name;
}

internal sealed record ComparisonLayout(Rectangle[] Panes, int Height)
{
    internal const int MinimumPaneWidth = 241;
    internal const int MinimumWrappedHeight = 278;
    internal const int Gap = 13;

    internal static double ReaderZoom(int paneWidth, int deviceDpi) =>
        Math.Round(Math.Clamp(paneWidth / (350.0 * deviceDpi / 96), 0.78, 1.0), 2);

    internal static ComparisonLayout Measure(int count, int width, int height, int minimumWidth, int minimumRowHeight, int gap)
    {
        if (count == 0)
            return new([], 0);

        var columns = Math.Min(count, Math.Max(1, (width + gap) / (minimumWidth + gap)));
        var rows = (count + columns - 1) / columns;
        var rowHeight = rows == 1 ? height : Math.Max(minimumRowHeight, (height - (rows - 1) * gap) / rows);
        var bounds = new Rectangle[count];
        var remaining = Math.Max(0, width - (columns - 1) * gap);
        for (var row = 0; row < rows; row++)
        {
            var start = row * columns;
            var items = Math.Min(columns, count - start);
            for (var column = 0; column < items; column++)
            {
                var x = remaining * column / columns;
                var right = remaining * (column + 1) / columns;
                bounds[start + column] = new Rectangle(x + column * gap, row * (rowHeight + gap), right - x, rowHeight);
            }
        }
        return new(bounds, rows * rowHeight + (rows - 1) * gap);
    }
}

internal sealed partial class ChatWindow
{
    private WorkspaceSettings settings = new();
    private bool settingsAvailable = true;
    private bool arrangingPanes;
    private readonly Button platformManager = ButtonFor("平台管理", 90);
    private Form? platformMenu;
    private readonly Panel emptyWorkspace = new() { Dock = DockStyle.Fill, BackColor = Paper, Visible = false };

    private void LoadWorkspaceSettings()
    {
        var path = Path.Combine(root, "workspace.json");
        try
        {
            if (File.Exists(path))
                settings = JsonSerializer.Deserialize<WorkspaceSettings>(File.ReadAllText(path)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            settingsAvailable = false;
        }
    }

    private bool PersistWorkspaceSettings()
    {
        try
        {
            var path = Path.Combine(root, "workspace.json");
            var staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staged, JsonSerializer.Serialize(settings));
            File.Move(staged, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notice.Text = $"工作区设置保存失败 · {ex.Message}";
            return false;
        }
    }

    private bool IsPlatformEnabled(Service service) =>
        settings.EnabledPlatforms?.Contains(service.Key, StringComparer.Ordinal) ?? true;

    private Control BuildEmptyWorkspace()
    {
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 54));
        content.Controls.Add(new Label { Text = "选择要显示的平台", Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter, ForeColor = RailColor, Font = new Font(Font.FontFamily, 15) }, 0, 1);
        var choose = ButtonFor("平台管理", 118, primary: true);
        choose.Anchor = AnchorStyles.None;
        choose.Click += (_, _) => ShowPlatformMenu(choose);
        content.Controls.Add(choose, 0, 2);
        emptyWorkspace.Controls.Add(content);
        return emptyWorkspace;
    }

    private void ShowPlatformMenu(Control anchor)
    {
        if (platformMenu is { Visible: true } open)
        {
            open.Close();
            return;
        }
        if (!ready || busy || !settingsAvailable)
            return;

        var popup = new PlatformMenuWindow(this, anchor);
        platformMenu = popup;
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.White,
            Padding = new Padding(12, 8, 9, 6), AutoScroll = true };
        var rowWidth = LogicalToDeviceUnits(181);
        var rowHeight = LogicalToDeviceUnits(ControlHeight);
        var rowMargin = new Padding(0, 0, 0, LogicalToDeviceUnits(ControlGap));
        panel.Controls.Add(new Label { Text = "显示在工作区", Width = rowWidth, Height = LogicalToDeviceUnits(25),
            Margin = rowMargin, TextAlign = ContentAlignment.MiddleLeft, ForeColor = RailColor });
        var manage = ButtonFor("添加或管理 AI", 176);
        manage.Size = new Size(rowWidth, rowHeight);
        manage.Margin = rowMargin;
        manage.Click += (_, _) =>
        {
            popup.Close();
            BeginInvoke(() => ShowSettings(platformPage: true));
        };
        panel.Controls.Add(manage);
        foreach (var pane in panes)
        {
            var option = new WorkspaceToggle { Text = pane.Service.Name, Width = rowWidth, Height = rowHeight,
                Margin = rowMargin, Checked = IsPlatformEnabled(pane.Service), Cursor = Cursors.Hand };
            option.CheckedChanged += async (_, _) =>
            {
                if (option.Checked == IsPlatformEnabled(pane.Service))
                    return;
                if (!await SetPlatformEnabledAsync(pane, option.Checked) && !option.IsDisposed)
                    option.Checked = IsPlatformEnabled(pane.Service);
            };
            panel.Controls.Add(option);
        }

        popup.Controls.Add(panel);
        popup.FormClosed += (_, _) => platformMenu = null;
        popup.Show(this);
        popup.Activate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && platformMenu is { Visible: true } open)
        {
            open.Close();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private sealed class PlatformMenuWindow : Form
    {
        private readonly Control anchor;
        private readonly Form owner;
        private readonly System.Windows.Forms.Timer closeWhenInactive = new() { Interval = 125 };

        internal PlatformMenuWindow(ChatWindow owner, Control anchor)
        {
            this.owner = owner;
            this.anchor = anchor;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Font = owner.Font;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Hairline;
            Padding = new Padding(1);
            Text = "平台管理";
            AccessibleName = Text;
            var bounds = anchor.RectangleToScreen(anchor.ClientRectangle);
            var screen = Screen.FromControl(anchor).WorkingArea;
            var width = owner.LogicalToDeviceUnits(230);
            var height = Math.Min(screen.Height, owner.LogicalToDeviceUnits(Math.Min(328, 86 + owner.panes.Count * (ControlHeight + ControlGap))));
            var x = Math.Clamp(bounds.Right - width, screen.Left, Math.Max(screen.Left, screen.Right - width));
            var below = bounds.Bottom + owner.LogicalToDeviceUnits(4);
            var y = below + height <= screen.Bottom ? below : Math.Max(screen.Top, bounds.Top - height);
            Bounds = new Rectangle(x, y, width, height);
            owner.LocationChanged += CloseOnOwnerLayout;
            owner.SizeChanged += CloseOnOwnerLayout;
            closeWhenInactive.Tick += (_, _) =>
            {
                // Windows activates the owner before delivering an anchor click.
                if (ActiveForm == owner && anchor.RectangleToScreen(anchor.ClientRectangle).Contains(Cursor.Position))
                    return;
                Close();
            };
        }

        private void CloseOnOwnerLayout(object? sender, EventArgs args) => Close();

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (Visible && !IsDisposed && !Disposing)
                closeWhenInactive.Start();
        }

        protected override void OnActivated(EventArgs e)
        {
            closeWhenInactive.Stop();
            base.OnActivated(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData != Keys.Escape)
                return base.ProcessCmdKey(ref msg, keyData);
            Close();
            anchor.Focus();
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                owner.LocationChanged -= CloseOnOwnerLayout;
                owner.SizeChanged -= CloseOnOwnerLayout;
                closeWhenInactive.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private async Task<bool> SetPlatformEnabledAsync(Pane pane, bool enabled)
    {
        if (!settingsAvailable || busy)
            return false;

        var original = settings.EnabledPlatforms;
        var keys = original?.ToList() ?? panes.Select(item => item.Service.Key).ToList();
        if (enabled)
            keys.Add(pane.Service.Key);
        else
            keys.Remove(pane.Service.Key);
        settings.EnabledPlatforms = keys.Distinct(StringComparer.Ordinal).ToList();
        if (!PersistWorkspaceSettings())
        {
            settings.EnabledPlatforms = original;
            return false;
        }

        pane.Target.Checked = enabled && pane.Service.SupportsBroadcast;
        if (selected > 0 && !IsPlatformEnabled(panes[selected - 1].Service))
            selected = 0;
        RefreshPlatformUi();
        if (enabled && environment is not null)
        {
            await EnsurePaneAsync(pane);
            if (IsDisposed)
                return true;

            if (IsPlatformEnabled(pane.Service))
                ShowBranch(pane, activeTopic?.Primary(pane.Service));
            UpdateSendButton();
        }
        return true;
    }

    private Task EnsurePaneAsync(Pane pane)
    {
        if (pane.Initialization is { IsCompleted: false } || pane.View.CoreWebView2 is not null)
            return pane.Initialization ?? Task.CompletedTask;
        return pane.Initialization = InitializePaneAsync(pane);
    }

    private void RefreshPlatformUi()
    {
        foreach (var pane in panes)
            pane.FooterItem.Visible = IsPlatformEnabled(pane.Service);
        UpdateNavigation();
        UpdateBranchControls();
        ArrangePanes();
        ArrangeRecipients();
        UpdateSendButton();
    }

    internal static int RecipientRows(int width, IEnumerable<int> widths)
    {
        var rows = 1;
        var used = 0;
        foreach (var entry in widths)
        {
            if (used > 0 && used + entry > width)
            {
                rows++;
                used = 0;
            }
            used += Math.Min(width, entry);
        }
        return rows;
    }

    private void ArrangeRecipients()
    {
        if (sizingRecipients || recipients.Parent is not { ClientSize.Width: > 0 } footerRow)
            return;
        sizingRecipients = true;
        try
        {
            // Recipients take what they need on the left; the status text fills the gap before the actions.
            var actionWidth = composerActions is { } bar ? bar.Width + bar.Margin.Horizontal : 0;
            var minimumStatus = notice.Text.Length > 0 ? LogicalToDeviceUnits(120) : 0;
            var available = Math.Max(LogicalToDeviceUnits(120),
                footerRow.ClientSize.Width - footerRow.Padding.Horizontal - actionWidth - minimumStatus);
            var items = panes.Where(pane => IsPlatformEnabled(pane.Service)).Select(pane => pane.FooterItem)
                .Prepend(recipientCaption).ToArray();
            var maxItemWidth = Math.Max(1, available - LogicalToDeviceUnits(18));
            foreach (var item in items.Skip(1))
            {
                item.MaximumSize = new Size(maxItemWidth, 0);
                item.Margin = new Padding(0, 0, ControlGap, ControlGap);
            }
            recipientCaption.MinimumSize = new Size(0, LogicalToDeviceUnits(ControlHeight));
            recipientCaption.Width = Math.Max(LogicalToDeviceUnits(48),
                TextRenderer.MeasureText(recipientCaption.Text, recipientCaption.Font).Width + LogicalToDeviceUnits(4));
            var widths = items.Select(item => (item == recipientCaption ? item.Width :
                Math.Min(maxItemWidth, item.GetPreferredSize(Size.Empty).Width)) + item.Margin.Horizontal).ToArray();
            var rowHeight = Math.Max(LogicalToDeviceUnits(ControlHeight + ControlGap),
                items.Select(item => item.GetPreferredSize(Size.Empty).Height + item.Margin.Vertical).DefaultIfEmpty(0).Max());
            var rows = Math.Min(RecipientRows(available, widths), ClientSize.Height >= LogicalToDeviceUnits(690) ? 3 : 2);
            var used = rows == 1 ? widths.Sum() : available;
            recipients.Width = Math.Min(available, used + LogicalToDeviceUnits(2));
            recipients.AutoScroll = RecipientRows(available, widths) > rows;
            recipientLayoutRow.Height = rows * rowHeight + LogicalToDeviceUnits(6);
            UpdateComposerHeight();
        }
        finally
        {
            sizingRecipients = false;
        }
    }

    private void UpdateSendButton()
    {
        var count = panes.Count(pane => IsPlatformEnabled(pane.Service) && pane.Service.SupportsBroadcast && pane.Target.Checked);
        send.Text = count > 0 ? $"发送给 {count} 个平台" : "发送";
        send.Enabled = ready && !busy && topicStorageAvailable && count > 0 && activeTopic?.ArchivedAt is null;
        sendOptions.Enabled = !busy;
        platformManager.Enabled = ready && !busy && settingsAvailable;
        addAttachment.Enabled = !busy && topicStorageAvailable && activeTopic?.ArchivedAt is null;
        attachmentStrip.Enabled = !busy;
        platformPicker.Enabled = !busy;
        websiteSidebars.Enabled = !busy;
    }

    private void ArrangePanes()
    {
        if (arrangingPanes || panes.Count == 0)
            return;

        arrangingPanes = true;
        comparisonViewport.SuspendLayout();
        workspace.SuspendLayout();
        try
        {
            var shown = panes.Where((pane, index) =>
                IsPlatformEnabled(pane.Service) && (selected == 0 || selected == index + 1)).ToArray();
            var height = comparisonViewport.ClientSize.Height;
            var width = comparisonViewport.ClientSize.Width;
            var gap = LogicalToDeviceUnits(ComparisonLayout.Gap);
            var minimumWidth = LogicalToDeviceUnits(ComparisonLayout.MinimumPaneWidth);
            var minimumHeight = LogicalToDeviceUnits(ComparisonLayout.MinimumWrappedHeight);
            var layout = ComparisonLayout.Measure(shown.Length, width, height, minimumWidth, minimumHeight, gap);
            var overflow = height > 0 && layout.Height > height;
            if (overflow)
                layout = ComparisonLayout.Measure(shown.Length, Math.Max(0, width - comparisonScroll.Width),
                    height, minimumWidth, minimumHeight, gap);
            var scrollTop = overflow ? Math.Min(comparisonScroll.Value, Math.Max(0, layout.Height - height)) : 0;
            comparisonScroll.Value = 0;
            comparisonScroll.Maximum = Math.Max(0, layout.Height - 1);
            comparisonScroll.LargeChange = Math.Max(1, height);
            comparisonScroll.SmallChange = LogicalToDeviceUnits(42);
            comparisonScroll.Value = scrollTop;
            comparisonScroll.Visible = overflow;
            foreach (var pane in panes)
                if (!shown.Contains(pane))
                    pane.Card.Hide();
            for (var i = 0; i < shown.Length; i++)
            {
                var bounds = layout.Panes[i];
                bounds.Offset(0, -scrollTop);
                shown[i].Card.Bounds = bounds;
                shown[i].ApplyReaderZoom(ComparisonLayout.ReaderZoom(bounds.Width, DeviceDpi));
                shown[i].Card.Show();
            }
            emptyWorkspace.Visible = shown.Length == 0;
            if (emptyWorkspace.Visible)
                emptyWorkspace.BringToFront();
        }
        finally
        {
            workspace.ResumeLayout();
            comparisonViewport.ResumeLayout();
            arrangingPanes = false;
        }
    }

    private void ScrollComparison(int delta)
    {
        if (!comparisonScroll.Visible || delta == 0)
            return;
        var limit = Math.Max(0, comparisonScroll.Maximum - comparisonScroll.LargeChange + 1);
        comparisonScroll.Value = Math.Clamp(comparisonScroll.Value - Math.Sign(delta) * comparisonScroll.SmallChange, 0, limit);
    }
}

