using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using static L10n;

// 설치와 제거 화면. installer.nsi가 이 exe의 사본을 띄우고, 실제 작업은 같은 설치(제거) 파일을 /S로 실행해서 한다.
sealed class SetupForm : ModernForm
{
    const string UninstallKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\MonitorSwitch";

    readonly string worker;
    readonly bool removing;
    readonly TextBlock title = new TextBlock { Pixels = 22, Strong = true };
    readonly TextBlock body = new TextBlock { Secondary = true };
    readonly ModernButton main = new ModernButton { Primary = true };
    readonly ModernButton close = new ModernButton { Text = Tr("cancel") };
    readonly System.Windows.Forms.Timer animation = new System.Windows.Forms.Timer { Interval = 15 };
    readonly Stopwatch clock = new Stopwatch();
    Action mainAction;
    Rectangle bar;
    int tallest;

    public SetupForm(string worker, bool removing)
    {
        this.worker = worker;
        this.removing = removing;
        Text = Tr(removing ? "removeTitle" : "installTitle");
        Controls.AddRange(new Control[] { main, close, title, body });
        CancelButton = close;
        AcceptButton = main;
        main.Click += (sender, e) => mainAction();
        close.Click += (sender, e) => Close();
        animation.Tick += (sender, e) => Invalidate(bar);
        FormClosing += (sender, e) => e.Cancel = animation.Enabled && e.CloseReason == CloseReason.UserClosing;

        var old = InstalledVersion;
        var version = Application.ProductVersion;
        if (removing)
            Say(Tr("removeQuestion"), Tr("removeDetail"), Tr("remove"), Run);
        else
            Say("MonitorSwitch " + version,
                old == null ? Tr("installDetail")
                    : old == version ? Tr("reinstallDetail")
                    : Tr("updateDetail", old),
                Tr(old != null && old != version ? "update" : "install"), Run);
    }

    static string InstalledVersion => Registry.GetValue(UninstallKey, "DisplayVersion", null) as string;

    void Say(string heading, string text, string button, Action action)
    {
        title.Text = heading;
        body.Text = text;
        main.Text = button ?? "";
        main.Visible = button != null;
        mainAction = action;
        Relayout();
    }

    async void Run()
    {
        Say(Tr(removing ? "removing" : "installing"), Tr("wait"), null, null);
        close.Visible = false;
        clock.Restart();
        animation.Start();
        var work = Task.Run((Func<bool>)Work);
        // 금방 끝나도 화면이 깜빡이지 않게 잠깐은 보여 준다.
        await Task.WhenAll(work, Task.Delay(700));
        animation.Stop();
        close.Text = Tr("close");
        close.Visible = true;
        if (!work.Result)
            Say(Tr(removing ? "removeFailed" : "installFailed"), Tr("failedDetail"), Tr("retry"), Run);
        else if (removing) Say(Tr("removed"), Tr("removedDetail"), null, null);
        else Say(Tr("installed"), Tr("installedDetail"), Tr("open"), OpenApp);
        (main.Visible ? main : close).Focus();
    }

    bool Work()
    {
        try
        {
            using (var process = Process.Start(new ProcessStartInfo(worker, "/S") { UseShellExecute = false }))
            {
                process.WaitForExit();
                if (!removing) return process.ExitCode == 0;
            }
            // 제거 프로그램은 자신을 임시 폴더로 옮겨 실행하고 먼저 끝나므로, 마지막에 지우는 레지스트리 키로 확인한다.
            for (var wait = 0; wait < 100 && InstalledVersion != null; wait++) Thread.Sleep(200);
            return InstalledVersion == null;
        }
        catch (Exception error) when (error is Win32Exception || error is InvalidOperationException) { return false; }
    }

    void OpenApp()
    {
        if (Registry.GetValue(UninstallKey, "InstallLocation", null) is string folder)
            try { Process.Start(new ProcessStartInfo(Path.Combine(folder, "MonitorSwitch.exe")) { UseShellExecute = false, WorkingDirectory = folder })?.Dispose(); }
            catch (Win32Exception) { }
        Close();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        CenterOn(Screen.FromPoint(Cursor.Position).WorkingArea);
    }

    protected override Size Arrange()
    {
        int width = S(460), pad = S(28);
        title.Place(pad, S(104), width - pad * 2);
        body.Place(pad, title.Bottom + S(10), width - pad * 2);
        // 글이 길면 창을 늘리고, 글이 짧아져도 다시 줄이지 않는다.
        var height = tallest = Math.Max(Math.Max(tallest, S(300)), body.Bottom + S(18) + S(34) + S(24));
        bar = new Rectangle(pad, height - pad - S(18), width - pad * 2, S(4));
        int buttonWidth = S(112), y = height - S(24) - S(34);
        close.SetBounds(width - pad - buttonWidth, y, buttonWidth, S(34));
        main.SetBounds(close.Left - S(8) - buttonWidth, y, buttonWidth, S(34));
        return new Size(width, height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (var icon = AppIcon(256))
        using (var image = icon.ToBitmap())
        {
            e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            e.Graphics.DrawImage(image, S(28), S(24), S(68), S(68));
        }
        if (!animation.Enabled) return;
        Theme.FillRound(e.Graphics, bar, S(2), Theme.Border);
        var length = bar.Width * 0.35f;
        var left = bar.X - length + (bar.Width + length) * (clock.ElapsedMilliseconds % 1400 / 1400f);
        var segment = RectangleF.Intersect(new RectangleF(left, bar.Y, length, bar.Height), bar);
        if (segment.Width > 1) Theme.FillRound(e.Graphics, segment, S(2), Theme.Accent);
    }
}
