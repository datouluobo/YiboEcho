using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace YiboEcho;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var probeFile = args.Length == 2 && args[0] == "--probe" ? Path.GetFullPath(args[1]) : null;
        if (probeFile is not null)
        {
            Application.Run(new ChatWindow(probeFile));
            return;
        }

        var fromStartup = args.Contains("--startup", StringComparer.Ordinal);
        using var guard = new Mutex(false, @"Local\YiboEcho.Desktop.Instance");
        using var reopen = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\YiboEcho.Desktop.Show");
        if (!TryAcquireInstance(guard, 0))
        {
            if (fromStartup)
                return;
            reopen.Set();
            // A launch concurrent with shutdown can take over once the old window is gone.
            if (!TryAcquireInstance(guard, 800))
                return;
        }

        try
        {
            using var main = new ChatWindow(null);
            main.InstallTray(fromStartup);
            using var timer = new System.Windows.Forms.Timer { Interval = 150 };
            timer.Tick += (_, _) =>
            {
                if (reopen.WaitOne(0))
                    main.RestoreFromTray();
            };
            timer.Start();
            Application.Run(main);
        }
        finally
        {
            guard.ReleaseMutex();
        }
    }

    private static bool TryAcquireInstance(Mutex guard, int milliseconds)
    {
        try { return guard.WaitOne(milliseconds); }
        catch (AbandonedMutexException) { return true; }
    }
}

