using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

// Windows 11 색. 시스템의 밝은/어두운 모드와 강조색을 따른다.
static class Theme
{
    public static bool Dark { get; private set; }
    public static Color Back, Card, CardHover, CardPressed, Border, Text, SubText, Accent, OnAccent, WarnBack, Warn, MenuBack, MenuHover, Track;

    static readonly Dictionary<(float, bool), Font> fonts = new Dictionary<(float, bool), Font>();

    static Theme() => Load();

    public static void Load()
    {
        if (SystemInformation.HighContrast)
        {
            Dark = SystemColors.Window.GetBrightness() < 0.5f;
            Back = Card = WarnBack = MenuBack = SystemColors.Window;
            CardHover = CardPressed = MenuHover = SystemColors.Window;
            Border = Text = SubText = Warn = Track = SystemColors.WindowText;
            Accent = SystemColors.Highlight;
            OnAccent = SystemColors.HighlightText;
            return;
        }
        const string personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        Dark = Registry.GetValue(personalize, "AppsUseLightTheme", 1) is int light && light == 0;
        if (Dark)
        {
            Back = Rgb(0x202020); Card = Rgb(0x2B2B2B); CardHover = Rgb(0x323232); CardPressed = Rgb(0x272727); Border = Rgb(0x3A3A3A);
            Text = Rgb(0xFFFFFF); SubText = Rgb(0xC5C5C5); Track = Rgb(0x9E9E9E);
            WarnBack = Rgb(0x433519); Warn = Rgb(0xFCE100); MenuBack = Rgb(0x2C2C2C); MenuHover = Rgb(0x3A3A3A);
        }
        else
        {
            Back = Rgb(0xF3F3F3); Card = Rgb(0xFBFBFB); CardHover = Rgb(0xF6F6F6); CardPressed = Rgb(0xF0F0F0); Border = Rgb(0xE0E0E0);
            Text = Rgb(0x1A1A1A); SubText = Rgb(0x5D5D5D); Track = Rgb(0x868686);
            WarnBack = Rgb(0xFFF4CE); Warn = Rgb(0x9D5D00); MenuBack = Rgb(0xF9F9F9); MenuHover = Rgb(0xEDEDED);
        }
        // 강조색은 밝기 순서로 8개가 저장돼 있다. Windows 11은 어두운 모드에서 2번째, 밝은 모드에서 5번째를 쓴다.
        var palette = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null) as byte[];
        var offset = Dark ? 4 : 16;
        Accent = palette != null && palette.Length >= 32 ? Color.FromArgb(palette[offset], palette[offset + 1], palette[offset + 2])
            : Rgb(Dark ? 0x60CDFF : 0x005FB8);
        OnAccent = Accent.R * 0.299 + Accent.G * 0.587 + Accent.B * 0.114 > 150 ? Color.Black : Color.White;
    }

    static Color Rgb(int value) => Color.FromArgb(0xFF, Color.FromArgb(value));

    public static Color Mix(Color color, Color other, double amount) => Color.FromArgb(
        (int)(color.R + (other.R - color.R) * amount), (int)(color.G + (other.G - color.G) * amount), (int)(color.B + (other.B - color.B) * amount));

    // 글꼴은 계속 다시 쓰므로 지우지 않는다.
    public static Font Font(float pixels, bool bold = false)
    {
        if (!fonts.TryGetValue((pixels, bold), out var font))
            fonts[(pixels, bold)] = font = new Font("Malgun Gothic", pixels, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        return font;
    }

    public static GraphicsPath Round(RectangleF box, float radius)
    {
        var path = new GraphicsPath();
        var size = Math.Min(radius * 2, Math.Min(box.Width, box.Height));
        path.AddArc(box.X, box.Y, size, size, 180, 90);
        path.AddArc(box.Right - size, box.Y, size, size, 270, 90);
        path.AddArc(box.Right - size, box.Bottom - size, size, size, 0, 90);
        path.AddArc(box.X, box.Bottom - size, size, size, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRound(Graphics graphics, RectangleF box, float radius, Color fill, Color? border = null, float width = 1)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        // 테두리가 상자 안쪽에 들어오도록 반 픽셀씩 줄인다.
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        if (border != null) box.Inflate(-width / 2, -width / 2);
        using (var path = Round(box, radius))
        {
            using (var brush = new SolidBrush(fill)) graphics.FillPath(brush, path);
            if (border is Color color)
                using (var pen = new Pen(color, width)) graphics.DrawPath(pen, path);
        }
    }

    public static void DrawText(Graphics graphics, string text, Font font, Rectangle box, Color color, TextFormatFlags flags = TextFormatFlags.Left) =>
        TextRenderer.DrawText(graphics, text, font, box, color, flags | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

    public static int TextWidth(string text, Font font) =>
        TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
}

enum Glyph { Monitor, Gear, Back, More, Check, Warning }

static class Glyphs
{
    // 20x20 칸에 그린 선 아이콘
    public static void Draw(Graphics graphics, Glyph glyph, RectangleF box, Color color)
    {
        var state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.TranslateTransform(box.X, box.Y);
        graphics.ScaleTransform(box.Width / 20, box.Height / 20);
        using (var brush = new SolidBrush(color))
        using (var pen = new Pen(color, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            switch (glyph)
            {
                case Glyph.Monitor:
                    using (var screen = Theme.Round(new RectangleF(2, 3, 16, 11), 2)) graphics.DrawPath(pen, screen);
                    graphics.DrawLines(pen, new[] { new PointF(10, 14), new PointF(10, 17) });
                    graphics.DrawLine(pen, 6.5f, 17, 13.5f, 17);
                    break;
                case Glyph.Gear:
                    graphics.DrawEllipse(pen, 7.3f, 7.3f, 5.4f, 5.4f);
                    graphics.DrawPolygon(pen, Enumerable.Range(0, 32).Select(index =>
                    {
                        var radius = index % 4 < 2 ? 8.2 : 6.2;
                        var angle = (index + (index % 4 < 2 ? (index % 2 == 0 ? 0.2 : -0.2) : 0) - 0.5) * Math.PI / 16;
                        return new PointF((float)(10 + radius * Math.Sin(angle)), (float)(10 - radius * Math.Cos(angle)));
                    }).ToArray());
                    break;
                case Glyph.Back:
                    graphics.DrawLine(pen, 3.5f, 10, 16.5f, 10);
                    graphics.DrawLines(pen, new[] { new PointF(9, 4.5f), new PointF(3.5f, 10), new PointF(9, 15.5f) });
                    break;
                case Glyph.More:
                    foreach (var x in new[] { 4.5f, 10, 15.5f }) graphics.FillEllipse(brush, x - 1.3f, 8.7f, 2.6f, 2.6f);
                    break;
                case Glyph.Check:
                    graphics.DrawLines(pen, new[] { new PointF(4, 10.5f), new PointF(8, 14.5f), new PointF(16, 6) });
                    break;
                case Glyph.Warning:
                    graphics.DrawPolygon(pen, new[] { new PointF(10, 3), new PointF(18, 17), new PointF(2, 17) });
                    graphics.DrawLine(pen, 10, 8, 10, 12);
                    graphics.FillEllipse(brush, 9.1f, 13.6f, 1.8f, 1.8f);
                    break;
            }
        graphics.Restore(state);
    }
}

// 창과 메뉴에 쓰는 Windows 기능. 지원하지 않는 버전에서는 조용히 무시된다.
static class Native
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point point, int flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window, out Rect rect);

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    public static readonly bool Windows11 = Build() >= 22000;

    static int Build() =>
        int.TryParse(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "0") as string, out var build) ? build : 0;

    static void Set(IntPtr window, int attribute, int value) => DwmSetWindowAttribute(window, attribute, ref value, sizeof(int));

    public static void StyleTitleBar(IntPtr window)
    {
        const int darkMode = 20, captionColor = 35, defaultColor = -1;
        Set(window, darkMode, Theme.Dark ? 1 : 0);
        Set(window, captionColor, SystemInformation.HighContrast ? defaultColor : ColorTranslator.ToWin32(Theme.Back));
    }

    public static void StyleMenu(IntPtr window)
    {
        const int corner = 33, borderColor = 34, round = 2;
        Set(window, corner, round);
        Set(window, borderColor, ColorTranslator.ToWin32(Theme.Border));
    }

    public static float ScaleAt(Point point) =>
        GetDpiForMonitor(MonitorFromPoint(point, 2), 0, out var dpi, out _) == 0 ? dpi / 96f : 1;

    public static float ScaleOf(IntPtr window) => GetDpiForWindow(window) is uint dpi && dpi > 0 ? dpi / 96f : 1;

    // ClientSize는 창이 있는 화면의 배율을 모르고 계산하므로, 실제 크기를 재서 맞춘다.
    public static void ResizeClient(Form form, Size size)
    {
        GetClientRect(form.Handle, out var client);
        form.Size += size - new Size(client.Right, client.Bottom);
    }
}

// 둥근 선택 표시와 넉넉한 간격의 메뉴
sealed class MenuRenderer : ToolStripProfessionalRenderer
{
    readonly float scale;

    MenuRenderer(float scale) { this.scale = scale; RoundedEdges = false; }

    // 메뉴를 열 때마다 불러서 지금 테마와 화면 배율에 맞춘다.
    public static void Apply(ToolStripDropDownMenu menu, float scale)
    {
        menu.Renderer = new MenuRenderer(scale);
        menu.Font = Theme.Font(14 * scale);
        menu.BackColor = Theme.MenuBack;
        menu.ForeColor = Theme.Text;
        menu.Padding = new Padding(0, (int)(4 * scale), 0, (int)(4 * scale));
        menu.HandleCreated -= Created;
        menu.HandleCreated += Created;
        if (menu.IsHandleCreated) Native.StyleMenu(menu.Handle);
        foreach (ToolStripItem item in menu.Items)
        {
            if (item is ToolStripSeparator) continue;
            item.Padding = new Padding(0, (int)(6 * scale), 0, (int)(6 * scale));
            if (item is ToolStripMenuItem parent && parent.HasDropDownItems) Apply((ToolStripDropDownMenu)parent.DropDown, scale);
        }
    }

    static void Created(object sender, EventArgs e) => Native.StyleMenu(((Control)sender).Handle);

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Theme.MenuBack);

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        // Windows 11에서는 DWM이 둥근 테두리를 그린다.
        if (Native.Windows11) return;
        using (var pen = new Pen(Theme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Enabled || !(e.Item.Selected || e.Item.Pressed)) return;
        var box = new RectangleF(4 * scale, scale, e.Item.Width - 8 * scale, e.Item.Height - 2 * scale);
        Theme.FillRound(e.Graphics, box, 4 * scale, Theme.MenuHover, SystemInformation.HighContrast ? Theme.Accent : (Color?)null);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var size = 16 * scale;
        var box = e.ImageRectangle;
        Glyphs.Draw(e.Graphics, Glyph.Check, new RectangleF(box.X + (box.Width - size) / 2 + 2 * scale, (e.Item.Height - size) / 2, size, size), Theme.Text);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        // 오른쪽의 단축키도 이 함수로 그린다.
        e.TextColor = e.Item.Enabled && e.Text == e.Item.Text ? Theme.Text : Theme.SubText;
        var flags = e.TextFormat | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, new Rectangle(e.TextRectangle.X, 0, e.TextRectangle.Width, e.Item.Height), e.TextColor, flags);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        float x = e.ArrowRectangle.X + e.ArrowRectangle.Width / 2f - 3 * scale, y = e.Item.Height / 2f, size = 4 * scale;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(Theme.SubText, 1.2f * scale))
            e.Graphics.DrawLines(pen, new[] { new PointF(x, y - size), new PointF(x + size, y), new PointF(x, y + size) });
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, 0, e.Item.Height / 2, e.Item.Width, e.Item.Height / 2);
    }
}
