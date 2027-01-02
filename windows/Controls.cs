using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

// 테마와 화면 배율이 바뀌면 다시 배치하는 창. 크기는 모두 100% 기준으로 적고 S로 바꾼다.
abstract class ModernForm : Form
{
    public float Ratio { get; private set; } = 1;

    protected ModernForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        DoubleBuffered = true;
        Icon = AppIcon();
        StartPosition = FormStartPosition.Manual;
        SystemEvents.UserPreferenceChanged += PreferenceChanged;
    }

    public static Icon AppIcon(int size = 32)
    {
        using (var stream = typeof(ModernForm).Assembly.GetManifestResourceStream("app.ico")) return new Icon(stream, size, size);
    }

    public int S(double value) => (int)Math.Round(value * Ratio);

    // 내용을 배치하고 창 안쪽 크기를 돌려준다.
    protected abstract Size Arrange();

    public void Relayout()
    {
        if (!IsHandleCreated || IsDisposed) return;
        SuspendLayout();
        var size = Arrange();
        ResumeLayout();
        Native.ResizeClient(this, size);
        Invalidate(true);
    }

    protected void CenterOn(Rectangle area) => Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);

    void ApplyTheme()
    {
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Native.StyleTitleBar(Handle);
        Relayout();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Ratio = Native.ScaleOf(Handle);
        ApplyTheme();
    }

    void PreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color && e.Category != UserPreferenceCategory.Accessibility) return;
        if (!IsHandleCreated) return;
        BeginInvoke((Action)(() => { Theme.Load(); ApplyTheme(); }));
    }

    protected override void WndProc(ref Message message)
    {
        const int dpiChanged = 0x02E0;
        if (message.Msg == dpiChanged)
        {
            Ratio = ((int)message.WParam & 0xFFFF) / 96f;
            var suggested = (Native.Rect)message.GetLParam(typeof(Native.Rect));
            Location = new Point(suggested.Left, suggested.Top);
            Relayout();
            return;
        }
        base.WndProc(ref message);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) SystemEvents.UserPreferenceChanged -= PreferenceChanged;
    }
}

// 줄바꿈되는 글
class TextBlock : Label
{
    public float Pixels = 14;
    public bool Strong, Secondary;

    const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    public TextBlock() { AutoSize = false; SetStyle(ControlStyles.OptimizedDoubleBuffer, true); }

    protected float Ratio => (FindForm() as ModernForm)?.Ratio ?? 1;
    protected Font TextFont => Theme.Font(Pixels * Ratio, Strong);

    public virtual int HeightFor(int width) => TextRenderer.MeasureText(Text == "" ? " " : Text, TextFont, new Size(width, int.MaxValue), Flags).Height;

    public int Place(int x, int y, int width)
    {
        SetBounds(x, y, width, HeightFor(width));
        return Bottom;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Back);
        TextRenderer.DrawText(e.Graphics, Text, TextFont, ClientRectangle, Secondary ? Theme.SubText : Theme.Text, Flags);
    }
}

// 노란 경고 띠
sealed class WarningBar : TextBlock
{
    int S(double value) => (int)Math.Round(value * Ratio);

    Rectangle TextBox(int width, int height) => new Rectangle(S(44), S(12), width - S(56), height - S(24));

    public override int HeightFor(int width) => TextRenderer.MeasureText(Text, TextFont, new Size(TextBox(width, 0).Width, int.MaxValue),
        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Height + S(24);

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Back);
        Theme.FillRound(e.Graphics, ClientRectangle, S(6), Theme.WarnBack, Theme.Border, Math.Max(1, S(1)));
        Glyphs.Draw(e.Graphics, Glyph.Warning, new RectangleF(S(14), S(12), S(18), S(18)), Theme.Warn);
        TextRenderer.DrawText(e.Graphics, Text, TextFont, TextBox(Width, Height), Theme.Text, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
    }
}

// 직접 그리는 버튼들의 공통 부분. 키보드와 화면 낭독기는 원래 Button의 것을 쓴다.
abstract class FlatControl : Button
{
    protected bool Hovered, Held;

    protected FlatControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        UseMnemonic = false;
    }

    protected float Ratio => (FindForm() as ModernForm)?.Ratio ?? 1;
    protected int S(double value) => (int)Math.Round(value * Ratio);

    protected override void OnMouseEnter(EventArgs e) { Hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { Hovered = Held = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { Held = e.Button == MouseButtons.Left; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { Held = false; Invalidate(); base.OnMouseUp(e); }

    protected abstract void Draw(Graphics graphics);

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Back);
        Draw(e.Graphics);
        if (!Focused || !ShowFocusCues) return;
        var width = Math.Max(2, S(2));
        var box = RectangleF.Inflate(ClientRectangle, -width / 2f, -width / 2f);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.Round(box, S(6)))
        using (var pen = new Pen(Theme.Text, width)) e.Graphics.DrawPath(pen, path);
    }
}