internal sealed record Service(string Name, string Key, Uri Home, string ThreadPattern,
    string Composer, string Send)
{
    internal static readonly Service[] All =
    [
        new("ChatGPT", "chatgpt", new("https://chatgpt.com/"),
            @"^/(g/[\w-]+/)?c/[\w-]+/?$",
            "#prompt-textarea[contenteditable='true'],textarea#prompt-textarea,textarea#mobile-composer-prompt," +
            "[data-composer-body] [data-composer-markdown][role='textbox'][contenteditable='true']," +
            "form [role='textbox'][contenteditable='true'][aria-label='询问 ChatGPT']," +
            "form [role='textbox'][contenteditable='true'][aria-label='Ask ChatGPT' i]",
            "button[data-testid='send-button'],button[aria-label='Send message' i],button[aria-label='发送消息']," +
            "form[data-thread-find-composer] button:is([aria-label='发送'],[aria-label='发送提示']," +
            "[aria-label='Send prompt' i],[aria-label='Send' i])," +
            "form button[type='submit'][aria-label='发送'],form button[type='submit'][aria-label='Send' i]"),
        new("Gemini", "gemini", new("https://gemini.google.com/app"),
            @"^/(u/\d+/)?app/[\w-]+/?$",
            "rich-textarea .ql-editor[contenteditable='true'],textarea[aria-label='Enter a prompt here']," +
            "[data-test-id='prompt-input'][contenteditable='true']",
            "button.send-button,button[data-test-id='send-button'],button[aria-label='Send message']," +
            "button[aria-label='发送消息'],button[aria-label='发送']"),
        new("豆包", "doubao", new("https://www.doubao.com/chat/"),
            @"^/chat/[0-9]{5,}/?$",
            "[data-testid='chat_input_input'] textarea,[data-testid='chat_input_input'] [contenteditable='true'],textarea[data-testid='chat_input_input'],[contenteditable='true'][data-testid='chat_input_input']",
            "button[data-testid='chat_input_send_button'],button[data-testid='send_message_button'],button[aria-label='发送消息'],button[aria-label='发送']")
    ];

    internal bool Owns(Uri? uri) =>
        uri is { Scheme: "https", UserInfo.Length: 0 } && uri.Port == Home.Port &&
        StringComparer.OrdinalIgnoreCase.Equals(uri.Host, Home.Host);

    internal bool IsChatHome(Uri? uri) => Owns(uri) &&
        (uri!.AbsolutePath.TrimEnd('/') == Home.AbsolutePath.TrimEnd('/') ||
         (Key == "gemini" && Regex.IsMatch(uri.AbsolutePath, @"^/u/\d+/app/?$")));

    internal bool IsProvisionalThread(Uri? uri) =>
        Key == "doubao" && Owns(uri) && Regex.IsMatch(uri!.AbsolutePath, @"^/chat/local_[0-9]+/?$");

    internal bool SupportsBroadcast => Composer.Length > 0 && Send.Length > 0;

    internal bool CanCompose(Uri? uri) => SupportsBroadcast &&
        (IsChatHome(uri) || IsProvisionalThread(uri) || ThreadUrl(uri) is not null);

    internal string? ThreadUrl(Uri? uri) =>
        ThreadPattern.Length > 0 && Owns(uri) && Regex.IsMatch(uri!.AbsolutePath, ThreadPattern)
            ? uri.GetLeftPart(UriPartial.Path) : null;

    internal bool MatchesThread(Uri? saved, Uri? opened)
    {
        if (ThreadUrl(saved) is null || ThreadUrl(opened) is null)
            return false;
        string Route(Uri page) => Key == "gemini"
            ? Regex.Replace(page.AbsolutePath.TrimEnd('/'), @"^/u/\d+(?=/app/)", "")
            : page.AbsolutePath.TrimEnd('/');
        return string.Equals(Route(saved!), Route(opened!),
            Key == "deepseek" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}

internal sealed partial class ChatWindow : Form
{
    // Ink-and-paper palette: hierarchy comes from layering and weight, not hue.
    // The ink tone drives primary actions; green is kept for success states only.
    private static readonly Color RailColor = Color.FromArgb(25, 28, 34);
    private static readonly Color Accent = Color.FromArgb(34, 38, 47);
    private static readonly Color AccentHover = Color.FromArgb(54, 59, 71);
    private static readonly Color AccentPressed = Color.FromArgb(18, 20, 26);
    private static readonly Color AccentDisabled = Color.FromArgb(170, 174, 183);
    private static readonly Color Paper = Color.FromArgb(246, 246, 248);
    private static readonly Color SidebarPaper = Color.White;
    private static readonly Color Hairline = Color.FromArgb(230, 231, 235);
    private static readonly Color SoftButton = Color.FromArgb(241, 242, 245);
    private static readonly Color DisabledFill = Color.FromArgb(241, 242, 245);
    private static readonly Color SuccessInk = Color.FromArgb(22, 120, 80);
    private static readonly Color SuccessFill = Color.FromArgb(231, 245, 237);
    private readonly string root;
    private readonly string? probeFile;
    private readonly bool topicStorageAvailable;
    private readonly List<Topic> topics;
    private readonly List<Pane> panes = [];
    private readonly FlowLayoutPanel platformTabs = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        WrapContents = false, Margin = new Padding(0, 0, ControlGap, 0),
        BackColor = SoftButton };
    private readonly FlowLayoutPanel recipients = new() { Dock = DockStyle.Fill, WrapContents = true,
        AutoScroll = true, Margin = Padding.Empty };
    private readonly RowStyle composerLayoutRow = new(SizeType.Absolute, 113);
    private readonly RowStyle recipientLayoutRow = new(SizeType.Absolute, 39);
    private bool sizingRecipients;
    private readonly Panel comparisonViewport = new() { Dock = DockStyle.Fill, BackColor = Paper, Margin = Padding.Empty };
    private readonly Panel workspace = new() { Dock = DockStyle.Fill, BackColor = Paper, Margin = Padding.Empty };
    private readonly VScrollBar comparisonScroll = new() { Dock = DockStyle.Right, Visible = false,
        AccessibleName = "纵向滚动平台面板" };
    private readonly TextBox prompt = new() { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.None };
    private readonly Label notice = new() { AutoSize = true, ForeColor = MutedInk };
    private readonly Label recipientCaption = new() { Width = 47, Height = ControlHeight, Text = "发送至", ForeColor = MutedInk,
        TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, ControlGap, ControlGap) };
    private FlowLayoutPanel? composerActions;
    private TableLayoutPanel? composerPanel;
    private readonly RowStyle promptLayoutRow = new(SizeType.Absolute, 52);
    private string? noticeDetail;
    private readonly List<DesktopButton> navigationButtons = [];
    private readonly DesktopButton send = ButtonFor("发送", 147, primary: true);
    private readonly ToolTip hints = new() { ShowAlways = true, InitialDelay = 420 };
    private ColumnStyle? sidebarWidth;
    private bool sizingWindow;
    private CoreWebView2Environment? environment;
    private int selected;
    private bool ready;
    private bool busy;

    internal ChatWindow(string? probeFile)
    {
        this.probeFile = probeFile;
        root = probeFile is null
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiChatDesk")
            : Path.Combine(Path.GetDirectoryName(probeFile)!, "YiboEcho-Probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var storageError = false;
        var needsMigration = false;
        try
        {
            var path = Path.Combine(root, "topics.json");
            topics = File.Exists(path) ? JsonSerializer.Deserialize<List<Topic>>(File.ReadAllText(path)) ?? [] : [];
            foreach (var topic in topics)
                needsMigration |= topic.Migrate();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            topics = [];
            storageError = true;
        }

        topicStorageAvailable = !storageError;
        LoadWorkspaceSettings();
        Text = "回响 · YiboEcho";
        Font = new Font("Microsoft YaHei UI", 10);
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        MinimumSize = new Size(720, 580);
        Size = new Size(1360, 880);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Paper;
        BuildLayout();
        notice.Text = storageError ? "本地话题文件无法读取，已保留原文件。" :
            settingsAvailable ? "" : "平台和文件夹设置暂时无法读取。";
        if (storageError)
            topicList.Enabled = false;
        if (needsMigration && !storageError)
            SaveMigration();
        ResumeLayout(performLayout: true);
        UpdateWindowMetrics();
        ActiveControl = topicList;
        Shown += async (_, _) => await StartSitesAsync();
    }

    private void BuildLayout()
    {
        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        sidebarWidth = new ColumnStyle(SizeType.Absolute, 224);
        frame.ColumnStyles.Add(sidebarWidth);
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.Controls.Add(BuildSidebar(), 0, 0);
        Controls.Add(frame);
        frame.SizeChanged += (_, _) => UpdateWindowMetrics();

        var main = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            Margin = Padding.Empty, Padding = new Padding(20, 9, 20, 14)
        };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        main.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        main.RowStyles.Add(composerLayoutRow);
        frame.Controls.Add(main, 1, 0);
        main.Controls.Add(BuildWorkspaceHeader(), 0, 0);
        comparisonViewport.Controls.Add(workspace);
        comparisonViewport.Controls.Add(comparisonScroll);
        main.Controls.Add(comparisonViewport, 0, 1);
        comparisonViewport.Resize += (_, _) =>
        {
            ArrangePanes();
            sidebarResizeDelay.Stop();
            if (Visible && selected == 0)
                sidebarResizeDelay.Start();
        };
        sidebarResizeDelay.Tick += (_, _) =>
        {
            sidebarResizeDelay.Stop();
            if (!busy && selected == 0)
                RefreshWebsiteSidebars();
        };
        comparisonScroll.ValueChanged += (_, _) => ArrangePanes();
        workspace.MouseWheel += (_, args) => ScrollComparison(args.Delta);
        workspace.Controls.Add(BuildEmptyWorkspace());
        recipients.Controls.Add(recipientCaption);
        foreach (var service in RegisteredServices())
            AddPlatformPane(service);

        var composer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1,
            Padding = new Padding(14, 10, 12, 8), Margin = new Padding(0, 12, 0, 0),
            BackColor = Surface
        };
        RoundSurface(composer, 12, SurfaceOutline, prompt);
        // Every row is sized explicitly so the box never squeezes the prompt while the outer row is still catching up.
        composer.RowStyles.Add(attachmentLayoutRow);
        composer.RowStyles.Add(promptLayoutRow);
        composer.RowStyles.Add(recipientLayoutRow);
        composer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        composerPanel = composer;
        composer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        prompt.AccessibleName = "群发提问";
        prompt.Margin = new Padding(2, 2, 0, 4);
        prompt.BorderStyle = BorderStyle.None;
        prompt.WordWrap = true;
        prompt.KeyDown += PromptKeyDown;
        prompt.TextChanged += (_, _) => UpdateComposerHeight();
        prompt.SizeChanged += (_, _) => UpdateComposerHeight();
        prompt.GotFocus += (_, _) => composer.Invalidate();
        prompt.LostFocus += (_, _) => composer.Invalidate();
        composer.Controls.Add(attachmentStrip, 0, 0);
        composer.Controls.Add(prompt, 0, 1);
        EnableFileDrop(composer);
        EnableFileDrop(prompt);
        // Footer: recipients on the left, status in the middle, actions on the right — one row.
        var controls = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(0, 6, 0, 0) };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
        composerActions = actions;
        send.Enabled = false;
        send.AutoSize = true;
        send.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        send.MinimumSize = new Size(134, ControlHeight);
        send.Margin = Padding.Empty;
        send.Glyph = "\uE724";
        send.Click += async (_, _) => await BroadcastAsync();
        BuildSendOptions(actions);
        actions.Controls.Add(send);
        addAttachment.Click += (_, _) => ChooseAttachments();
        addAttachment.Glyph = "\uE723";
        addAttachment.Text = "";
        addAttachment.BackColor = Surface;
        addAttachment.ForeColor = MutedInk;
        addAttachment.Width = ControlHeight;
        addAttachment.MinimumSize = new Size(ControlHeight, ControlHeight);
        addAttachment.Margin = new Padding(0, 0, ControlGap, 0);
        addAttachment.AccessibleName = "添加附件";
        hints.SetToolTip(addAttachment, "添加附件 · 也可 Ctrl+V 粘贴或拖入文件");
        actions.Controls.Add(addAttachment);
        recipients.AutoScroll = false;
        recipients.Dock = DockStyle.Left;
        notice.AutoSize = false;
        notice.AutoEllipsis = true;
        notice.Dock = DockStyle.Fill;
        notice.TextAlign = ContentAlignment.MiddleLeft;
        notice.Margin = Padding.Empty;
        notice.Padding = new Padding(6, 0, 8, 0);
        notice.MaximumSize = new Size(0, ControlHeight + 6);
        notice.UseMnemonic = false;
        var hadNotice = false;
        notice.TextChanged += (_, _) =>
        {
            if (notice.Text.Length == 0)
                noticeDetail = null;
            hints.SetToolTip(notice, noticeDetail ?? notice.Text);
            if (hadNotice != notice.Text.Length > 0)
            {
                hadNotice = notice.Text.Length > 0;
                ArrangeRecipients();
            }
        };
        controls.Controls.Add(notice);
        controls.Controls.Add(recipients);
        controls.Controls.Add(actions);
        controls.SizeChanged += (_, _) => ArrangeRecipients();
        actions.SizeChanged += (_, _) => ArrangeRecipients();
        composer.Controls.Add(controls, 0, 2);
        main.Controls.Add(composer, 0, 2);
        SelectTopic(FirstOpenTopic());
        UpdateWindowMetrics();
        RefreshPlatformUi();
    }

    internal static int ResponsiveSidebarWidth(int windowWidth, int narrow, int wide) =>
        Math.Clamp((int)Math.Round(windowWidth * 0.165), narrow, wide);

    private void UpdateWindowMetrics()
    {
        if (sizingWindow || sidebarWidth is null || ClientSize.Width == 0)
            return;
        sizingWindow = true;
        try
        {
            var width = ResponsiveSidebarWidth(ClientSize.Width, LogicalToDeviceUnits(146), LogicalToDeviceUnits(238));
            if (sidebarWidth.Width != width)
                sidebarWidth.Width = width;
            ArrangePanes();
            ArrangeRecipients();
        }
        finally
        {
            sizingWindow = false;
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateWindowMetrics();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        sidebarResizeDelay.Dispose();
        DisposeTray();
        hints.Dispose();
    }

    private Pane AddPlatformPane(Service service)
    {
        var pane = new Pane(this, service, hints);
        if (Visible && IsHandleCreated)
        {
            var scale = DeviceDpi / 96f;
            pane.Card.Scale(new SizeF(scale, scale));
        }
        panes.Add(pane);
        workspace.Controls.Add(pane.Card);
        AddNavigation(platformTabs, service.Name, panes.Count);
        pane.FooterItem.Margin = new Padding(0, 0, ControlGap, ControlGap);
        pane.Target.CheckedChanged += (_, _) => UpdateSendButton();
        if (!service.SupportsBroadcast)
            pane.FooterItem.Click += (_, _) => SelectPlatformTab(panes.IndexOf(pane) + 1);
        recipients.Controls.Add(pane.FooterItem);
        return pane;
    }

    private void AddNavigation(FlowLayoutPanel bar, string text, int index)
    {
        var button = ButtonFor(text, index == 0 ? 99 : 82);
        button.Margin = Padding.Empty;
        if (index == 0)
            button.Glyph = "\uE737";
        button.AutoSize = true;
        button.MinimumSize = button.Size;
        button.Click += (_, _) => SelectPlatformTab(index);
        navigationButtons.Add(button);
        bar.Controls.Add(button);
    }

    private void SelectPlatformTab(int index)
    {
        if (busy || index > 0 && !IsPlatformEnabled(panes[index - 1].Service))
            return;
        selected = index;
        UpdateNavigation();
        ArrangePanes();
        UpdateBranchControls();
    }

    private static DesktopButton ButtonFor(string text, int width, bool primary = false) => new DesktopButton
    {
        Text = text, Width = width, Height = ControlHeight, FlatStyle = FlatStyle.Flat,
        FlatAppearance = { BorderSize = 0 },
        BackColor = primary ? Accent : SoftButton,
        ForeColor = primary ? Color.White : RailColor,
        Margin = new Padding(0, 0, ControlGap, 0), Cursor = Cursors.Hand
    };

    private void DisposeMenuAfterClose(ToolStripDropDown menu)
    {
        menu.Closed += (_, _) =>
        {
            // WinForms still uses the native menu handle after raising Closed.
            if (IsHandleCreated && !IsDisposed && !Disposing)
                BeginInvoke((Action)menu.Dispose);
        };
    }

    private sealed class DesktopButton : Button
    {
        private bool hovered;
        private bool pressed;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal string? Glyph { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool AlignStart { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool IsCurrentTab { get; set; }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            var glyphWidth = Glyph is not null && Text.Length > 0 ? 23 : 0;
            return new Size(Math.Max(MinimumSize.Width, text.Width + LogicalToDeviceUnits(18 + glyphWidth)),
                Math.Max(MinimumSize.Height, LogicalToDeviceUnits(ControlHeight)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var selected = BackColor == Accent;
            var fill = !Enabled ? selected ? AccentDisabled : DisabledFill : pressed
                ? selected ? AccentPressed : SelectionFill
                : hovered ? selected ? AccentHover : HoverFill
                : BackColor;
            var ink = Enabled ? ForeColor : selected ? Color.White : MutedInk;
            if (SystemInformation.HighContrast)
            {
                fill = selected || IsCurrentTab || hovered ? SystemColors.Highlight : SystemColors.Control;
                ink = !Enabled ? SystemColors.GrayText : selected || IsCurrentTab || hovered ? SystemColors.HighlightText : SystemColors.ControlText;
            }
            e.Graphics.Clear(Parent?.BackColor ?? Surface);
            using (var shape = RoundedPath(ClientRectangle, SystemInformation.HighContrast ? 0 : LogicalToDeviceUnits(ControlRadius)))
            using (var brush = new SolidBrush(fill))
            {
                var oldSmoothing = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                e.Graphics.FillPath(brush, shape);
                e.Graphics.SmoothingMode = oldSmoothing;
            }
            var text = Rectangle.Inflate(ClientRectangle, -LogicalToDeviceUnits(5), 0);
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            if (Glyph is { } glyph)
            {
                var glyphWidth = LogicalToDeviceUnits(17);
                var advance = glyphWidth + LogicalToDeviceUnits(4);
                var labelWidth = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding |
                    TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                var start = AlignStart ? text.Left : Math.Max(text.Left, (Width - labelWidth - advance - 2) / 2);
                if (Text.Length == 0)
                    start = (Width - glyphWidth) / 2;
                using var iconFont = new Font("Segoe MDL2 Assets", 10);
                TextRenderer.DrawText(e.Graphics, glyph, iconFont, new Rectangle(start, 0, glyphWidth, Height),
                    ink, flags | TextFormatFlags.HorizontalCenter);
                text = Rectangle.FromLTRB(start + advance, 0, text.Right, Height);
            }
            else if (!AlignStart)
                flags |= TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(e.Graphics, Text, Font, text, ink, flags);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3), ink, fill);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); if (!Enabled) pressed = false; Invalidate(); }

    }

    private void UpdateNavigation()
    {
        for (var i = 0; i < navigationButtons.Count; i++)
        {
            var tab = navigationButtons[i];
            tab.IsCurrentTab = i == selected;
            tab.BackColor = tab.IsCurrentTab ? Surface : SoftButton;
            tab.ForeColor = tab.IsCurrentTab ? AccentInk : MutedInk;
            tab.Invalidate();
        }
        UpdateWebsiteSidebarButton();
        FitPlatformTabs();
        foreach (var pane in panes)
        {
            _ = RefreshWebsiteComposerAsync(pane);
            _ = RefreshWebsiteSidebarAsync(pane);
        }
    }

    private async Task StartSitesAsync()
    {
        try
        {
            ArrangePanes();
            environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(root, "Browser"));
            await Task.WhenAll(panes.Where(pane => IsPlatformEnabled(pane.Service)).Select(EnsurePaneAsync));
            ready = true;
            ApplyTopic();
            RefreshPlatformUi();
            if (probeFile is not null)
                await ProbeAsync();
        }
        catch (Exception ex)
        {
            notice.Text = $"WebView2 启动失败 · {ex.Message}";
            if (probeFile is not null)
            {
                File.WriteAllText(probeFile, ex.ToString());
                Close();
            }
        }
    }

    private async Task InitializePaneAsync(Pane pane)
    {
        try
        {
            await pane.View.EnsureCoreWebView2Async(environment, Options(pane));
            var core = pane.View.CoreWebView2;
            SecureSettings(core);
            pane.View.ZoomFactor = pane.ReaderZoom;
            core.SourceChanged += (_, _) =>
            {
                if (!pane.Navigating && pane.Following is { Failed: true } failed && failed.Matches(pane.Service, pane.View.Source))
                    pane.Following = null;
                CapturePendingThread(pane);
                pane.Address.Text = pane.View.Source?.Host ?? pane.Service.Home.Host;
                pane.Address.AccessibleDescription = pane.View.Source?.GetLeftPart(UriPartial.Path);
                if (!pane.Submitting && !pane.Navigating && pane.Following is null && pane.Branch is not { Url: null })
                    RefreshPageBadge(pane, core.Source);
                if (!pane.Navigating)
                {
                    _ = RefreshWebsiteComposerAsync(pane);
                    _ = RefreshWebsiteSidebarAsync(pane);
                }
                if (!busy && selected > 0 && pane == panes[selected - 1])
                    UpdateBranchControls();
            };
            core.NavigationStarting += (_, args) =>
            {
                if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
                    !AcceptTopicNavigation(pane, url, args))
                {
                    args.Cancel = true;
                    return;
                }

                pane.Navigating = true;
                pane.PendingUpload = null;
                pane.NavigationId = args.NavigationId;
                if (!pane.Submitting)
                    pane.SetStatus("加载中", PaneTone.Working);
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (args.NavigationId != pane.NavigationId)
                    return;
                pane.Navigating = false;
                if (pane.Following is { Failed: false } route && route.NavigationId == args.NavigationId)
                    _ = SettleTopicRouteAsync(pane, route, args.NavigationId, args.IsSuccess, args.HttpStatusCode);
                else if (!pane.Submitting && pane.Following is null && pane.Branch is not { Url: null })
                {
                    if (args.IsSuccess)
                        RefreshPageBadge(pane, core.Source);
                    else if (args.HttpStatusCode == 403)
                        pane.SetStatus("网页访问受限", PaneTone.Warning, "官网返回 HTTP 403，可点「官网 ↗」在系统浏览器打开。");
                    else
                        pane.SetStatus(args.HttpStatusCode > 0 ? $"HTTP {args.HttpStatusCode}" : "网页加载失败",
                            PaneTone.Warning, args.WebErrorStatus.ToString());
                }
                if (!busy && selected > 0 && pane == panes[selected - 1])
                    UpdateBranchControls();
                if (args.IsSuccess)
                {
                    _ = RefreshWebsiteComposerAsync(pane);
                    _ = RefreshWebsiteSidebarAsync(pane);
                }
            };
            core.NewWindowRequested += (_, args) => HandlePopup(pane, args);
        }
        catch (Exception ex)
        {
            pane.SetStatus("初始化失败", PaneTone.Warning, ex.Message);
            if (probeFile is not null)
                pane.Load.Text += " " + ex.Message;
        }
    }

    private static void RefreshPageBadge(Pane pane, string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var page))
            return;
        if (!pane.Service.Owns(page))
        {
            pane.SetStatus("页面跳转", PaneTone.Working, page.Host);
            return;
        }
        if (pane.Branch?.Url is null)
        {
            pane.SetStatus("", PaneTone.Linked);
            return;
        }

        if (Uri.TryCreate(pane.Branch.Url, UriKind.Absolute, out var saved) && pane.Service.IsProvisionalThread(saved))
        {
            pane.SetStatus("旧链接待修复", PaneTone.Warning, "这是豆包的临时地址。可在官网历史打开原对话，再收录到此话题。");
            return;
        }

        var linked = Uri.TryCreate(pane.Branch.Url, UriKind.Absolute, out var expected) &&
            pane.Service.MatchesThread(expected, page);
        pane.SetStatus(linked ? "已关联" : "已离开关联对话", linked ? PaneTone.Linked : PaneTone.Warning);
    }

    private CoreWebView2ControllerOptions Options(Pane pane)
    {
        var options = environment!.CreateCoreWebView2ControllerOptions();
        options.ProfileName = pane.Service.Key;
        return options;
    }

    private static void SecureSettings(CoreWebView2 core)
    {
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
    }

    private async void HandlePopup(Pane pane, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "https" && uri.AbsoluteUri != "about:blank") || !args.IsUserInitiated)
            return;

        using var deferral = args.GetDeferral();
        var popup = new Form { Text = $"{pane.Service.Name} · {uri.Host}", Size = new Size(870, 740),
            StartPosition = FormStartPosition.CenterParent };
        var view = new WebView2 { Dock = DockStyle.Fill };
        popup.Controls.Add(view);
        try
        {
            popup.Show(this);
            await view.EnsureCoreWebView2Async(environment, Options(pane));
            SecureSettings(view.CoreWebView2);
            view.CoreWebView2.NewWindowRequested += (_, next) => HandlePopup(pane, next);
            view.CoreWebView2.NavigationStarting += (_, next) =>
            {
                if (!Uri.TryCreate(next.Uri, UriKind.Absolute, out var url) ||
                    (url.Scheme != "https" && url.AbsoluteUri != "about:blank"))
                    next.Cancel = true;
                else
                    popup.Text = $"{pane.Service.Name} · {url.Host}";
            };
            view.CoreWebView2.WindowCloseRequested += (_, _) => popup.Close();
            args.NewWindow = view.CoreWebView2;
        }
        catch (Exception ex)
        {
            popup.Dispose();
            if (!IsDisposed)
                notice.Text = $"无法打开 {pane.Service.Name} 的登录窗口 · {ex.Message}";
        }
    }

    private async Task BroadcastAsync()
    {
        if (busy || !ready || !topicStorageAvailable)
            return;

        var message = prompt.Text.ReplaceLineEndings("\n").Trim();
        var batch = attachments.ToArray();
        if (activeTopic?.ArchivedAt is not null)
            return;

        var targets = panes.Where(pane => IsPlatformEnabled(pane.Service) && pane.Service.SupportsBroadcast && pane.Target.Checked).ToArray();
        if ((message.Length == 0 && batch.Length == 0) || targets.Length == 0)
        {
            notice.Text = "请输入文字或添加附件，并至少勾选一个平台。";
            return;
        }
        foreach (var attachment in batch)
        {
            try
            {
                using var stream = attachment.Open();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notice.Text = $"无法读取附件「{attachment.Name}」：{ex.Message}";
                return;
            }
        }

        busy = true;
        UpdateSendButton();
        topicList.Enabled = false;
        topicSearch.Enabled = false;
        var typed = prompt.Text;
        var restoreDraft = false;
        prompt.Clear();
        attachments.Clear();
        RefreshAttachments();
        // The box stays editable so the next question can be drafted while the sites respond.
        notice.Text = $"正在提交到 {targets.Length} 个平台…";
        try
        {
            var title = message.Length > 0 ? ShortPromptTitle(message) : batch[0].Name;
            if (activeTopic is null)
            {
                var created = SaveNewTopic(title);
                if (created is null)
                {
                    restoreDraft = true;
                    return;
                }
                SelectTopic(created);
                unassignedDraft = null;
                foreach (var pane in panes)
                    pane.Target.Checked = targets.Contains(pane);
            }
            var topic = activeTopic!;

            if (selected != 0 && targets.Any(pane => pane != panes[selected - 1]))
            {
                selected = 0;
                UpdateNavigation();
                ArrangePanes();
            }

            UpdateBranchControls();
            foreach (var pane in panes)
            {
                pane.Toolbar.Enabled = false;
                pane.Target.Enabled = false;
            }
            var outcomes = await Task.WhenAll(targets.Select(pane => BroadcastToPaneAsync(topic, pane, message, title, batch)));
            if (IsDisposed)
                return;

            if (!outcomes.All(outcome => outcome.Clicked))
            {
                // Keep the question for the platforms that still need it.
                restoreDraft = true;
                for (var i = 0; i < targets.Length; i++)
                    if (outcomes[i].Clicked)
                        targets[i].Target.Checked = false;
            }

            var deliveryNotice = SummarizeDelivery(targets, outcomes);
            noticeDetail = string.Join(Environment.NewLine,
                targets.Zip(outcomes, (pane, outcome) => $"{pane.Service.Name}：{outcome.Status}"));
            notice.Text = deliveryNotice;
            if (outcomes.Any(outcome => outcome.Clicked))
            {
                topic.LastPrompt = message.Length > 0 ? message : string.Join("、", batch.Select(item => item.Name));
                var detail = noticeDetail;
                if (!PersistTopics())
                {
                    var failure = notice.Text;
                    noticeDetail = detail;
                    notice.Text = $"{deliveryNotice} · {failure}";
                }
                UpdateTopicHeading();
            }
        }
        finally
        {
            if (!IsDisposed)
            {
                if (restoreDraft)
                {
                    // Put the unsent question back in front of anything drafted meanwhile.
                    var drafted = prompt.Text;
                    prompt.Text = drafted.Trim().Length == 0 ? typed : typed + Environment.NewLine + Environment.NewLine + drafted;
                    prompt.SelectionStart = typed.Length;
                    attachments.InsertRange(0, batch.Where(item => !attachments.Contains(item)));
                    RefreshAttachments();
                }
                busy = false;
                UpdateSendButton();
                RefreshWebsiteSidebars();
                topicList.Enabled = topicStorageAvailable;
                topicSearch.Enabled = topicStorageAvailable;
                foreach (var pane in panes)
                {
                    pane.Toolbar.Enabled = true;
                    pane.Target.Enabled = pane.Service.SupportsBroadcast;
                }
                UpdateBranchControls();
            }
        }
    }

    private static string SummarizeDelivery(Pane[] targets, (bool Clicked, string Status)[] outcomes)
    {
        if (targets.Length == 1)
            return $"{targets[0].Service.Name} · {outcomes[0].Status}";
        var sent = outcomes.Count(outcome => outcome.Clicked);
        var pending = targets.Zip(outcomes).Where(pair => !pair.Second.Clicked).Select(pair => pair.First.Service.Name).ToArray();
        if (pending.Length == 0)
            return $"已发送到 {sent} 个平台";
        return sent == 0
            ? $"{string.Join("、", pending)} 未发出 · 悬停查看原因"
            : $"已发送 {sent} 个 · {string.Join("、", pending)} 未发出，问题已保留 · 悬停查看原因";
    }

    private static string ShortPromptTitle(string message)
    {
        var firstLine = new System.Globalization.StringInfo(message.Split('\n', 2)[0].Trim());
        return firstLine.LengthInTextElements <= 60 ? firstLine.String : firstLine.SubstringByTextElements(0, 60) + "…";
    }

    private async Task<(bool Clicked, string Status)> BroadcastToPaneAsync(Topic topic, Pane pane, string message, string title,
        DraftAttachment[] batch)
    {
        pane.Submitting = true;
        pane.SetStatus("发送中", PaneTone.Working);
        try
        {
            var result = await SubmitToTopicAsync(topic, pane, message, title, batch);
            if (!pane.Card.IsDisposed)
            {
                var linked = result.Status is "已关联到话题" or "已提交到关联对话";
                var clickOnly = result.Status == "已点击发送";
                pane.SetStatus(linked ? "已关联" : clickOnly ? "已点击" : "待确认",
                    linked ? PaneTone.Linked : clickOnly ? PaneTone.Working : PaneTone.Warning, result.Status);
            }
            return result;
        }
        finally
        {
            pane.Submitting = false;
        }
    }

    private async Task<(bool Clicked, string Status)> SubmitToTopicAsync(Topic topic, Pane pane, string message, string title,
        DraftAttachment[] batch)
    {
        if (pane.Branch is { Url: null })
            ShowBranch(pane, null);
        if (!await WaitForPaneAsync(pane, TimeSpan.FromSeconds(9)))
            return (false, "页面还在加载，请稍后重试");

        if (pane.Following is { Failed: true })
            return (false, "此话题的官网页面未打开，请先刷新该平台");

        var before = pane.Service.ThreadUrl(pane.View.Source);
        if (before is not null && topic.ForUrl(pane.Service, before) is null)
            return (false, "当前对话未归入此话题");

        if (batch.Length == 0 && pane.PendingUpload is not null)
            return (false, "官网仍有上轮附件，请手动清除后刷新重试");
        string? status = null;
        pane.WebsiteComposerBusy = true;
        try
        {
            await RefreshWebsiteComposerAsync(pane);
            status = batch.Length > 0
                ? await SubmitWithAttachmentsAsync(pane, message, batch)
                : await SubmitAsync(pane, message);
        }
        finally
        {
            pane.WebsiteComposerBusy = false;
            await RefreshWebsiteComposerAsync(pane, revealOnFailure: status != "已点击发送");
        }
        if (status != "已点击发送")
            return (false, status ?? "发送状态未知，请查看官网");
        if (before is not null)
            return (true, "已提交到关联对话");
        pane.PendingTopic = topic;
        pane.PendingTitle = title;
        pane.PendingUntil = DateTime.UtcNow.AddMinutes(2);
        CapturePendingThread(pane);
        if (pane.Service.ThreadPattern.Length == 0)
            return (true, "已点击发送");

        // The official page assigns the thread URL after submission. Block manual navigation
        // in this pane during the short association window.
        if (pane.View.IsDisposed)
            return (true, "已点击发送");
        pane.View.Enabled = false;
        try
        {
            pane.SetStatus("等待关联", PaneTone.Working);
            var url = await WaitForThreadAsync(pane);
            if (url is null || IsDisposed)
                return (true, !pane.View.IsDisposed && pane.Service.IsProvisionalThread(pane.View.Source)
                    ? "已点击发送，豆包仍在使用临时链接"
                    : "已点击发送，链接待收录");

            var branch = TopicConversation.FromLink(pane.Service, url, title);
            if (topic.ForUrl(pane.Service, url) is null && topic.Add(branch) && !PersistTopics())
            {
                topic.Conversations.Remove(branch);
                return (true, "已点击发送，关联保存失败");
            }
            pane.Branch = topic.ForUrl(pane.Service, url);
            pane.PendingTopic = null;
            return (true, "已关联到话题");
        }
        finally
        {
            if (!pane.View.IsDisposed)
            {
                pane.View.Enabled = true;
            }
        }
    }

    private static async Task<bool> WaitForPaneAsync(Pane pane, TimeSpan limit)
    {
        var timer = Stopwatch.StartNew();
        while (!pane.View.IsDisposed && (pane.Navigating || pane.Following is { Failed: false }) && timer.Elapsed < limit)
            await Task.Delay(120);
        return !pane.View.IsDisposed && !pane.Navigating && pane.Following is not { Failed: false } &&
            pane.View.CoreWebView2 is not null;
    }

    private static async Task<string?> WaitForThreadAsync(Pane pane)
    {
        var timer = Stopwatch.StartNew();
        string? observed = null;
        while (timer.Elapsed < TimeSpan.FromSeconds(18) && !pane.View.IsDisposed)
        {
            if (pane.View.Source is { } source && !pane.Service.Owns(source))
                return null;

            var url = pane.Navigating ? null : pane.Service.ThreadUrl(pane.View.Source);
            if (url is not null && url == observed)
                return url;

            observed = url;
            await Task.Delay(200);
        }
        return null;
    }

    private static async Task<string> SubmitAsync(Pane pane, string message)
    {
        var core = pane.View.CoreWebView2;
        if (core is null || pane.Navigating || !pane.Service.CanCompose(pane.View.Source))
            return "请先打开官网聊天页";

        var page = pane.View.Source!;

        try
        {
            var navigation = pane.NavigationId;
            var result = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(
                ComposerScript.Build(pane.Service, page, message)));
            if (result != "filled")
                return result ?? "发送状态未知，请查看官网";

            // Sites enable their send button only after their own state catches up with the inserted text.
            var timer = Stopwatch.StartNew();
            var clicks = 0;
            while (timer.Elapsed < TimeSpan.FromSeconds(8) && !pane.View.IsDisposed &&
                !pane.Navigating && pane.NavigationId == navigation)
            {
                await Task.Delay(clicks == 0 ? 250 : 0);
                result = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(
                    ComposerScript.Build(pane.Service, page, message, ComposerAction.Submit)));
                if (result == "已点击发送")
                {
                    clicks++;
                    if (await ConfirmSentAsync(pane, page, message, navigation))
                        return result;
                    if (clicks >= 2)
                        return "已点击发送，但官网未清空输入框，请在官网确认";
                    continue;
                }
                if (clicks > 0 && result is "输入框内容已改变，请手动发送" or "未找到唯一输入框，请检查登录或手动发送")
                    return "已点击发送";
                if (result != "已填入，请在官网确认发送")
                    return result ?? "发送状态未知，请查看官网";
            }
            return result ?? "发送状态未知，请查看官网";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return "操作中断，请查看官网";
        }
    }

    private void CapturePendingThread(Pane pane)
    {
        var topic = pane.PendingTopic;
        if (topic is null || topic != activeTopic || pane.Following is not null || DateTime.UtcNow > pane.PendingUntil ||
            pane.Service.ThreadUrl(pane.View.Source) is not { } url)
            return;
        var branch = TopicConversation.FromLink(pane.Service, url, pane.PendingTitle);
        if (topic.ForUrl(pane.Service, url) is null && topic.Add(branch) && !PersistTopics())
        {
            topic.Conversations.Remove(branch);
            return;
        }
        pane.Branch = topic.ForUrl(pane.Service, url);
        pane.PendingTopic = null;
        if (!pane.Submitting) RefreshPageBadge(pane, url);
    }

    private void CopyPrompt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        try
        {
            Clipboard.SetText(text);
            notice.Text = "问题已复制，可粘贴到官网。";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            notice.Text = "剪贴板正被占用，请重试。";
        }
    }

    private bool PersistTopics()
    {
        try
        {
            var path = Path.Combine(root, "topics.json");
            var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staging, JsonSerializer.Serialize(topics));
            File.Move(staging, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notice.Text = $"话题保存失败 · {ex.Message}";
            return false;
        }
    }

    private enum PaneTone { Working, Linked, Warning }

    private sealed class Pane
    {
        internal DraftAttachment[]? PendingUpload { get; set; }
        internal bool WebsiteComposerBusy { get; set; }
        internal long WebsiteComposerRevision { get; set; }
        internal long SidebarRevision { get; set; }
        internal Service Service { get; }
        internal Panel Card { get; } = new() { BackColor = Surface, Padding = new Padding(3) };
        internal WebView2 View { get; } = new() { Dock = DockStyle.Fill };
        internal Label Address { get; } = new() { Dock = DockStyle.Fill, AutoEllipsis = true,
            Margin = Padding.Empty, Font = new Font("Microsoft YaHei UI", 8),
            TextAlign = ContentAlignment.TopLeft, ForeColor = MutedInk };
        internal Label Load { get; } = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleCenter,
            Width = 51, Height = 21, Font = new Font("Microsoft YaHei UI", 8), Margin = Padding.Empty };
        internal CheckBox Target { get; }
        internal Control FooterItem { get; }
        internal bool Navigating { get; set; }
        internal ulong NavigationId { get; set; }
        internal Topic? PendingTopic { get; set; }
        internal string PendingTitle { get; set; } = "";
        internal DateTime PendingUntil { get; set; }
        internal TopicConversation? Branch { get; set; }
        internal TopicRoute? Following { get; set; }
        internal Task? Initialization { get; set; }
        internal bool Submitting { get; set; }
        internal double ReaderZoom { get; private set; } = 1;
        private readonly ToolTip hints;
        internal Panel Toolbar { get; } = new() { Dock = DockStyle.Top, Height = 55 };
        internal TextBox LocalPreview { get; } = new()
        {
            Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, WordWrap = true,
            ScrollBars = ScrollBars.Vertical, Visible = false
        };

        internal Pane(ChatWindow owner, Service service, ToolTip hints)
        {
            Service = service;
            this.hints = hints;
            RoundSurface(Card, 11, SurfaceOutline);
            var content = new Panel { Dock = DockStyle.Fill, BackColor = Surface };
            ClipRoundedContent(content, 8);
            Target = new WorkspaceToggle { Text = service.Name, AutoSize = true, Cursor = Cursors.Hand,
                AccessibleName = $"发送至 {service.Name}", Checked = service.SupportsBroadcast, Enabled = service.SupportsBroadcast };
            if (service.SupportsBroadcast)
                FooterItem = Target;
            else
            {
                var website = ButtonFor($"{service.Name} · 网页", 0);
                website.AutoSize = true;
                website.BackColor = Surface;
                website.ForeColor = MutedInk;
                website.Glyph = "\uE8A7";
                website.AccessibleName = $"打开 {service.Name} 网页聊天";
                FooterItem = website;
                hints.SetToolTip(FooterItem, "打开该平台的网页聊天");
                Card.Disposed += (_, _) => Target.Dispose();
            }
            Address.Text = service.Home.Host;

            var heading = new Label { Text = service.Name, Dock = DockStyle.Fill, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = RailColor, Font = new Font("Microsoft YaHei UI", 10, FontStyle.Bold),
                Margin = Padding.Empty };
            var (glyph, ink, fill) = service.Key switch
            {
                "chatgpt" => ("C", Color.FromArgb(24, 113, 88), Color.FromArgb(226, 244, 237)),
                "gemini" => ("✦", Color.FromArgb(79, 80, 194), Color.FromArgb(236, 238, 255)),
                "doubao" => ("豆", Color.FromArgb(40, 94, 179), Color.FromArgb(232, 241, 255)),
                _ => (System.Globalization.StringInfo.GetNextTextElement(service.Name), AccentInk, SoftButton)
            };
            var badge = new Label
            {
                Text = glyph, ForeColor = ink, BackColor = fill, Width = ControlHeight, Height = ControlHeight,
                Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 8, 0),
                Font = new Font("Microsoft YaHei UI", 11, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter, AccessibleName = service.Name
            };
            ClipRoundedContent(badge, ControlRadius);
            var reload = ButtonFor("", ControlHeight);
            reload.Glyph = "\uE72C";
            reload.BackColor = Surface;
            reload.ForeColor = MutedInk;
            reload.Click += (_, _) => owner.RefreshPane(this);
            var external = ButtonFor("", ControlHeight);
            external.Glyph = "\uE8A7";
            external.BackColor = Surface;
            external.ForeColor = MutedInk;
            reload.AccessibleName = "刷新当前官网页面";
            external.AccessibleName = "在浏览器打开官网对话";
            hints.SetToolTip(heading, service.Name);
            hints.SetToolTip(reload, reload.AccessibleName);
            hints.SetToolTip(external, external.AccessibleName);
            Address.TextChanged += (_, _) => hints.SetToolTip(Address, Address.Text);
            external.Click += (_, _) =>
            {
                var target = Following?.Target.AbsoluteUri ?? Service.ThreadUrl(View.Source) ?? Service.Home.AbsoluteUri;
                try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
                catch (System.ComponentModel.Win32Exception) { SetStatus("浏览器未打开", PaneTone.Warning); }
            };

            var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
                Padding = new Padding(11, 6, 7, 6), Margin = Padding.Empty, BackColor = Surface };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var identity = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            identity.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            identity.RowStyles.Add(new RowStyle(SizeType.Percent, 54));
            identity.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
            identity.Controls.Add(heading, 0, 0);
            identity.Controls.Add(Address, 0, 1);
            var headerActions = new FlowLayoutPanel { AutoSize = true, WrapContents = false,
                Margin = Padding.Empty, Anchor = AnchorStyles.Right };
            reload.Margin = external.Margin = new Padding(2, 0, 0, 0);
            Load.Margin = new Padding(0, 6, 3, 0);
            ClipRoundedContent(Load, 5);
            headerActions.Controls.AddRange([Load, reload, external]);
            header.Controls.Add(badge, 0, 0);
            header.Controls.Add(identity, 1, 0);
            header.Controls.Add(headerActions, 2, 0);
            header.Paint += (_, args) =>
            {
                using var edge = new Pen(Hairline);
                args.Graphics.DrawLine(edge, 0, header.ClientSize.Height - 1, header.ClientSize.Width, header.ClientSize.Height - 1);
            };
            Toolbar.Controls.Add(header);

            SetStatus("连接中", PaneTone.Working);
            content.Controls.Add(View);
            content.Controls.Add(LocalPreview);
            content.Controls.Add(Toolbar);
            Card.Controls.Add(content);
        }

        internal void ApplyReaderZoom(double zoom)
        {
            if (ReaderZoom == zoom)
                return;
            ReaderZoom = zoom;
            if (View.CoreWebView2 is not null)
                View.ZoomFactor = zoom;
        }

        internal void SetStatus(string text, PaneTone tone, string? detail = null)
        {
            Load.Text = text;
            Load.Visible = text.Length > 0;
            (Load.ForeColor, Load.BackColor) = tone switch
            {
                PaneTone.Linked => (SuccessInk, SuccessFill),
                PaneTone.Warning => (Color.FromArgb(146, 84, 18), Color.FromArgb(253, 243, 227)),
                _ => (Color.FromArgb(70, 84, 112), Color.FromArgb(237, 240, 246))
            };
            hints.SetToolTip(Load, detail ?? text);
            Load.AccessibleDescription = detail ?? text;
        }
    }
}

