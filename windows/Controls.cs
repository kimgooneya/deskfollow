using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;
using static L10n;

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

    protected virtual Color Surface => Theme.Back;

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

    protected virtual void StyleWindow() => Native.StyleTitleBar(Handle);

    void ApplyTheme()
    {
        BackColor = Surface;
        ForeColor = Theme.Text;
        StyleWindow();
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

// 제목과 닫기 버튼을 앱이 직접 그리는 창. 제목 줄을 끌어서 옮긴다.
abstract class DialogForm : ModernForm
{
    readonly IconButton close = new IconButton(Glyph.Close) { TabStop = false };

    protected DialogForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        Controls.Add(close);
        close.Click += (sender, e) => Close();
    }

    protected int HeaderHeight => S(48);

    protected override void StyleWindow() => Native.StylePopup(Handle);

    protected override CreateParams CreateParams
    {
        get
        {
            const int dropShadow = 0x20000;
            var parameters = base.CreateParams;
            parameters.ClassStyle |= dropShadow;
            return parameters;
        }
    }

    protected void PlaceHeader(int width)
    {
        close.AccessibleName = Tr("close");
        close.SetBounds(width - S(8) - S(32), S(8), S(32), S(32));
    }

    protected override void WndProc(ref Message message)
    {
        const int hitTest = 0x84, client = 1, caption = 2;
        base.WndProc(ref message);
        if (message.Msg != hitTest || (int)message.Result != client) return;
        var position = message.LParam.ToInt64();
        if (PointToClient(new Point((short)position, (short)(position >> 16))).Y < HeaderHeight) message.Result = (IntPtr)caption;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Theme.DrawText(e.Graphics, Text, Theme.Font(15 * Ratio, true), new Rectangle(S(22), 0, close.Left - S(30), HeaderHeight), Theme.Text);
        // Windows 11에서는 DWM이 둥근 테두리를 그린다.
        if (Native.Windows11) return;
        using (var pen = new Pen(Theme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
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
        e.Graphics.Clear(Parent.BackColor);
        TextRenderer.DrawText(e.Graphics, Text, TextFont, ClientRectangle, Secondary ? Theme.SubText : Theme.Text, Flags);
    }
}

// 경고 띠
sealed class WarningBar : TextBlock
{
    int S(double value) => (int)Math.Round(value * Ratio);

    Rectangle TextBox(int width, int height) => new Rectangle(S(44), S(12), width - S(56), height - S(24));

    public override int HeightFor(int width) => TextRenderer.MeasureText(Text, TextFont, new Size(TextBox(width, 0).Width, int.MaxValue),
        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Height + S(24);

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent.BackColor);
        Theme.FillRound(e.Graphics, ClientRectangle, S(10), Theme.WarnBack, Theme.WarnBack, Math.Max(1, S(1)));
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
        e.Graphics.Clear(Parent.BackColor);
        Draw(e.Graphics);
        if (!Focused || !ShowFocusCues) return;
        var width = Math.Max(2, S(2));
        var box = RectangleF.Inflate(ClientRectangle, -width / 2f, -width / 2f);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.Round(box, S(8)))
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
            : Held ? Theme.Pressed : Hovered ? Theme.Hover : Theme.Card;
        Theme.FillRound(graphics, ClientRectangle, S(8), fill, Primary ? fill : Theme.Field, Math.Max(1, S(1)));
        Theme.DrawText(graphics, Text, Theme.Font(14 * Ratio), ClientRectangle, Primary ? Theme.OnAccent : Theme.Text, TextFormatFlags.HorizontalCenter);
    }
}

// 배경 없는 아이콘 버튼
sealed class IconButton : FlatControl
{
    readonly Glyph glyph;
    bool dot;

    // 확인할 것이 있으면 주황 점을 붙인다.
    public bool Dot
    {
        get => dot;
        set { dot = value; AccessibleName = Tr(value ? "settingsAttention" : "settings"); Invalidate(); }
    }

    public IconButton(Glyph glyph) { this.glyph = glyph; }

    protected override void Draw(Graphics graphics)
    {
        if (Hovered) Theme.FillRound(graphics, ClientRectangle, S(8), Held || Parent.BackColor == Theme.Back ? Theme.Pressed : Theme.Hover);
        var size = S(18);
        Glyphs.Draw(graphics, glyph, new RectangleF((Width - size) / 2f, (Height - size) / 2f, size, size), Theme.Text);
        if (!dot) return;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var brush = new SolidBrush(Color.FromArgb(0xF0, 0x8C, 0x00))) graphics.FillEllipse(brush, Width - S(12), S(6), S(7), S(7));
    }
}

// 포트 하나. 왼쪽은 단축키 숫자. 오른쪽의 ⋯를 누르거나 오른쪽 클릭하면 메뉴가 나온다.
sealed class PortRow : FlatControl
{
    public byte Code;
    public int Number;
    public string Title, Detail;
    bool current, switching, overMore;

