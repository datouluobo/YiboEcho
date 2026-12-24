using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;

namespace YiboEcho;

internal sealed record DraftAttachment(string Name, string MediaType, long Size,
    string? FilePath, DateTime LastWriteUtc, byte[]? ClipboardPng)
{
    internal static DraftAttachment FromFile(string path)
    {
        var file = new FileInfo(path);
        return new(file.Name, MediaTypeFor(file.Extension), file.Length, file.FullName, file.LastWriteTimeUtc, null);
    }

    internal static DraftAttachment FromClipboard(string name, byte[] png) =>
        new(name, "image/png", png.LongLength, null, default, png);

    internal Stream Open()
    {
        if (ClipboardPng is { } png)
            return new MemoryStream(png, writable: false);

        var stream = File.OpenRead(FilePath!);
        if (stream.Length == Size && File.GetLastWriteTimeUtc(stream.SafeFileHandle) == LastWriteUtc)
            return stream;
        stream.Dispose();
        throw new IOException($"「{Name}」添加后已修改，请重新添加。");
    }

    private static string MediaTypeFor(string extension) => extension.ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" or ".jfif" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".ico" => "image/x-icon",
        ".tif" or ".tiff" => "image/tiff",
        ".svg" => "image/svg+xml",
        ".avif" => "image/avif",
        ".heic" => "image/heic",
        ".pdf" => "application/pdf",
        ".txt" or ".md" or ".log" => "text/plain",
        ".csv" => "text/csv",
        ".json" => "application/json",
        ".doc" => "application/msword",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xls" => "application/vnd.ms-excel",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".ppt" => "application/vnd.ms-powerpoint",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ".zip" => "application/zip",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".mp4" => "video/mp4",
        _ => "application/octet-stream"
    };
}

internal sealed partial class ChatWindow
{
    private sealed record ComposerDraft(string Text, DraftAttachment[] Attachments, string[] Targets);
    private readonly List<DraftAttachment> attachments = [];
    private long pasteSequence;
    private readonly DesktopButton addAttachment = ButtonFor("添加附件", 97);
    private readonly RowStyle attachmentLayoutRow = new(SizeType.Absolute, 0);
    private readonly FlowLayoutPanel attachmentStrip = new()
    {
        Dock = DockStyle.Fill, Margin = Padding.Empty, AutoScroll = true, WrapContents = false
    };

    private void ChooseAttachments()
    {
        using var picker = new OpenFileDialog { Title = "添加附件", Multiselect = true, Filter = "所有文件|*.*" };
        if (picker.ShowDialog(this) == DialogResult.OK)
            AddAttachmentPaths(picker.FileNames);
    }