// 일반 버튼과 강조 버튼
sealed class ModernButton : FlatControl
{
    public bool Primary;

    public int NaturalWidth => Math.Max(S(96), Theme.TextWidth(Text, Theme.Font(14 * Ratio)) + S(32));

    protected override void Draw(Graphics graphics)
    {
        var fill = Primary
            ? Theme.Mix(Theme.Accent, Theme.Back, !Enabled ? 0.6 : Held ? 0.2 : Hovered ? 0.1 : 0)
            : Held ? Theme.CardPressed : Hovered ? Theme.CardHover : Theme.Card;
        Theme.FillRound(graphics, ClientRectangle, S(4), fill, Primary ? fill : Theme.Border, Math.Max(1, S(1)));
        Theme.DrawText(graphics, Text, Theme.Font(14 * Ratio), ClientRectangle, Primary ? Theme.OnAccent : Theme.Text, TextFormatFlags.HorizontalCenter);
    }
}

// 배경 없는 아이콘 버튼
sealed class IconButton : FlatControl
{
    readonly Glyph glyph;

    public IconButton(Glyph glyph, string name) { this.glyph = glyph; AccessibleName = name; }

    protected override void Draw(Graphics graphics)
    {
        if (Hovered) Theme.FillRound(graphics, ClientRectangle, S(4), Held ? Theme.Card : Theme.MenuHover);
        var size = S(18);
        Glyphs.Draw(graphics, glyph, new RectangleF((Width - size) / 2f, (Height - size) / 2f, size, size), Theme.Text);
    }
}

// 포트 하나. 지금 보고 있는 포트는 강조색으로 채운다. 오른쪽의 ⋯를 누르거나 오른쪽 클릭하면 메뉴가 나온다.
sealed class PortCard : FlatControl
{
    public byte Code;
    public string Title, Detail, Shortcut;
    bool current, overMore;

    public bool IsCurrent
    {
        get => current;
        set
        {
            current = value;
            AccessibleName = $"{Title}, {Detail}{(value ? ", 현재 입력" : "")}";
            Invalidate();
        }
    }

    Rectangle More => new Rectangle(Width - S(44), (Height - S(32)) / 2, S(32), S(32));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (overMore != More.Contains(e.Location)) { overMore = !overMore; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { overMore = false; base.OnMouseLeave(e); }

    protected override void OnClick(EventArgs e)
    {
        // Enter나 스페이스로 누른 것은 마우스 위치와 상관없이 전환이다.
        if (e is MouseEventArgs mouse && More.Contains(mouse.Location))
            ContextMenuStrip.Show(this, new Point(More.Right, More.Bottom), ToolStripDropDownDirection.BelowLeft);
        else base.OnClick(e);
    }

    protected override void Draw(Graphics graphics)
    {
        var fill = current ? Theme.Mix(Theme.Accent, Theme.Back, Held && !overMore ? 0.2 : Hovered && !overMore ? 0.1 : 0)
            : Held && !overMore ? Theme.CardPressed : Hovered && !overMore ? Theme.CardHover : Theme.Card;
        var text = current ? Theme.OnAccent : Theme.Text;
        var sub = current ? Theme.Mix(Theme.OnAccent, fill, 0.15) : Theme.SubText;
        Theme.FillRound(graphics, ClientRectangle, S(6), fill, current ? fill : Theme.Border, Math.Max(1, S(1)));
        Glyphs.Draw(graphics, Glyph.Monitor, new RectangleF(S(18), (Height - S(22)) / 2f, S(22), S(22)), text);

        if (overMore) Theme.FillRound(graphics, More, S(4), current ? Theme.Mix(fill, Theme.OnAccent, 0.15) : Theme.MenuHover);
        Glyphs.Draw(graphics, Glyph.More, new RectangleF(More.X + S(7), More.Y + S(7), S(18), S(18)), text);

        var small = Theme.Font(12 * Ratio);
        var right = More.X - S(8);
        if (Shortcut != "")
        {
            var width = Theme.TextWidth(Shortcut, small);
            Theme.DrawText(graphics, Shortcut, small, new Rectangle(right - width, 0, width, Height), sub);
            right -= width + S(12);
        }
        var left = S(56);
        if (Detail == "") Theme.DrawText(graphics, Title, Theme.Font(15 * Ratio, true), new Rectangle(left, 0, right - left, Height), text);
        else
        {
            Theme.DrawText(graphics, Title, Theme.Font(15 * Ratio, true), new Rectangle(left, S(10), right - left, S(24)), text);
            Theme.DrawText(graphics, Detail, small, new Rectangle(left, S(34), right - left, S(20)), sub);
        }
    }
}

// 설명과 스위치가 있는 설정 한 줄
sealed class SwitchRow : CheckBox
{
    public string Detail = "";
    bool hovered;