    public void Show(bool isCurrent, bool isSwitching)
    {
        current = isCurrent;
        switching = isSwitching;
        AccessibleName = $"{Title}, {SubTitle}{(current ? ", " + Tr("currentInput") : "")}";
        Invalidate();
    }

    string SubTitle => switching ? Tr("switching") : Detail;

    Rectangle More => new Rectangle(Width - S(38), (Height - S(30)) / 2, S(30), S(30));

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
        if (current) Theme.FillRound(graphics, ClientRectangle, S(10), Theme.Tint);
        else if (Hovered) Theme.FillRound(graphics, ClientRectangle, S(10), Held && !overMore ? Theme.Pressed : Theme.Hover);

        var badge = new Rectangle(S(10), (Height - S(28)) / 2, S(28), S(28));
        Theme.FillRound(graphics, badge, S(8), current ? Theme.Accent : Theme.Badge);
        Theme.DrawText(graphics, Number.ToString(), Theme.Font(14 * Ratio, true), badge, current ? Theme.OnAccent : Theme.Text, TextFormatFlags.HorizontalCenter);

        if (overMore) Theme.FillRound(graphics, More, S(8), Theme.Mix(current ? Theme.Tint : Theme.Hover, Theme.Text, 0.1));
        Glyphs.Draw(graphics, Glyph.More, new RectangleF(More.X + S(6), More.Y + S(6), S(18), S(18)), Theme.SubText);
        var right = More.X - S(6);
        if (current)
        {
            right -= S(18);
            Glyphs.Draw(graphics, Glyph.Check, new RectangleF(right, (Height - S(18)) / 2f, S(18), S(18)), Theme.AccentText);
            right -= S(6);
        }
        var left = S(50);
        var title = Theme.Font(14 * Ratio, true);
        if (SubTitle == "") Theme.DrawText(graphics, Title, title, new Rectangle(left, 0, right - left, Height), Theme.Text);
        else
        {
            Theme.DrawText(graphics, Title, title, new Rectangle(left, S(7), right - left, S(21)), Theme.Text);
            Theme.DrawText(graphics, SubTitle, Theme.Font(12 * Ratio), new Rectangle(left, S(28), right - left, S(19)), Theme.SubText);
        }
    }
}

// 설정 항목을 묶는 상자. 안의 줄 사이에 선을 긋는다.
sealed class CardPanel : Panel
{
    readonly List<int> lines = new List<int>();

    public CardPanel() { DoubleBuffered = true; }

    public void SetLines(IEnumerable<int> tops)
    {
        lines.Clear();
        lines.AddRange(tops);
        BackColor = Theme.Card;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var ratio = (FindForm() as ModernForm)?.Ratio ?? 1;
        var width = Math.Max(1, (int)ratio);
        e.Graphics.Clear(Parent.BackColor);
        Theme.FillRound(e.Graphics, ClientRectangle, 10 * ratio, Theme.Card, Theme.Border, width);
        using (var brush = new SolidBrush(Theme.Border))
            foreach (var top in lines) e.Graphics.FillRectangle(brush, 0, top, Width, width);
    }
}

// 스위치. 글이 있으면 설명과 함께 한 줄을 차지한다.
sealed class SwitchRow : CheckBox
{
    public string Detail = "";

    public SwitchRow()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        AutoSize = false;
        UseMnemonic = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var ratio = (FindForm() as ModernForm)?.Ratio ?? 1;
        int S(double value) => (int)Math.Round(value * ratio);
        var graphics = e.Graphics;
        graphics.Clear(Parent.BackColor);

        var track = new RectangleF(Width - S(38) - S(4), (Height - S(22)) / 2f, S(38), S(22));
        Theme.FillRound(graphics, track, S(11), Checked ? Theme.Accent : Theme.Track);
        var knob = S(16);
        using (var brush = new SolidBrush(Color.White))
            graphics.FillEllipse(brush, Checked ? track.Right - knob - S(3) : track.X + S(3), track.Y + (track.Height - knob) / 2, knob, knob);

        if (Text != "")
        {
            var top = (Height - S(42)) / 2;
            Theme.DrawText(graphics, Text, Theme.Font(14 * ratio), new Rectangle(S(4), top, (int)track.X - S(12), S(22)), Theme.Text);
            Theme.DrawText(graphics, Detail, Theme.Font(12 * ratio), new Rectangle(S(4), top + S(22), (int)track.X - S(12), S(20)), Theme.SubText);
        }
        if (!Focused || !ShowFocusCues) return;
        using (var path = Theme.Round(RectangleF.Inflate(ClientRectangle, -S(1), -S(1)), S(8)))
        using (var pen = new Pen(Theme.Text, Math.Max(2, S(2)))) graphics.DrawPath(pen, path);
    }
}