    private void PromptKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            HandlePromptEnter(e);
            return;
        }
        if (busy || !topicStorageAvailable || activeTopic?.ArchivedAt is not null ||
            e.KeyCode != Keys.V || e.Modifiers != Keys.Control)
            return;

        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                e.SuppressKeyPress = true;
                AddAttachmentPaths(Clipboard.GetFileDropList().Cast<string>());
                return;
            }

            byte[] png;
            if (Clipboard.TryGetData<byte[]>("PNG", out var pngBytes))
                png = pngBytes;
            else if (Clipboard.TryGetData<MemoryStream>("PNG", out var pngStream))
                png = pngStream.ToArray();
            else
            {
                if (!Clipboard.ContainsImage())
                    return;
                using var image = Clipboard.GetImage();
                if (image is null)
                    return;
                using var stream = new MemoryStream();
                image.Save(stream, ImageFormat.Png);
                png = stream.ToArray();
            }

            e.SuppressKeyPress = true;
            attachments.Add(DraftAttachment.FromClipboard($"粘贴图片-{++pasteSequence}.png", png));
            RefreshAttachments();
            notice.Text = $"已添加 {attachments.Count} 个附件";
        }
        catch (ExternalException)
        {
            e.SuppressKeyPress = true;
            notice.Text = "暂时无法读取剪贴板图片，请重试。";
        }
    }

    private void AddAttachmentPaths(IEnumerable<string> paths)
    {
        var added = 0;
        var errors = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    errors.Add($"「{Path.GetFileName(path)}」是文件夹，请选择其中的文件");
                    continue;
                }
                var attachment = DraftAttachment.FromFile(path);
                if (attachments.Any(item => StringComparer.OrdinalIgnoreCase.Equals(item.FilePath, attachment.FilePath)))
                    continue;
                using var stream = attachment.Open();
                attachments.Add(attachment);
                added++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                errors.Add($"无法添加「{Path.GetFileName(path)}」：{ex.Message}");
            }
        }
        if (added > 0)
            RefreshAttachments();
        notice.Text = errors.Count == 0 ? $"已添加 {attachments.Count} 个附件" :
            $"{(attachments.Count > 0 ? $"已有 {attachments.Count} 个附件 · " : "")}{string.Join(" · ", errors)}";
    }

    private void UpdateComposerHeight()
    {
        var populatedHeight = LogicalToDeviceUnits(59);
        var attachmentWidth = attachmentStrip.Controls.Cast<Control>().Sum(child => child.Width + child.Margin.Horizontal);
        var overflow = attachmentStrip.ClientSize.Width > 0 && attachmentWidth > attachmentStrip.ClientSize.Width;
        var stripHeight = attachments.Count > 0
            ? populatedHeight + (overflow ? SystemInformation.HorizontalScrollBarHeight : 0) : 0;
        attachmentLayoutRow.Height = stripHeight;

        // Grow with the text from 2 to 8 lines, then scroll.
        var lineHeight = Math.Max(1, TextRenderer.MeasureText("测", prompt.Font).Height);
        var textWidth = Math.Max(LogicalToDeviceUnits(80), prompt.ClientSize.Width - LogicalToDeviceUnits(6));
        var text = prompt.Text.Length == 0 ? "测" : prompt.Text.EndsWith('\n') ? prompt.Text + "测" : prompt.Text;
        var measured = TextRenderer.MeasureText(text, prompt.Font, new Size(textWidth, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height;
        var lines = Math.Max(1, (int)Math.Ceiling(measured / (double)lineHeight));
        var maxLines = ClientSize.Height >= LogicalToDeviceUnits(760) ? 8 : 5;
        var shownLines = Math.Clamp(lines, 2, maxLines);
        var wantScroll = lines > maxLines ? ScrollBars.Vertical : ScrollBars.None;
        if (prompt.ScrollBars != wantScroll)
            prompt.ScrollBars = wantScroll;
        var promptHeight = shownLines * lineHeight + prompt.Margin.Vertical + LogicalToDeviceUnits(4);
        var padding = composerPanel?.Padding.Vertical ?? LogicalToDeviceUnits(18);
        var total = padding + LogicalToDeviceUnits(12) + promptHeight + recipientLayoutRow.Height + stripHeight;
        var changed = promptLayoutRow.Height != promptHeight || composerLayoutRow.Height != total;
        promptLayoutRow.Height = promptHeight;
        composerLayoutRow.Height = total;
        if (changed && composerPanel is { IsHandleCreated: true } panel)
            panel.BeginInvoke(() => { panel.PerformLayout(); panel.Invalidate(); });
    }

    private void RefreshAttachments()
    {
        attachmentStrip.SuspendLayout();
        try
        {
            foreach (Control control in attachmentStrip.Controls.Cast<Control>().ToArray())
            {
                hints.SetToolTip(control, null);
                foreach (Control child in control.Controls)
                    hints.SetToolTip(child, null);
                control.Dispose();
            }
            foreach (var item in attachments)
                attachmentStrip.Controls.Add(CreateAttachmentCard(item));
            UpdateComposerHeight();
        }
        finally
        {
            attachmentStrip.ResumeLayout();
        }
        if (attachmentStrip.Controls.Count > 0)
            attachmentStrip.ScrollControlIntoView(attachmentStrip.Controls[^1]);
    }

    private Control CreateAttachmentCard(DraftAttachment item)
    {
        var image = MakeAttachmentThumbnail(item);
        var card = new Panel { Width = LogicalToDeviceUnits(image is null ? 192 : 100), Height = LogicalToDeviceUnits(53),
            Margin = new Padding(0, 0, LogicalToDeviceUnits(8), 0), BackColor = Paper };
        RoundSurface(card, 8, SurfaceOutline);
        var detail = $"{item.Name} · {FormatAttachmentSize(item.Size)}";
        hints.SetToolTip(card, detail);

        if (image is not null)
        {
            var picture = new PictureBox
            {
                Location = new Point(LogicalToDeviceUnits(4), LogicalToDeviceUnits(4)),
                Size = new Size(LogicalToDeviceUnits(68), LogicalToDeviceUnits(45)),
                SizeMode = PictureBoxSizeMode.Zoom, Image = image, AccessibleName = $"查看原图 {item.Name}",
                Cursor = Cursors.Hand, BackColor = Paper
            };
            picture.Disposed += (_, _) => image.Dispose();
            picture.Click += (_, _) => ShowAttachmentPreview(item);
            hints.SetToolTip(picture, $"{detail} · 点击查看原图");
            card.Controls.Add(picture);
        }
        else
        {
            var fileIcon = new Label { Text = "\uE7C3", ForeColor = AccentInk, BackColor = SoftButton,
                Font = new Font("Segoe MDL2 Assets", 11), TextAlign = ContentAlignment.MiddleCenter,
                Bounds = new Rectangle(LogicalToDeviceUnits(7), LogicalToDeviceUnits(9),
                    LogicalToDeviceUnits(27), LogicalToDeviceUnits(34)) };
            ClipRoundedContent(fileIcon, 6);
            var filename = new Label { Text = item.Name, AutoEllipsis = true, UseMnemonic = false, ForeColor = RailColor,
                Bounds = new Rectangle(LogicalToDeviceUnits(41), LogicalToDeviceUnits(7),
                    LogicalToDeviceUnits(118), LogicalToDeviceUnits(20)) };
            var size = new Label { Text = FormatAttachmentSize(item.Size), ForeColor = MutedInk,
                Bounds = new Rectangle(LogicalToDeviceUnits(41), LogicalToDeviceUnits(27),
                    LogicalToDeviceUnits(123), LogicalToDeviceUnits(19)) };
            hints.SetToolTip(filename, detail);
            hints.SetToolTip(size, detail);
            card.Controls.AddRange([fileIcon, filename, size]);
        }

        var remove = ButtonFor("", LogicalToDeviceUnits(22));
        remove.Glyph = "\uE711";
        remove.BackColor = Paper;
        remove.ForeColor = MutedInk;
        remove.Height = LogicalToDeviceUnits(22);
        remove.Location = new Point(card.Width - remove.Width - LogicalToDeviceUnits(4), LogicalToDeviceUnits(4));
        remove.AccessibleName = $"移除 {item.Name}";
        hints.SetToolTip(remove, remove.AccessibleName);
        remove.Click += (_, _) =>
        {
            if (busy)
                return;
            attachments.Remove(item);
            prompt.Focus();
            RefreshAttachments();
            notice.Text = attachments.Count > 0 ? $"剩余 {attachments.Count} 个附件" : "已移除附件";
        };
        card.Controls.Add(remove);
        remove.BringToFront();
        return card;
    }

    private static Bitmap? MakeAttachmentThumbnail(DraftAttachment item)
    {
        if (!item.MediaType.StartsWith("image/", StringComparison.Ordinal))
            return null;
        try
        {
            using var stream = item.Open();
            using var original = Image.FromStream(stream);
            var ratio = Math.Min(160d / original.Width, 100d / original.Height);
            var width = Math.Max(1, (int)(original.Width * ratio));
            var height = Math.Max(1, (int)(original.Height * ratio));
            var thumbnail = new Bitmap(width, height);
            using var graphics = Graphics.FromImage(thumbnail);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(original, 0, 0, width, height);
            return thumbnail;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ExternalException or OutOfMemoryException)
        {
            return null;
        }
    }

    private static string FormatAttachmentSize(long size) =>
        size < 1024 ? $"{size} B" :
        size < 1024 * 1024 ? (size / 1024d).ToString("0.#", CultureInfo.CurrentCulture) + " KB" :
        (size / (1024d * 1024)).ToString("0.#", CultureInfo.CurrentCulture) + " MB";
}
