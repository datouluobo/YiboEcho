using System.Drawing.Drawing2D;

namespace YiboEcho;

internal sealed partial class ChatWindow
{
    private const int WorkspaceMenuWidth = 148;

    private ContextMenuStrip CreateWorkspaceMenu()
    {
        var menu = new WorkspaceContextMenu
        {
            Font = Font,
            BackColor = Surface,
            ForeColor = RailColor,
            ShowImageMargin = false,
            ShowCheckMargin = false,
            Padding = new Padding(5),
            DropShadowEnabled = false
        };
        menu.Renderer = new WorkspaceMenuRenderer();
        ClipRoundedContent(menu, 8);
        return menu;
    }

    private sealed class WorkspaceContextMenu : ContextMenuStrip
    {
        protected override Size MaxItemSize
        {
            get
            {
                var size = base.MaxItemSize;
                return new Size(Math.Max(size.Width, LogicalToDeviceUnits(WorkspaceMenuWidth)), size.Height);
            }
        }
    }

    private static ToolStripMenuItem MenuCommand(string text, string? glyph = null, EventHandler? action = null)
    {
        var item = new WorkspaceMenuItem(text, glyph);
        if (action is not null)
            item.Click += action;
        return item;
    }

    private sealed class WorkspaceMenuItem(string text, string? glyph) : ToolStripMenuItem(text)
    {
        internal string? Glyph { get; } = glyph;

        public override Size GetPreferredSize(Size constrainingSize)
        {
            var native = base.GetPreferredSize(constrainingSize);
            var textWidth = TextRenderer.MeasureText(Text, Font, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            var host = (Control?)Owner;
            var width = host?.LogicalToDeviceUnits(WorkspaceMenuWidth) ?? WorkspaceMenuWidth;
            var inset = host?.LogicalToDeviceUnits(56) ?? 56;
            var height = host?.LogicalToDeviceUnits(32) ?? 32;
            return new Size(Math.Max(native.Width, Math.Max(width, textWidth + inset)), Math.Max(height, native.Height));
        }
    }

    private sealed class WorkspaceMenuRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var fill = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Window : Surface);
            e.Graphics.FillRectangle(fill, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            var bounds = new RectangleF(1, 1, e.ToolStrip.Width - 2f, e.ToolStrip.Height - 2f);
            if (bounds.Width <= 0 || bounds.Height <= 0)
                return;
            var highContrast = SystemInformation.HighContrast;
            using var path = RoundedPath(bounds, highContrast ? 0 : e.ToolStrip.LogicalToDeviceUnits(7));
            using var edge = new Pen(highContrast ? SystemColors.WindowText : SurfaceOutline);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawPath(edge, path);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.ToolStrip is not { } strip || e.Item is not { Enabled: true } item || !(item.Selected || item.Pressed))
                return;
            var highContrast = SystemInformation.HighContrast;
            using var fill = new SolidBrush(highContrast ? SystemColors.Highlight : HoverFill);
            using var path = RoundedPath(new RectangleF(0, 0, item.Width, item.Height),
                highContrast ? 0 : strip.LogicalToDeviceUnits(5));
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.FillPath(fill, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.ToolStrip is not { } strip || e.Item is not { } item)
                return;
            var font = e.TextFont ?? strip.Font;
            var ink = !item.Enabled ? MutedInk : item.Selected || item.Pressed ? AccentInk : RailColor;
            if (SystemInformation.HighContrast)
                ink = !item.Enabled ? SystemColors.GrayText :
                    item.Selected || item.Pressed ? SystemColors.HighlightText : SystemColors.WindowText;

            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
            var glyph = item is ToolStripMenuItem { Checked: true } ? "\uE73E" :
                (item as WorkspaceMenuItem)?.Glyph;
            var labelStart = strip.LogicalToDeviceUnits(32);
            var right = strip.LogicalToDeviceUnits(18);
            if (glyph is not null)
            {
                using var glyphFont = new Font("Segoe MDL2 Assets", font.SizeInPoints);
                TextRenderer.DrawText(e.Graphics, glyph, glyphFont, new Rectangle(
                    strip.LogicalToDeviceUnits(9), 0, strip.LogicalToDeviceUnits(16), item.Height), ink,
                    flags | TextFormatFlags.HorizontalCenter);
            }
            TextRenderer.DrawText(e.Graphics, e.Text, font, new Rectangle(labelStart, 0,
                Math.Max(1, item.Width - labelStart - right), item.Height), ink, flags);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            if (e.ToolStrip is not { } strip || e.Item is not { } item)
                return;
            using var edge = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : Hairline);
            var indent = strip.LogicalToDeviceUnits(8);
            e.Graphics.DrawLine(edge, indent, item.Height / 2, item.Width - indent, item.Height / 2);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = SystemInformation.HighContrast
                ? e.Item?.Selected == true ? SystemColors.HighlightText : SystemColors.WindowText : MutedInk;
            if (e.Item is { Owner: { } strip } item)
            {
                var arrow = e.ArrowRectangle;
                arrow.X = item.Width - arrow.Width - strip.LogicalToDeviceUnits(9);
                e.ArrowRectangle = arrow;
            }
            base.OnRenderArrow(e);
        }
    }
}