// 눌러서 하나를 고르는 버튼
sealed class DropButton : FlatControl
{
    public string[] Options = new string[0];
    public int Selected;
    public Action<int> Picked;
    readonly ContextMenuStrip menu = new ContextMenuStrip();

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        menu.Items.Clear();
        for (var index = 0; index < Options.Length; index++)
        {
            var choice = index;
            menu.Items.Add(new ToolStripMenuItem(Options[index], null, (sender, args) => BeginInvoke((Action)(() => Picked(choice)))) { Checked = index == Selected });
        }
        MenuRenderer.Apply(menu, Ratio);
        menu.Show(this, new Point(0, Height + S(2)));
    }

    public void Show(string[] options, int selected)
    {
        Options = options;
        Selected = selected;
        Text = options[selected];
        Invalidate();
    }

    protected override void Draw(Graphics graphics)
    {
        Theme.FillRound(graphics, ClientRectangle, S(8), Held ? Theme.Pressed : Hovered ? Theme.Hover : Theme.Card, Theme.Field, Math.Max(1, S(1)));
        Theme.DrawText(graphics, Text, Theme.Font(13 * Ratio), new Rectangle(S(11), 0, Width - S(37), Height), Theme.Text);
        Glyphs.Draw(graphics, Glyph.Chevron, new RectangleF(Width - S(24), (Height - S(16)) / 2f, S(16), S(16)), Theme.SubText);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) menu.Dispose();
        base.Dispose(disposing);
    }
}

// 글자 입력 칸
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
        e.Graphics.Clear(Parent.BackColor);
        Theme.FillRound(e.Graphics, ClientRectangle, 8 * ratio, Theme.Card, Theme.Field, Math.Max(1, (int)ratio));
    }
}

// 언어 하나
sealed class LanguageRow : FlatControl
{
    public string Code;
    public bool Current;

    protected override void Draw(Graphics graphics)
    {
        if (Current) Theme.FillRound(graphics, ClientRectangle, S(10), Theme.Tint);
        else if (Hovered) Theme.FillRound(graphics, ClientRectangle, S(10), Held ? Theme.Pressed : Theme.Hover);
        Theme.DrawText(graphics, Text, Theme.Font(14 * Ratio, Current, Code), new Rectangle(S(14), 0, Width - S(56), Height), Theme.Text);
        if (Current) Glyphs.Draw(graphics, Glyph.Check, new RectangleF(Width - S(32), (Height - S(18)) / 2f, S(18), S(18)), Theme.AccentText);
    }
}

// 처음 시작할 때 언어를 고르는 창. 누르면 바로 정해지고, 그냥 닫으면 시스템의 언어로 정한다.
sealed class LanguageForm : DialogForm
{
    readonly TextBlock hint = new TextBlock { Text = Tr("chooseLanguageHint"), Pixels = 13, Secondary = true };
    readonly List<LanguageRow> rows = new List<LanguageRow>();

    public LanguageForm()
    {
        Text = Tr("chooseLanguage");
        foreach (var (code, name) in Languages)
        {
            var row = new LanguageRow { Code = code, Text = name, Current = code == L10n.Current };
            row.Click += (sender, e) => { Chosen = code; Close(); };
            rows.Add(row);
        }
        Controls.AddRange(rows.ToArray());
        Controls.AddRange(new Control[] { hint });
        ActiveControl = rows[CurrentIndex];
        FormClosed += (sender, e) => { if (Chosen == null) Chosen = L10n.Current; };
    }

    protected override Color Surface => Theme.Card;

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        CenterOn(Screen.FromPoint(Cursor.Position).WorkingArea);
    }

    protected override Size Arrange()
    {
        int width = S(320), pad = S(12), inner = width - pad * 2;
        PlaceHeader(width);
        var y = hint.Place(S(22), HeaderHeight, width - S(44)) + S(12);
        foreach (var row in rows)
        {
            row.SetBounds(pad, y, inner, S(42));
            y = row.Bottom;
        }
        return new Size(width, y + pad);
    }
}

// 포트 이름 바꾸기
sealed class RenameDialog : DialogForm
{
    readonly TextBlock hint = new TextBlock { Text = Tr("renameHint"), Secondary = true, Pixels = 13 };
    readonly InputBox input = new InputBox();
    readonly ModernButton save = new ModernButton { Text = Tr("save"), Primary = true, DialogResult = DialogResult.OK };
    readonly ModernButton cancel = new ModernButton { Text = Tr("cancel"), DialogResult = DialogResult.Cancel };

    public string Value => input.Field.Text.Trim();

    public RenameDialog(string title, string value)
    {
        Text = title;
        TopMost = true;
        input.Field.Text = value;
        Controls.AddRange(new Control[] { input, save, cancel, hint });
        AcceptButton = save;
        CancelButton = cancel;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        CenterOn(Screen.FromPoint(Cursor.Position).WorkingArea);
    }

    protected override Size Arrange()
    {
        int width = S(360), pad = S(20), inner = width - pad * 2, half = (inner - S(8)) / 2;
        PlaceHeader(width);
        var y = hint.Place(pad, HeaderHeight, inner) + S(10);
        input.Place(pad, y, inner, Ratio);
        y = input.Bottom + S(20);
        save.SetBounds(pad, y, half, S(34));
        cancel.SetBounds(pad + inner - half, y, half, S(34));
        return new Size(width, save.Bottom + pad);
    }
}
