using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SteamIdle
{
    /// <summary>Colours and drawing shared by the window. A dark room; whatever is idling has its lamp on.</summary>
    static class Look
    {
        public static readonly Color
            Night = Color.FromArgb(27, 26, 43),      // window
            Dusk = Color.FromArgb(38, 37, 58),       // fields, buttons, hovered rows
            DuskHigh = Color.FromArgb(52, 50, 78),   // hovered buttons
            Rule = Color.FromArgb(46, 44, 68),       // lines
            Text = Color.FromArgb(236, 234, 244),
            Mist = Color.FromArgb(160, 157, 188),    // secondary text
            Lamp = Color.FromArgb(255, 195, 92),     // running, chosen
            LampHigh = Color.FromArgb(255, 210, 130),
            LampRow = Color.FromArgb(48, 42, 50),    // background of a running game
            Fault = Color.FromArgb(244, 140, 126);

        public static readonly float Scale = ScreenScale();

        static float ScreenScale()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }

        public static int Px(float size) { return (int)Math.Round(size * Scale); }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, RectangleF r, float radius, Color fill, Color border)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            r = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            using (GraphicsPath p = Round(r, radius))
            using (Brush b = new SolidBrush(fill))
            using (Pen pen = new Pen(border, Math.Max(1f, Scale)))
            {
                g.FillPath(b, p);
                if (border != fill) g.DrawPath(pen, p);
            }
            g.SmoothingMode = SmoothingMode.Default;
        }

        /// <summary>A tick box, used both in the list and in the settings bar.</summary>
        public static void DrawTick(Graphics g, Rectangle r, bool on, Color back)
        {
            FillRound(g, r, Px(4), on ? Lamp : back, on ? Lamp : Mist);
            if (!on) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(Night, r.Width / 8f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, new PointF[] {
                    new PointF(r.X + r.Width * 0.26f, r.Y + r.Height * 0.52f),
                    new PointF(r.X + r.Width * 0.44f, r.Y + r.Height * 0.69f),
                    new PointF(r.X + r.Width * 0.75f, r.Y + r.Height * 0.33f) });
            }
            g.SmoothingMode = SmoothingMode.Default;
        }

        [DllImport("dwmapi")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("uxtheme", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr window, string app, string ids);
        [DllImport("uxtheme", EntryPoint = "#135")]
        static extern int SetPreferredAppMode(int mode);

        /// <summary>Title bar in the window's own colour. Older Windows versions ignore what they do not know.</summary>
        public static void DarkTitleBar(IntPtr window)
        {
            int on = 1, colour = ColorTranslator.ToWin32(Night);
            DwmSetWindowAttribute(window, 20, ref on, 4);       // DWMWA_USE_IMMERSIVE_DARK_MODE
            DwmSetWindowAttribute(window, 35, ref colour, 4);   // DWMWA_CAPTION_COLOR, Windows 11
        }

        public static void DarkScrollBars(Control owner)
        {
            try { SetPreferredAppMode(1); }                // allow dark; not present on early Windows 10
            catch (EntryPointNotFoundException) { return; }
            foreach (Control c in owner.Controls)
                if (c is ScrollBar) SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
        }
    }

    /// <summary>Rounded flat button. Primary = the one filled with lamp light.</summary>
    sealed class SoftButton : Button
    {
        public bool Primary;
        bool hover, down;

        public SoftButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hover = down = false; base.OnMouseLeave(e); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; base.OnMouseDown(e); Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; base.OnMouseUp(e); Invalidate(); }

        public override Size GetPreferredSize(Size proposed)
        {
            Size t = TextRenderer.MeasureText(Text, Font);
            return new Size(t.Width + Padding.Horizontal, t.Height + Padding.Vertical);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent.BackColor);
            bool lit = hover && !down;
            Color fill = !Enabled ? Look.Dusk : Primary ? (lit ? Look.LampHigh : Look.Lamp) : lit ? Look.DuskHigh : Look.Dusk;
            Color text = !Enabled ? Color.FromArgb(112, 109, 140) : Primary ? Look.Night : Look.Text;
            bool focus = Focused && ShowFocusCues;
            Look.FillRound(e.Graphics, ClientRectangle, Look.Px(8), fill, focus ? (Primary ? Look.Text : Look.Lamp) : fill);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>Check box drawn either as a filter pill or as a tick with a label.</summary>
    sealed class SoftCheck : CheckBox
    {
        readonly bool pill;
        bool hover;

        public SoftCheck(bool pill)
        {
            this.pill = pill;
            AutoSize = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; base.OnMouseLeave(e); Invalidate(); }

        public override Size GetPreferredSize(Size proposed)
        {
            Size t = TextRenderer.MeasureText(Text, Font);
            return pill ? new Size(t.Width + Look.Px(24), Look.Px(36)) : new Size(t.Width + Look.Px(28), Look.Px(36));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            bool focus = Focused && ShowFocusCues;
            if (pill)
            {
                Color fill = Checked ? Look.LampRow : hover ? Look.Dusk : Look.Night;
                Look.FillRound(g, ClientRectangle, Height / 2f, fill, Checked || focus ? Look.Lamp : Look.DuskHigh);
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, Checked ? Look.Lamp : Look.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                return;
            }
            int box = Look.Px(18);
            Look.DrawTick(g, new Rectangle(1, (Height - box) / 2, box, box), Checked, hover || focus ? Look.DuskHigh : Look.Night);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(box + Look.Px(6), 0, Width - box, Height), hover || focus ? Look.Text : Look.Mist,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>Rounded field that holds a borderless input and lights its edge while that input has the focus.</summary>
    sealed class Field : Panel
    {
        readonly bool magnifier;

        public Field(bool magnifier)
        {
            this.magnifier = magnifier;
            BackColor = Look.Dusk;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnEnter(EventArgs e) { base.OnEnter(e); Invalidate(); }
        protected override void OnLeave(EventArgs e) { base.OnLeave(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent.BackColor);
            Look.FillRound(g, ClientRectangle, Look.Px(8), Look.Dusk, ContainsFocus ? Look.Lamp : Look.Dusk);
            if (!magnifier) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(Look.Mist, Look.Px(2)))
            {
                float s = Look.Scale, y = Height / 2f;
                g.DrawEllipse(pen, 13 * s, y - 7 * s, 10 * s, 10 * s);
                g.DrawLine(pen, 21.5f * s, y + 1.5f * s, 26 * s, y + 6 * s);
            }
        }
    }

    /// <summary>A game's picture, in full light and dimmed.</summary>
    sealed class Cover
    {
        public readonly Bitmap Lit, Dim;

        Cover(Bitmap lit, Bitmap dim) { Lit = lit; Dim = dim; }

        public static Size Size { get { return new Size(Look.Px(86), Look.Px(40)); } }

        /// <summary>Uses the pictures Steam already keeps on this computer. Null if it has none for this game.</summary>
        public static Cover Load(uint appId)
        {
            try
            {
                string file = FindPicture(appId);
                if (file == null) return null;
                using (Image source = Image.FromFile(file))
                    return new Cover(Render(source, 1f), Render(source, 0.5f));
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (OutOfMemoryException) { return null; }   // GDI+'s way of saying the picture is damaged
        }

        static string FindPicture(uint appId)
        {
            string steam = SteamEnv.InstallPath;
            if (steam == null) return null;
            string dir = Path.Combine(steam, @"appcache\librarycache\" + appId);
            if (!Directory.Exists(dir)) return null;
            string[] files = Directory.GetFiles(dir, "*.jpg", SearchOption.AllDirectories);
            foreach (string wanted in new string[] { "header_tchinese.jpg", "header.jpg", "library_hero.jpg", "library_600x900.jpg", "library_capsule.jpg" })
                foreach (string f in files)
                    if (Path.GetFileName(f).EndsWith(wanted, StringComparison.OrdinalIgnoreCase)) return f;
            return null;
        }

        static Bitmap Render(Image source, float light)
        {
            Size size = Size;
            // fill the frame, cropping whatever sticks out
            float zoom = Math.Max(size.Width / (float)source.Width, size.Height / (float)source.Height);
            float w = size.Width / zoom, h = size.Height / zoom;
            using (Bitmap flat = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(flat))
                using (ImageAttributes attributes = new ImageAttributes())
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    attributes.SetWrapMode(WrapMode.TileFlipXY);
                    // scale the colours down and add the rest from the background, like turning off the light
                    float add = 1 - light;
                    ColorMatrix m = new ColorMatrix();
                    m.Matrix00 = m.Matrix11 = m.Matrix22 = light;
                    m.Matrix40 = Look.Night.R / 255f * add;
                    m.Matrix41 = Look.Night.G / 255f * add;
                    m.Matrix42 = Look.Night.B / 255f * add;
                    attributes.SetColorMatrix(m);
                    g.DrawImage(source, new Rectangle(Point.Empty, size), (source.Width - w) / 2, (source.Height - h) / 2, w, h, GraphicsUnit.Pixel, attributes);
                }
                Bitmap round = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                using (Graphics g = Graphics.FromImage(round))
                using (TextureBrush brush = new TextureBrush(flat))
                using (GraphicsPath p = Look.Round(new RectangleF(0, 0, size.Width, size.Height), Look.Px(5)))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.FillPath(brush, p);
                }
                return round;
            }
        }
    }
}
