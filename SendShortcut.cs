namespace YiboEcho;

internal sealed partial class ChatWindow
{
    private readonly DesktopButton sendOptions = ButtonFor("", 30, primary: true);

    private bool CtrlEnterToSend => settings.CtrlEnterToSend;

    private void BuildSendOptions(FlowLayoutPanel actions)
    {
        sendOptions.Glyph = "\uE70D";
        sendOptions.AccessibleName = "选择发送快捷键";
        sendOptions.MinimumSize = new Size(30, ControlHeight);
        sendOptions.Margin = new Padding(1, 0, 0, 0);
        sendOptions.Click += (_, _) => ShowSendOptions();
        // The actions bar flows right-to-left, so adding this first keeps it on the right of the send button.
        actions.Controls.Add(sendOptions);
        ApplySendShortcutHints();
    }

    private void ShowSendOptions()
    {
        if (busy)
            return;
        var menu = CreateWorkspaceMenu();
        var enter = MenuCommand("Enter 发送，Shift+Enter 换行");
        enter.Checked = !CtrlEnterToSend;
        enter.Click += (_, _) => SetSendShortcut(ctrlEnter: false);
        var ctrl = MenuCommand("Ctrl+Enter 发送，Enter 换行");
        ctrl.Checked = CtrlEnterToSend;
        ctrl.Click += (_, _) => SetSendShortcut(ctrlEnter: true);
        menu.Items.Add(enter);
        menu.Items.Add(ctrl);
        DisposeMenuAfterClose(menu);
        menu.Show(sendOptions, new Point(sendOptions.Width, 0), ToolStripDropDownDirection.AboveLeft);
    }

    private void SetSendShortcut(bool ctrlEnter)
    {
        if (settings.CtrlEnterToSend == ctrlEnter)
            return;
        settings.CtrlEnterToSend = ctrlEnter;
        if (settingsAvailable)
            PersistWorkspaceSettings();
        ApplySendShortcutHints();
        prompt.Focus();
    }

    private void ApplySendShortcutHints()
    {
        var shortcut = CtrlEnterToSend ? "Ctrl+Enter 发送，Enter 换行" : "Enter 发送，Shift+Enter 换行";
        prompt.PlaceholderText = $"输入问题 · {shortcut} · Ctrl+V 粘贴图片或文件";
        hints.SetToolTip(send, shortcut);
        hints.SetToolTip(sendOptions, "切换发送快捷键");
    }

    private void HandlePromptEnter(KeyEventArgs e)
    {
        // An Enter that confirms an IME candidate belongs to the IME.
        if (ImeComposing(prompt))
            return;
        var sendKey = CtrlEnterToSend ? e.Modifiers == Keys.Control : e.Modifiers == Keys.None;
        if (!sendKey)
        {
            // Ctrl+Enter in Enter mode, or Shift+Enter in either mode: insert a line break ourselves,
            // because a multiline TextBox ignores Ctrl+Enter.
            if (e.Modifiers is Keys.Shift or Keys.Control)
            {
                e.SuppressKeyPress = true;
                prompt.SelectedText = Environment.NewLine;
            }
            return;
        }

        e.SuppressKeyPress = true;
        e.Handled = true;
        if (send.Enabled)
            _ = BroadcastAsync();
    }
}