    public SwitchRow()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        AutoSize = false;
        UseMnemonic = false;
    }

    protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var ratio = (FindForm() as ModernForm)?.Ratio ?? 1;
        int S(double value) => (int)Math.Round(value * ratio);
        var graphics = e.Graphics;
        graphics.Clear(Theme.Back);
        Theme.FillRound(graphics, ClientRectangle, S(6), hovered ? Theme.CardHover : Theme.Card, Theme.Border, Math.Max(1, S(1)));

        var track = new RectangleF(Width - S(56), (Height - S(20)) / 2f, S(40), S(20));
        Theme.FillRound(graphics, track, S(10), Checked ? Theme.Accent : Theme.Card, Checked ? Theme.Accent : Theme.Track, Math.Max(1, S(1)));
        var knob = S(12);
        using (var brush = new SolidBrush(Checked ? Theme.OnAccent : Theme.Track))
            graphics.FillEllipse(brush, Checked ? track.Right - knob - S(4) : track.X + S(4), track.Y + (track.Height - knob) / 2, knob, knob);

        var width = (int)track.X - S(28);
        Theme.DrawText(graphics, Text, Theme.Font(14 * ratio), new Rectangle(S(16), S(11), width, S(22)), Theme.Text);
        Theme.DrawText(graphics, Detail, Theme.Font(12 * ratio), new Rectangle(S(16), S(34), width, S(20)), Theme.SubText);
        if (!Focused || !ShowFocusCues) return;
        using (var path = Theme.Round(RectangleF.Inflate(ClientRectangle, -S(1), -S(1)), S(6)))
        using (var pen = new Pen(Theme.Text, Math.Max(2, S(2)))) graphics.DrawPath(pen, path);
    }
}

// 아래쪽에 강조색 줄이 있는 입력 칸
sealed class InputBox : Panel
{
    public readonly TextBox Field = new TextBox { BorderStyle = BorderStyle.None };

    public InputBox() { Controls.Add(Field); DoubleBuffered = true; }

    public void Place(int x, int y, int width, float ratio)
    {
        Field.Font = Theme.Font(14 * ratio);
        Field.BackColor = Theme.Card;
        Field.ForeColor = Theme.Text;
        var height = (int)(34 * ratio);
        SetBounds(x, y, width, height);
        Field.SetBounds((int)(11 * ratio), (height - Field.PreferredHeight) / 2, width - (int)(22 * ratio), Field.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var ratio = (FindForm() as ModernForm)?.Ratio ?? 1;
        e.Graphics.Clear(Theme.Back);
        Theme.FillRound(e.Graphics, ClientRectangle, 4 * ratio, Theme.Card, Theme.Border, Math.Max(1, (int)ratio));
        using (var clip = Theme.Round(ClientRectangle, 4 * ratio))
        using (var brush = new SolidBrush(Theme.Accent))
        {
            e.Graphics.SetClip(clip);
            e.Graphics.FillRectangle(brush, 0, Height - 2 * ratio, Width, 2 * ratio);
        }
    }
}

// 포트 이름 바꾸기
sealed class RenameDialog : ModernForm
{
    readonly TextBlock hint = new TextBlock { Text = "비워 두면 기본 이름으로 돌아갑니다.", Secondary = true, Pixels = 13 };
    readonly InputBox input = new InputBox();
    readonly ModernButton save = new ModernButton { Text = "저장", Primary = true, DialogResult = DialogResult.OK };
    readonly ModernButton cancel = new ModernButton { Text = "취소", DialogResult = DialogResult.Cancel };

    public string Value => input.Field.Text.Trim();

    public RenameDialog(string title, string value)
    {
        Text = title;
        MinimizeBox = false;
        ShowInTaskbar = false;
        input.Field.Text = value;
        Controls.AddRange(new Control[] { input, save, cancel, hint });
        AcceptButton = save;
        CancelButton = cancel;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (Owner != null) CenterOn(Owner.Bounds);
    }

    protected override Size Arrange()
    {
        int width = S(360), pad = S(20), inner = width - pad * 2, half = (inner - S(8)) / 2;
        var y = hint.Place(pad, S(16), inner) + S(10);
        input.Place(pad, y, inner, Ratio);
        y = input.Bottom + S(20);
        save.SetBounds(pad, y, half, S(34));
        cancel.SetBounds(pad + inner - half, y, half, S(34));
        return new Size(width, save.Bottom + pad);
    }
}
