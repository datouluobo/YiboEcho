using System.Runtime.InteropServices;

namespace YiboEcho;

internal sealed partial class ChatWindow
{
    // ---- Drag files into the composer ----

    private void EnableFileDrop(Control target)
    {
        target.AllowDrop = true;
        target.DragEnter += (_, args) => args.Effect = CanAcceptDrop(args) ? DragDropEffects.Copy : DragDropEffects.None;
        target.DragOver += (_, args) => args.Effect = CanAcceptDrop(args) ? DragDropEffects.Copy : DragDropEffects.None;
        target.DragDrop += (_, args) =>
        {
            if (!CanAcceptDrop(args) || args.Data?.GetData(DataFormats.FileDrop) is not string[] paths)
                return;
            AddAttachmentPaths(paths);
            prompt.Focus();
        };
    }

    private bool CanAcceptDrop(DragEventArgs args) =>
        !busy && topicStorageAvailable && activeTopic?.ArchivedAt is null &&
        args.Data?.GetDataPresent(DataFormats.FileDrop) == true;

    // ---- IME: Enter that confirms a candidate must not send ----

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetContext(IntPtr hWnd);

    [DllImport("imm32.dll")]
    private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hIMC);

    [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
    private static extern int ImmGetCompositionStringW(IntPtr hIMC, int dwIndex, IntPtr lpBuf, int dwBufLen);

    private const int GcsCompStr = 0x0008;

    private static bool ImeComposing(Control control)
    {
        if (!control.IsHandleCreated)
            return false;
        var context = ImmGetContext(control.Handle);
        if (context == IntPtr.Zero)
            return false;
        try { return ImmGetCompositionStringW(context, GcsCompStr, IntPtr.Zero, 0) > 0; }
        finally { ImmReleaseContext(control.Handle, context); }
    }

    // ---- Full-size image preview ----

    private void ShowAttachmentPreview(DraftAttachment item)
    {
        Image original;
        try
        {
            using var stream = item.Open();
            using var decoded = Image.FromStream(stream);
            original = new Bitmap(decoded);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ExternalException or OutOfMemoryException)
        {
            notice.Text = $"无法预览「{item.Name}」：{ex.Message}";
            return;
        }

        var screen = Screen.FromControl(this).WorkingArea;
        var limit = new Size(screen.Width * 85 / 100, screen.Height * 85 / 100);
        var scale = Math.Min(1d, Math.Min(limit.Width / (double)original.Width, limit.Height / (double)original.Height));
        var client = new Size(Math.Max(LogicalToDeviceUnits(240), (int)(original.Width * scale)),
            Math.Max(LogicalToDeviceUnits(160), (int)(original.Height * scale)));

        var viewer = new Form
        {
            Text = $"{item.Name} · {original.Width}×{original.Height}",
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, KeyPreview = true,
            MinimizeBox = false, BackColor = Color.FromArgb(28, 30, 29), ClientSize = client, Icon = Icon
        };
        var picture = new PictureBox { Dock = DockStyle.Fill, Image = original, SizeMode = PictureBoxSizeMode.Zoom, Cursor = Cursors.Hand };
        picture.Click += (_, _) => viewer.Close();
        viewer.KeyDown += (_, args) => { if (args.KeyCode == Keys.Escape) viewer.Close(); };
        viewer.Controls.Add(picture);
        viewer.FormClosed += (_, _) => original.Dispose();
        hints.SetToolTip(picture, "点击或按 Esc 关闭");
        viewer.ShowDialog(this);
        viewer.Dispose();
    }
}
