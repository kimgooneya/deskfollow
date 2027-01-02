using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

// 두 앱이 함께 쓰는 색(mac/main.swift의 Theme과 같은 값). 시스템의 밝은/어두운 모드를 따른다.
static class Theme
{
    public static bool Dark { get; private set; }
    public static Color Back, Card, Hover, Pressed, Border, Field, Text, SubText, Accent, OnAccent, AccentText, Tint, Badge, WarnBack, Warn, Track;

    static readonly Dictionary<(string, float, bool), Font> fonts = new Dictionary<(string, float, bool), Font>();

    static Theme() => Load();

    public static void Load()
    {
        if (SystemInformation.HighContrast)
        {
            Dark = SystemColors.Window.GetBrightness() < 0.5f;
            Back = Card = WarnBack = Hover = Pressed = Tint = Badge = SystemColors.Window;
            Border = Field = Text = SubText = Warn = Track = AccentText = SystemColors.WindowText;
            Accent = SystemColors.Highlight;
            OnAccent = SystemColors.HighlightText;
            return;
        }
        const string personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        Dark = Registry.GetValue(personalize, "AppsUseLightTheme", 1) is int light && light == 0;
        if (Dark)
        {
            Back = Rgb(0x1D1E22); Card = Rgb(0x292B30); Hover = Rgb(0x35383F); Pressed = Rgb(0x3D4048); Border = Rgb(0x3C3F47); Field = Rgb(0x555963);
            Text = Rgb(0xF5F6F8); SubText = Rgb(0xABB0BB); Track = Rgb(0x6D7380); Badge = Rgb(0x3D4048);
            Accent = Rgb(0x3D6EE8); AccentText = Rgb(0x9DB9FF); Tint = Rgb(0x2D3A5C); WarnBack = Rgb(0x40351E); Warn = Rgb(0xFFC65C);
        }
        else
        {
            Back = Rgb(0xF5F6F8); Card = Rgb(0xFFFFFF); Hover = Rgb(0xF1F2F5); Pressed = Rgb(0xE6E8ED); Border = Rgb(0xE2E5EB); Field = Rgb(0xCDD2DB);
            Text = Rgb(0x171A21); SubText = Rgb(0x5C6370); Track = Rgb(0xA3AAB8); Badge = Rgb(0xECEEF2);
            Accent = Rgb(0x2B5FE3); AccentText = Rgb(0x2B5FE3); Tint = Rgb(0xE7EEFF); WarnBack = Rgb(0xFFF3D6); Warn = Rgb(0x9A5B00);
        }
        OnAccent = Color.White;
    }

    static Color Rgb(int value) => Color.FromArgb(0xFF, Color.FromArgb(value));

    public static Color Mix(Color color, Color other, double amount) => Color.FromArgb(
        (int)(color.R + (other.R - color.R) * amount), (int)(color.G + (other.G - color.G) * amount), (int)(color.B + (other.B - color.B) * amount));

    // 같은 한자도 언어마다 모양이 달라 그 언어의 글꼴을 쓴다. 모두 Windows에 들어 있다.
    static string Family(string language) => language == "ko" ? "Malgun Gothic" : language == "ja" ? "Yu Gothic UI"
        : language == "zh-Hans" ? "Microsoft YaHei UI" : language == "zh-Hant" ? "Microsoft JhengHei UI" : "Segoe UI";

    // 글꼴은 계속 다시 쓰므로 지우지 않는다. language가 없으면 지금 언어의 글꼴이다.
    public static Font Font(float pixels, bool bold = false, string language = null)
    {
        var family = Family(language ?? L10n.Current);
        if (!fonts.TryGetValue((family, pixels, bold), out var font))
            fonts[(family, pixels, bold)] = font = new Font(family, pixels, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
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

enum Glyph { Gear, More, Check, Chevron, Warning, Close }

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
                case Glyph.Gear:
                    graphics.DrawEllipse(pen, 7.3f, 7.3f, 5.4f, 5.4f);
                    graphics.DrawPolygon(pen, Enumerable.Range(0, 32).Select(index =>
                    {
                        var radius = index % 4 < 2 ? 8.2 : 6.2;
                        var angle = (index + (index % 4 < 2 ? (index % 2 == 0 ? 0.2 : -0.2) : 0) - 0.5) * Math.PI / 16;
                        return new PointF((float)(10 + radius * Math.Sin(angle)), (float)(10 - radius * Math.Cos(angle)));
                    }).ToArray());
                    break;
                case Glyph.Chevron:
                    graphics.DrawLines(pen, new[] { new PointF(6, 8), new PointF(10, 12), new PointF(14, 8) });
                    break;
                case Glyph.More:
                    foreach (var x in new[] { 4.5f, 10, 15.5f }) graphics.FillEllipse(brush, x - 1.3f, 8.7f, 2.6f, 2.6f);
                    break;
                case Glyph.Check:
                    graphics.DrawLines(pen, new[] { new PointF(4, 10.5f), new PointF(8, 14.5f), new PointF(16, 6) });
                    break;
                case Glyph.Close:
                    graphics.DrawLine(pen, 5, 5, 15, 15);
                    graphics.DrawLine(pen, 15, 5, 5, 15);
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

    // 메뉴와 패널의 모서리를 둥글게 한다.
    public static void StylePopup(IntPtr window)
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
        if (form.FormBorderStyle == FormBorderStyle.None)
        {
            form.Size = size;
            return;
        }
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
        menu.BackColor = Theme.Card;
        menu.ForeColor = Theme.Text;
        menu.Padding = new Padding(0, (int)(4 * scale), 0, (int)(4 * scale));
        menu.HandleCreated -= Created;
        menu.HandleCreated += Created;
        if (menu.IsHandleCreated) Native.StylePopup(menu.Handle);
        foreach (ToolStripItem item in menu.Items)
        {
            if (item is ToolStripSeparator) continue;
            item.Padding = new Padding(0, (int)(6 * scale), 0, (int)(6 * scale));
            if (item is ToolStripMenuItem parent && parent.HasDropDownItems) Apply((ToolStripDropDownMenu)parent.DropDown, scale);
        }
    }

    static void Created(object sender, EventArgs e) => Native.StylePopup(((Control)sender).Handle);

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Theme.Card);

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
        Theme.FillRound(e.Graphics, box, 4 * scale, Theme.Hover, SystemInformation.HighContrast ? Theme.Accent : (Color?)null);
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
