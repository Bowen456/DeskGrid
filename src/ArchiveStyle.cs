using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DeskOrganizer
{
    internal static class ArchiveStyle
    {
        public static readonly Color Ink = Color.FromArgb(18, 41, 46);
        public static readonly Color Accent = Color.FromArgb(0, 111, 103);
        public static readonly Color Line = Color.FromArgb(209, 224, 222);
        public static readonly Color Pale = Color.FromArgb(218, 237, 232);

        public static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            int diameter = radius * 2;
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class ArchiveButton : Button
    {
        public bool Primary { get; set; }
        public bool Navigation { get; set; }
        public bool Selected { get; set; }
        public string Symbol { get; set; }

        public ArchiveButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size text = TextRenderer.MeasureText(Text, Font);
            return new Size(text.Width + 26, Math.Max(38, text.Height + 15));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 20 || Height < 20) return;
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            bool hover = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
            Color fill = Navigation
                ? (Selected || hover ? ArchiveStyle.Pale : Parent.BackColor)
                : (Primary && Enabled ? (hover ? Color.FromArgb(0, 94, 87) : ArchiveStyle.Accent)
                : (hover ? Color.FromArgb(238, 247, 245) : Color.White));
            Color text = !Enabled ? Color.FromArgb(114, 131, 132)
                : (Primary ? Color.White : (Selected ? ArchiveStyle.Accent : ArchiveStyle.Ink));
            graphics.Clear(Parent.BackColor);
            using (var path = ArchiveStyle.Rounded(new Rectangle(1, 1, Width - 3, Height - 3), 8))
            using (var brush = new SolidBrush(fill))
            using (var border = new Pen(Focused && ShowFocusCues ? ArchiveStyle.Accent : ArchiveStyle.Line))
            {
                graphics.FillPath(brush, path);
                if ((!Navigation && (!Primary || !Enabled)) || (Focused && ShowFocusCues))
                    graphics.DrawPath(border, path);
            }
            const TextFormatFlags center = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            if (Navigation)
            {
                using (var glyph = new Font("Segoe MDL2 Assets", 11F))
                    TextRenderer.DrawText(graphics, Symbol, glyph, new Rectangle(12, 0, 25, Height), text, center);
                TextRenderer.DrawText(graphics, Text, Font, new Rectangle(44, 0, Width - 51, Height), text, center | TextFormatFlags.EndEllipsis);
            }
            else
                TextRenderer.DrawText(graphics, Text, Font, ClientRectangle, text, center | TextFormatFlags.HorizontalCenter);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }
    }

    internal sealed class ArchiveField : Panel
    {
        public ArchiveField()
        {
            Padding = new Padding(12, 8, 12, 0);
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 20 || Height < 20) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = ArchiveStyle.Rounded(new Rectangle(1, 1, Width - 3, Height - 3), 8))
            using (var border = new Pen(ArchiveStyle.Line))
            {
                e.Graphics.FillPath(Brushes.White, path);
                e.Graphics.DrawPath(border, path);
            }
        }
    }

    internal sealed class ArchiveMark : Control
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = ArchiveStyle.Rounded(new Rectangle(0, 0, Width, Height), 8))
            using (var brush = new SolidBrush(ArchiveStyle.Accent))
            {
                e.Graphics.FillPath(brush, path);
                int size = Math.Max(4, Width / 6);
                int start = (Width - 2 * size - 3) / 2;
                for (int y = 0; y < 2; y++)
                    for (int x = 0; x < 2; x++)
                        e.Graphics.FillRectangle(Brushes.White, start + x * (size + 3), start + y * (size + 3), size, size);
            }
        }
    }
}
