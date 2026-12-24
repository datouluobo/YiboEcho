using System.Drawing.Drawing2D;

namespace YiboEcho;

internal sealed partial class ChatWindow
{
    private static readonly Color MutedInk = Color.FromArgb(106, 111, 122);
    private static readonly Color AccentInk = Color.FromArgb(25, 28, 34);
    private static readonly Color SelectionFill = Color.FromArgb(235, 237, 241);
    private static readonly Color SelectionOutline = Color.FromArgb(206, 210, 218);
    private static readonly Color HoverFill = Color.FromArgb(243, 244, 246);
    private static readonly Color SurfaceOutline = Color.FromArgb(224, 226, 231);
    private static readonly Color FocusOutline = Color.FromArgb(150, 156, 168);
    private static readonly Color Surface = Color.White;
    private const int ControlHeight = 34;
    private const int ControlGap = 6;
    private const int ControlRadius = 7;
    private const int ControlRowHeight = 44;

    private static TableLayoutPanel TextField(TextBox input)
    {
        var field = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = 1, Height = ControlHeight, Width = input.Width,
            BackColor = Surface, Padding = new Padding(9, 0, 9, 0), Margin = new Padding(0, 0, ControlGap, 0)
        };
        field.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        field.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        input.BorderStyle = BorderStyle.None;
        input.BackColor = Surface;
        input.Dock = DockStyle.None;
        input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        input.Margin = Padding.Empty;
        field.Controls.Add(input, 0, 0);
        RoundSurface(field, ControlRadius, SurfaceOutline, input);
        input.GotFocus += (_, _) => field.Invalidate();
        input.LostFocus += (_, _) => field.Invalidate();
        return field;
    }

    private static void StyleChoice(ComboBox choice)
    {
        choice.DrawMode = DrawMode.OwnerDrawFixed;
        choice.Margin = new Padding(0, 0, ControlGap, 0);
        choice.BackColor = Surface;
        choice.ForeColor = RailColor;
        void ResizeItems() => choice.ItemHeight = choice.LogicalToDeviceUnits(ControlHeight - 6);
        ResizeItems();
        choice.HandleCreated += (_, _) => ResizeItems();
        choice.DpiChangedAfterParent += (_, _) => ResizeItems();
        choice.DrawItem += (_, args) =>
        {
            if (args.Index < 0)
                return;
            var selected = (args.State & DrawItemState.Selected) != 0 && !args.State.HasFlag(DrawItemState.ComboBoxEdit);
            var fill = selected ? SelectionFill : Surface;
            var ink = choice.Enabled ? RailColor : MutedInk;
            if (SystemInformation.HighContrast)
            {
                fill = selected ? SystemColors.Highlight : SystemColors.Window;
                ink = !choice.Enabled ? SystemColors.GrayText : selected ? SystemColors.HighlightText : SystemColors.WindowText;
            }
            using var background = new SolidBrush(fill);
            args.Graphics.FillRectangle(background, args.Bounds);
            var text = Rectangle.Inflate(args.Bounds, -choice.LogicalToDeviceUnits(7), 0);
            TextRenderer.DrawText(args.Graphics, choice.GetItemText(choice.Items[args.Index]), choice.Font, text, ink,
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            args.DrawFocusRectangle();
        };
    }

    private static GraphicsPath RoundedPath(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(2 * radius, Math.Min(bounds.Width, bounds.Height));
        if (diameter < 2)
        {
            path.AddRectangle(bounds);
            return path;
        }
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void RoundSurface(Control control, int radius, Color? outline = null, Control? focusTarget = null)
    {
        control.Resize += (_, _) => control.Invalidate();
        control.DpiChangedAfterParent += (_, _) => control.Invalidate();
        control.ParentChanged += (_, _) => control.Invalidate();
        control.Paint += (_, args) =>
        {
            if (control.Width < 2 || control.Height < 2)
                return;
            var bounds = new RectangleF(.5f, .5f, control.Width - 1f, control.Height - 1f);
            using var pen = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText :
                focusTarget?.Focused == true ? FocusOutline : outline ?? Hairline);
            using var path = RoundedPath(bounds, SystemInformation.HighContrast ? 0 : control.LogicalToDeviceUnits(radius));
            using var fill = new SolidBrush(control.BackColor);
            using var behind = new SolidBrush(control.Parent?.BackColor ?? Paper);
            args.Graphics.FillRectangle(behind, args.ClipRectangle);
            var previousSmoothing = args.Graphics.SmoothingMode;
            args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            args.Graphics.FillPath(fill, path);
            args.Graphics.DrawPath(pen, path);
            args.Graphics.SmoothingMode = previousSmoothing;
        };
    }

    // Keep native child windows inside the rounded surface without clipping its painted outline.
    private static void ClipRoundedContent(Control control, int radius)
    {
        void Reshape()
        {
            if (control.Width < 2 || control.Height < 2)
                return;
            var previous = control.Region;
            using var path = RoundedPath(control.ClientRectangle, control.LogicalToDeviceUnits(radius));
            control.Region = SystemInformation.HighContrast ? null : new Region(path);
            previous?.Dispose();
        }
        control.SizeChanged += (_, _) => Reshape();
        control.DpiChangedAfterParent += (_, _) => Reshape();
        Reshape();
    }

    private sealed class WorkspaceToggle : CheckBox
    {
        private bool hovered;

        public override Size GetPreferredSize(Size proposedSize)
        {
            var text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            return new Size(Math.Max(LogicalToDeviceUnits(88), text.Width + LogicalToDeviceUnits(32)),
                LogicalToDeviceUnits(ControlHeight));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var fill = Checked ? (hovered ? SelectionFill : SoftButton) : hovered ? HoverFill : Surface;
            var ink = Checked ? AccentInk : MutedInk;
            var line = Checked ? SelectionOutline : Hairline;
            if (SystemInformation.HighContrast)
            {
                fill = Checked ? SystemColors.Highlight : SystemColors.Window;
                ink = Checked ? SystemColors.HighlightText : SystemColors.WindowText;
                line = SystemColors.WindowText;
            }
            if (!Enabled)
                ink = SystemInformation.HighContrast ? SystemColors.GrayText : MutedInk;

            e.Graphics.Clear(Parent?.BackColor ?? Surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var edge = new Pen(line);
            using var brush = new SolidBrush(fill);
            using var shape = RoundedPath(new RectangleF(.5f, .5f, Width - 1f, Height - 1f),
                SystemInformation.HighContrast ? 0 : LogicalToDeviceUnits(ControlRadius));
            e.Graphics.FillPath(brush, shape);
            e.Graphics.DrawPath(edge, shape);

            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(e.Graphics, Checked ? "✓" : "○", Font,
                new Rectangle(LogicalToDeviceUnits(8), 0, LogicalToDeviceUnits(14), Height), ink, flags);
            var start = LogicalToDeviceUnits(23);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(start, 0,
                Math.Max(1, Width - start - LogicalToDeviceUnits(6)), Height), ink, flags);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3), ink, fill);
        }

        protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    }
}
