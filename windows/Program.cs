using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using static L10n;

// DDC/CI
static class Monitor
{
    const byte InputSource = 0x60;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    struct PhysicalMonitor
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitor(IntPtr handle);
    [DllImport("dxva2.dll")] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr handle, byte code, IntPtr type, out uint current, out uint maximum);
    [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr handle, byte code, uint value);
    [DllImport("dxva2.dll")] static extern bool GetCapabilitiesStringLength(IntPtr handle, out uint length);
    [DllImport("dxva2.dll", CharSet = CharSet.Ansi)] static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr handle, StringBuilder text, uint length);

    // 입력 값을 답하는 첫 번째 모니터에 action을 실행한다. 노트북 내장 화면은 답하지 않아 건너뛴다.
    static T WithMonitor<T>(Func<IntPtr, byte, T> action, T fallback)
    {
        var screens = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (screen, dc, rect, data) => { screens.Add(screen); return true; }, IntPtr.Zero);
        foreach (var screen in screens)
        {
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(screen, out var count) || count == 0) continue;
            var monitors = new PhysicalMonitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(screen, count, monitors)) continue;
            try
            {
                foreach (var monitor in monitors)
                    for (var attempt = 0; attempt < 3; attempt++)
                        if (GetVCPFeatureAndVCPFeatureReply(monitor.Handle, InputSource, IntPtr.Zero, out var current, out _))
                            return action(monitor.Handle, (byte)current);
            }
            finally
            {
                foreach (var monitor in monitors) DestroyPhysicalMonitor(monitor.Handle);
            }
        }
        return fallback;
    }

    public static byte? CurrentInput() => WithMonitor<byte?>((handle, current) => current, null);

    public static bool SwitchInput(byte code) => WithMonitor((handle, current) => SetVCPFeature(handle, InputSource, code), false);

    // 모니터가 스스로 알려 주는 입력 코드 목록, 예: "60(0F 10 11 12)".
    public static byte[] SupportedInputs() => WithMonitor((handle, current) =>
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (!GetCapabilitiesStringLength(handle, out var length)) continue;
            var text = new StringBuilder((int)length);
            if (!CapabilitiesRequestAndCapabilitiesReply(handle, text, length)) continue;
            var match = Regex.Match(text.ToString(), @"[\s(]60\(([0-9A-Fa-f ]+)\)");
            if (match.Success)
                return match.Groups[1].Value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(code => Convert.ToByte(code, 16)).ToArray();
        }
        return null;
    }, null);
}

// 마우스 (Logitech MX Master 3, 블루투스 직접 연결). 지금 연결된 컴퓨터에서만 다른 번호로 보낼 수 있다.
static class Mouse
{
    public enum SendResult { Sent, AlreadyThere, NotHere, Failed }

    [StructLayout(LayoutKind.Sequential)]
    struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct Attributes { public int Size; public ushort VendorId; public ushort ProductId; public ushort Version; }

    [StructLayout(LayoutKind.Sequential)]
    struct Caps
    {
        public ushort Usage, UsagePage, InputLength, OutputLength, FeatureLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle device, ref Attributes attributes);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, out Caps caps);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid guid, IntPtr enumerator, IntPtr window, int flags);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, ref Guid guid, int index, ref InterfaceData data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData data, IntPtr detail, int size, out int needed, IntPtr device);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

    static List<string> DevicePaths()
    {
        const int present = 0x2, deviceInterface = 0x10;
        var paths = new List<string>();
        HidD_GetHidGuid(out var guid);
        var set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, present | deviceInterface);
        var data = new InterfaceData { Size = Marshal.SizeOf(typeof(InterfaceData)) };
        for (var index = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref data); index++)
        {
            SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out var size, IntPtr.Zero);
            var detail = Marshal.AllocHGlobal(size);
            // SP_DEVICE_INTERFACE_DETAIL_DATA_W의 cbSize는 64비트에서 8, 32비트에서 6이다.
            Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
            if (SetupDiGetDeviceInterfaceDetail(set, ref data, detail, size, out _, IntPtr.Zero))
                paths.Add(Marshal.PtrToStringUni(detail + 4));
            Marshal.FreeHGlobal(detail);
        }
        SetupDiDestroyDeviceInfoList(set);
        return paths;
    }

    // Windows는 마우스의 기능별로 장치를 나눠 보여 준다. 그중 제조사 명령용(0xFF43/0x0202)만 연다.
    static FileStream Open()
    {
        const uint readWrite = 0xC0000000, shareReadWrite = 3, openExisting = 3, overlapped = 0x40000000;
        foreach (var path in DevicePaths())
        {
            var handle = CreateFile(path, readWrite, shareReadWrite, IntPtr.Zero, openExisting, overlapped, IntPtr.Zero);
            if (!handle.IsInvalid && IsCommandChannel(handle)) return new FileStream(handle, FileAccess.ReadWrite, 1, true);
            handle.Dispose();
        }
        return null;
    }

    static bool IsCommandChannel(SafeFileHandle handle)
    {
        var attributes = new Attributes { Size = Marshal.SizeOf(typeof(Attributes)) };
        if (!HidD_GetAttributes(handle, ref attributes) || attributes.VendorId != 0x046D || attributes.ProductId != 0xB023) return false;
        if (!HidD_GetPreparsedData(handle, out var data)) return false;
        HidP_GetCaps(data, out var caps);
        HidD_FreePreparsedData(data);
        return caps.UsagePage == 0xFF43 && caps.Usage == 0x0202;
    }

    // HID++ 2.0 메시지
    static void Send(FileStream device, byte feature, byte function, params byte[] arguments)
    {
        var report = new byte[20];
        report[0] = 0x11;
        report[1] = 0xFF;
        report[2] = feature;
        report[3] = (byte)(function << 4 | 0x0B);
        arguments.CopyTo(report, 4);
        if (!device.WriteAsync(report, 0, report.Length).Wait(1000)) throw new IOException("쓰기 시간 초과");
    }

    static byte[] Ask(FileStream device, byte feature, byte function, params byte[] arguments)
    {
        Send(device, feature, function, arguments);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 2000)
        {
            var reply = new byte[20];
            var read = device.ReadAsync(reply, 0, reply.Length);
            if (!read.Wait(2000)) break;
            // 0x0B는 우리가 보낸 요청의 표시. 다른 프로그램(Logi Options+)의 응답은 거른다.
            if (reply[0] == 0x11 && reply[2] == feature && reply[3] == (byte)(function << 4 | 0x0B)) return reply.Skip(4).ToArray();
        }
        throw new IOException("마우스가 응답하지 않음");
    }

    public static SendResult SendTo(int host)
    {
        try
        {
            using (var device = Open())
            {
                if (device == null) return SendResult.NotHere;
                var feature = Ask(device, 0, 0, 0x18, 0x14)[0]; // CHANGE_HOST
                if (feature == 0) return SendResult.Failed;
                if (Ask(device, feature, 0)[1] == host - 1) return SendResult.AlreadyThere;
                Send(device, feature, 1, (byte)(host - 1));
                return SendResult.Sent;
            }
        }
        catch (Exception error) when (error is IOException || error is AggregateException)
        {
            return SendResult.Failed;
        }
    }
}

// 이 컴퓨터에서 실제 키보드의 키가 눌리면 알려 준다. 블루투스, USB 동글, 유선을 가리지 않는다.
// 동글은 키보드가 다른 기기로 가도 꽂힌 채라서 연결 여부로는 알 수 없다. 머리말만 받으므로 어떤 키인지는 읽지 않는다.
sealed class KeyboardWatcher : NativeWindow
{
    [StructLayout(LayoutKind.Sequential)]
    struct RawInputDevice { public ushort UsagePage, Usage; public uint Flags; public IntPtr Window; }

    [StructLayout(LayoutKind.Sequential)]
    struct RawInputHeader { public uint Type, Size; public IntPtr Device, WParam; }

    [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr input, uint command, out RawInputHeader header, ref uint size, uint headerSize);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, StringBuilder name, ref uint size);

    readonly Dictionary<IntPtr, bool> isKeyboard = new Dictionary<IntPtr, bool>();
    readonly Action keyPressed;

    public KeyboardWatcher(Action keyPressed)
    {
        this.keyPressed = keyPressed;
        CreateHandle(new CreateParams());
        const uint inputSink = 0x100; // 다른 프로그램을 쓰는 중에도 받는다.
        var keyboard = new RawInputDevice { UsagePage = 1, Usage = 6, Flags = inputSink, Window = Handle };
        RegisterRawInputDevices(new[] { keyboard }, 1, (uint)Marshal.SizeOf(typeof(RawInputDevice)));
    }

    protected override void WndProc(ref Message message)
    {
        const int wmInput = 0x00FF;
        const uint headerOnly = 0x10000005;
        if (message.Msg == wmInput)
        {
            var size = (uint)Marshal.SizeOf(typeof(RawInputHeader));
            var result = GetRawInputData(message.LParam, headerOnly, out var header, ref size, size);
            if (result != uint.MaxValue && IsKeyboard(header.Device)) keyPressed();
        }
        base.WndProc(ref message);
    }

    // 프로그램이 만든 입력(장치 없음)과, 버튼을 키 입력으로 보내는 MX Master 3은 뺀다.
    bool IsKeyboard(IntPtr device)
    {
        if (device == IntPtr.Zero) return false;
        if (isKeyboard.TryGetValue(device, out var known)) return known;
        const uint deviceName = 0x20000007;
        var size = 512u;
        var name = new StringBuilder((int)size);
        GetRawInputDeviceInfo(device, deviceName, name, ref size);
        return isKeyboard[device] = name.ToString().IndexOf("pid&b023", StringComparison.OrdinalIgnoreCase) < 0;
    }
}

// 포트 목록과 이름
static class Ports
{
    const string Key = @"HKEY_CURRENT_USER\Software\MonitorSwitch";
    static readonly (byte Code, string Name)[] Standard =
        { (0x0F, "DP 1"), (0x10, "DP 2"), (0x11, "HDMI 1"), (0x12, "HDMI 2") };

    // 모니터가 알려 준 목록은 저장해 두고 다시 쓴다. 알려 주지 않으면 표준 포트를 보여 준다.
    public static byte[] Load()
    {
        if (Registry.GetValue(Key, "ports", null) is byte[] saved && saved.Length > 0) return saved;
        var standard = Standard.Select(port => port.Code).ToArray();
        var inputs = Monitor.SupportedInputs();
        if (inputs == null) return standard;
        var codes = standard.Intersect(inputs).Concat(inputs.Except(standard)).ToArray();
        Registry.SetValue(Key, "ports", codes, RegistryValueKind.Binary);
        return codes;
    }

    public static string DefaultName(byte code) =>
        Standard.FirstOrDefault(port => port.Code == code).Name ?? Tr("otherInput", $"0x{code:X2}");

    // 전환할 때 보낼 번호. DX320UHD60은 HDMI 1을 0x11로 알려 주지만 0x12를 받아야 HDMI 1로 간다(0x11은 DP 1로 감).
    public static byte WriteCode(byte code) => code == 0x11 ? (byte)0x12 : code;

    public static string Name(byte code) =>
        Registry.GetValue(Key, $"name.{code}", null) is string name && name != "" ? name : DefaultName(code);

    // 기본 이름은 저장하지 않아야 언어를 바꿀 때 함께 바뀐다.
    public static void Rename(byte code, string name) => Registry.SetValue(Key, $"name.{code}", name == DefaultName(code) ? "" : name);

    // 이 포트로 전환할 때 마우스를 보낼 번호(1~3). 0이면 보내지 않는다.
    public static int MouseHost(byte code) => Registry.GetValue(Key, $"mouse.{code}", 0) as int? ?? 0;

    public static void SetMouseHost(byte code, int host) => Registry.SetValue(Key, $"mouse.{code}", host);

    // 이 컴퓨터에서 키보드를 쓰면 모니터를 불러올 포트. 이 컴퓨터가 꽂힌 포트이며, 없으면 키보드를 따라가지 않는다.
    public static byte? KeyboardPort
    {
        get => Registry.GetValue(Key, "keyboardPort", 0) is int code && code != 0 ? (byte?)code : null;
        set => Registry.SetValue(Key, "keyboardPort", (int)(value ?? 0));
    }

    public static bool HotKeysEnabled
    {
        get => !(Registry.GetValue(Key, "hotKeys", 1) is int value) || value != 0;
        set => Registry.SetValue(Key, "hotKeys", value ? 1 : 0);
    }

    public static byte[] Hidden
    {
        get => Registry.GetValue(Key, "hidden", null) as byte[] ?? new byte[0];
        set => Registry.SetValue(Key, "hidden", value, RegistryValueKind.Binary);
    }
}

// 컴퓨터를 켜고 로그인하면 창 없이 트레이에서 실행한다. 설치 프로그램(installer.nsi)도 같은 값을 쓴다.
static class Startup
{
    public const string BackgroundArgument = "--background";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // 작업 관리자의 "시작 앱"에서 끄면 Windows가 여기에 첫 바이트가 홀수인 값을 적는다.
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string Name = "MonitorSwitch";

    public static bool Enabled
    {
        get
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
            using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey))
                return run?.GetValue(Name) != null
                    && !(approved?.GetValue(Name) is byte[] state && state.Length > 0 && (state[0] & 1) == 1);
        }
        set
        {
            using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            using (var approved = Registry.CurrentUser.CreateSubKey(ApprovedKey))
            {
                if (value) run.SetValue(Name, $"\"{Application.ExecutablePath}\" {BackgroundArgument}");
                else run.DeleteValue(Name, false);
                approved.DeleteValue(Name, false);
            }
        }
    }
}

// 단축키 Ctrl+Alt+Shift+숫자
sealed class HotKeys : NativeWindow
{
    const int WmHotKey = 0x0312;
    const uint AltControlShift = 0x1 | 0x2 | 0x4;

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window, int id);

    readonly Action<int> pressed;

    public HotKeys(Action<int> pressed)
    {
        this.pressed = pressed;
        CreateHandle(new CreateParams());
    }

    public bool Register(int index) => RegisterHotKey(Handle, index, AltControlShift, (uint)(Keys.D1 + index));

    public void Unregister(int index) => UnregisterHotKey(Handle, index);

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmHotKey) pressed((int)message.WParam);
        base.WndProc(ref message);
    }
}

// 트레이 아이콘을 누르면 열리는 패널. 다른 곳을 누르면 닫힌다.
sealed class PanelForm : ModernForm
{
    readonly byte[] codes = Ports.Load();
    readonly WarningBar warning = new WarningBar { Pixels = 13 };
    readonly List<PortRow> rows = new List<PortRow>();
    readonly TextBlock hint = new TextBlock { Pixels = 12, Secondary = true };
    readonly IconButton gear = new IconButton(Glyph.Gear);
    // 모니터가 신호를 찾다가 되돌아올 수 있어 잠시 뒤에 실제 입력을 다시 읽는다.
    readonly System.Windows.Forms.Timer check = new System.Windows.Forms.Timer { Interval = 4000 };
    readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 3000 };
    KeyboardWatcher keyboard;
    Form renaming;
    string monitorProblem = "", mouseProblem = "", hotKeyProblem = "";
    byte target;
    int attemptsLeft;
    bool closesWhenDone;
    byte? current, lastPolled;
    DateTime lastTick = DateTime.Now, closedAt;
    int followAttemptsLeft;
    DateTime lastPull;

    public byte[] Codes => codes;
    public event Action PortsChanged, SettingsRequested;

    // 다른 프로그램이 쓰고 있어 등록하지 못한 단축키. 설정에서 보여 준다.
    public string HotKeyProblem
    {
        get => hotKeyProblem;
        set { hotKeyProblem = value; gear.Dot = value != ""; PortsChanged?.Invoke(); }
    }

    // 단축키 숫자는 포트를 숨겨도 바뀌지 않는다.
    IEnumerable<(byte Code, int Number)> VisiblePorts
    {
        get
        {
            var hidden = Ports.Hidden;
            return codes.Select((code, index) => (code, index + 1)).Where(port => !hidden.Contains(port.code));
        }
    }

    public PanelForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        Controls.AddRange(new Control[] { warning, hint, gear });
        gear.Click += (sender, e) => SettingsRequested?.Invoke();
        check.Tick += (sender, e) => CheckInput();
        poll.Tick += (sender, e) => PollMonitor();
        Deactivate += (sender, e) => ClosePanel();
        FormClosing += (sender, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            ClosePanel();
        };
        Text = Tr("appTitle");
        ReloadPorts();
    }

    protected override Color Surface => Theme.Card;
    protected override void StyleWindow() => Native.StylePopup(Handle);

    protected override CreateParams CreateParams
    {
        get
        {
            const int dropShadow = 0x20000, toolWindow = 0x80; // Alt+Tab 목록에 나오지 않게 한다.
            var parameters = base.CreateParams;
            parameters.ClassStyle |= dropShadow;
            parameters.ExStyle |= toolWindow;
            return parameters;
        }
    }

    protected override Size Arrange()
    {
        int width = S(320), pad = S(8), inner = width - pad * 2, y = pad;
        warning.Visible = warning.Text != "";
        if (warning.Text != "") y = warning.Place(pad, y, inner) + S(6);
        foreach (var row in rows)
        {
            row.SetBounds(pad, y, inner, S(54));
            y = row.Bottom;
        }
        y += S(6);
        line = new Rectangle(pad, y, inner, Math.Max(1, S(1)));
        gear.SetBounds(width - pad - S(6) - S(36), y + S(4), S(36), S(36));
        var height = hint.HeightFor(inner - S(60));
        hint.Place(pad + S(10), gear.Top + (gear.Height - height) / 2, inner - S(60));
        return new Size(width, gear.Bottom + S(4));
    }

    Rectangle line;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (var brush = new SolidBrush(Theme.Border)) e.Graphics.FillRectangle(brush, line);
        // Windows 11에서는 DWM이 둥근 테두리를 그린다.
        if (!Native.Windows11)
            using (var pen = new Pen(Theme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (keys == Keys.Escape) ClosePanel();
        else if (keys == (Keys.Control | Keys.Oemcomma)) SettingsRequested?.Invoke();
        else return base.ProcessCmdKey(ref message, keys);
        return true;
    }

    // 트레이 아이콘을 누르면 패널이 먼저 초점을 잃고 닫힌다. 방금 닫혔다면 닫으려고 누른 것이다.
    public bool OpenOrJustClosed => Visible || DateTime.Now - closedAt < TimeSpan.FromMilliseconds(250);

    // 누른 트레이 아이콘 옆에 연다. 위치가 없으면 작업 표시줄 오른쪽 끝에 연다.
    public void Open(Point? icon = null)
    {
        if (renaming != null)
        {
            renaming.Activate();
            return;
        }
        anchor = icon;
        _ = Handle;
        var screen = icon is Point click ? Screen.FromPoint(click) : Screen.PrimaryScreen;
        var area = screen.WorkingArea;
        int gap = S(10), x = icon?.X - Width / 2 ?? area.Right, top = icon?.Y < screen.Bounds.Top + screen.Bounds.Height / 2 ? area.Top + gap : area.Bottom - gap - Height;
        Location = new Point(Math.Max(area.Left + gap, Math.Min(x, area.Right - gap - Width)), top);
        anchoredToBottom = top > area.Top + gap;
        Show();
        Activate();
        Update();
        // 모니터가 늦게 답해도 패널은 바로 보이게 한다.
        BeginInvoke((Action)(() => { if (!check.Enabled) RefreshCurrent(); }));
    }

    Point? anchor;
    bool anchoredToBottom;

    protected override void OnSizeChanged(EventArgs e)
    {
        // 경고가 나타나거나 사라질 때 작업 표시줄 쪽 가장자리를 그대로 둔다.
        if (Visible && anchoredToBottom && Height != lastHeight) Top += lastHeight - Height;
        lastHeight = Height;
        base.OnSizeChanged(e);
    }

    int lastHeight;

    public void ClosePanel()
    {
        if (!Visible) return;
        closedAt = DateTime.Now;
        Hide();
    }

    void CheckInput()
    {
        RefreshCurrent();
        // 전환 직후에는 모니터가 답하지 않을 때가 있어 몇 번 더 묻는다.
        if (current == null && --attemptsLeft > 0) return;
        check.Stop();
        if (current != null && current != target)
            monitorProblem = Tr("notSwitched", Ports.Name(target));
        ShowState();
        if (closesWhenDone && current == target && mouseProblem == "") ClosePanel();
    }

    public void WatchKeyboard()
    {
        keyboard = new KeyboardWatcher(KeyPressed);
        poll.Start();
    }

    // 모니터가 다른 포트를 보여 주는데 이 컴퓨터에서 키가 눌리면, 키보드가 넘어온 것이므로 모니터를 불러온다.
    void KeyPressed()
    {
        if (!(Ports.KeyboardPort is byte home) || current == null || current == home) return;
        if (DateTime.Now - lastPull < TimeSpan.FromSeconds(6)) return;
        lastPull = DateTime.Now;
        SwitchInput(home, false);
    }

    // 다른 컴퓨터가 모니터를 가져가면, 그 포트의 번호로 마우스를 보낸다. 키보드, 트레이, 모니터 버튼 중 무엇으로 바꿨든 같다.
    void PollMonitor()
    {
        // 잠자기에서 깨어났다면 그사이 바뀐 입력은 따라가지 않는다.
        if (DateTime.Now - lastTick > TimeSpan.FromSeconds(30)) lastPolled = null;
        lastTick = DateTime.Now;
        if (!(Ports.KeyboardPort is byte home) || check.Enabled) return;
        if (!(Monitor.CurrentInput() is byte now) || !codes.Contains(now)) return;
        if (now != current) RefreshCurrent();
        if (now == home) followAttemptsLeft = 0;
        else if (lastPolled == home) followAttemptsLeft = 3;
        lastPolled = now;
        if (followAttemptsLeft > 0)
            followAttemptsLeft = SendMouse(now, true) == Mouse.SendResult.Failed ? followAttemptsLeft - 1 : 0;
    }

    public void RefreshCurrent()
    {
        current = Monitor.CurrentInput();
        monitorProblem = current == null && !check.Enabled ? Tr("monitorSilent") : "";
        ShowState();
    }

    // 단축키로 바꿀 때는 패널이 없으므로, 마우스를 못 보냈을 때만 열어 이유를 보여 준다.
    public void SwitchByHotKey(int number)
    {
        foreach (var port in VisiblePorts.Where(port => port.Number == number)) // 숨긴 포트의 단축키는 무시한다.
        {
            SwitchInput(port.Code);
            if (mouseProblem != "") Open();
        }
    }

    void SwitchInput(byte code, bool withMouse = true, bool closes = false)
    {
        mouseProblem = monitorProblem = "";
        check.Stop();
        if (!Monitor.SwitchInput(Ports.WriteCode(code)))
        {
            System.Media.SystemSounds.Beep.Play();
            monitorProblem = Tr("sendFailed");
            ShowState();
            return;
        }
        target = code;
        attemptsLeft = 4;
        closesWhenDone = closes;
        check.Start();
        ShowState();
        Update();
        if (withMouse) SendMouse(code);
    }

    Mouse.SendResult? SendMouse(byte code, bool following = false)
    {
        var host = Ports.MouseHost(code);
        if (host == 0) return null;
        var result = Mouse.SendTo(host);
        // 이 컴퓨터로 불러올 때는 마우스를 가진 컴퓨터가 보내 주고, 뒤따라 보낼 때는 이미 떠났을 수 있다.
        var expected = following || code == Ports.KeyboardPort;
        mouseProblem = result == Mouse.SendResult.NotHere ? expected ? "" : Tr("mouseNotHere")
            : result == Mouse.SendResult.Failed ? Tr("mouseFailed") : "";
        ShowState();
        return result;
    }

    // 지금 상태를 패널에 그린다.
    void ShowState()
    {
        foreach (var row in rows) row.Show(row.Code == current, check.Enabled && row.Code == target);
        var text = string.Join("\n", new[] { monitorProblem, mouseProblem, rows.Count == 0 ? Tr("noPorts") : "" }.Where(problem => problem != ""));
        if (warning.Text == text) return;
        warning.Text = text;
        Relayout();
    }

    public void ReloadPorts()
    {
        foreach (var old in rows) old.Dispose();
        rows.Clear();
        foreach (var (code, number) in VisiblePorts)
        {
            var mouseHost = Ports.MouseHost(code);
            var isHome = Ports.KeyboardPort == code;
            var name = Ports.Name(code);
            var details = new[] { name == Ports.DefaultName(code) ? null : Ports.DefaultName(code), mouseHost == 0 ? null : Tr("mouseDetail", mouseHost), isHome ? Tr("thisComputer") : null };
            var row = new PortRow { Code = code, Number = number, Title = name, Detail = string.Join(" · ", details.Where(detail => detail != null)), TabIndex = number };
            row.Click += (sender, e) => SwitchInput(code, closes: true);
            var menu = new ContextMenuStrip();
            menu.Opening += (sender, e) => MenuRenderer.Apply(menu, Ratio);
            menu.Items.Add(Tr("rename"), null, (sender, e) => BeginInvoke((Action)(() => RenamePort(code))));
            var mouse = new ToolStripMenuItem(Tr("mouseNumber"));
            for (var host = 0; host <= 3; host++)
            {
                var choice = host;
                mouse.DropDownItems.Add(new ToolStripMenuItem(host == 0 ? Tr("mouseNone") : Tr("mouseHost", host), null,
                    (sender, e) => { Ports.SetMouseHost(code, choice); BeginInvoke((Action)ReloadPorts); }) { Checked = host == mouseHost });
            }
            menu.Items.Add(mouse);
            menu.Items.Add(new ToolStripMenuItem(Tr("homePort"), null,
                (sender, e) => { Ports.KeyboardPort = isHome ? (byte?)null : code; BeginInvoke((Action)ReloadPorts); }) { Checked = isHome });
            menu.Items.Add(Tr("hidePort"), null, (sender, e) => { Ports.Hidden = Ports.Hidden.Append(code).ToArray(); BeginInvoke((Action)ReloadPorts); });
            row.ContextMenuStrip = menu;
            row.Disposed += (sender, e) => menu.Dispose();
            rows.Add(row);
            Controls.Add(row);
        }
        gear.TabIndex = codes.Length + 1;
        hint.Text = Ports.HotKeysEnabled ? Tr("hotKeyHint", "Ctrl+Alt+Shift") : "";
        ShowState();
        Relayout();
        PortsChanged?.Invoke();
    }

    // 이미 떠 있는 경고는 예전 언어로 적혀 있으므로 지우고, 나머지는 새 언어로 다시 쓴다.
    public void ApplyLanguage()
    {
        Text = Tr("appTitle");
        mouseProblem = "";
        monitorProblem = current == null && !check.Enabled ? Tr("monitorSilent") : "";
        ReloadPorts();
    }

    void RenamePort(byte code)
    {
        ClosePanel();
        using (var dialog = new RenameDialog(Tr("renameTitle", Ports.DefaultName(code)), Ports.Name(code)))
        {
            renaming = dialog;
            var result = dialog.ShowDialog();
            renaming = null;
            if (result != DialogResult.OK) return;
            Ports.Rename(code, dialog.Value);
        }
        ReloadPorts();
        Open(anchor);
    }
}

// 설정 창
sealed class SettingsForm : DialogForm
{
    sealed class PortLine
    {
        public byte Code;
        public readonly TextBlock Name = new TextBlock { Pixels = 14 };
        public readonly DropButton Mouse = new DropButton();
        public readonly SwitchRow Shown = new SwitchRow();
    }

    readonly PanelForm panel;
    readonly TextBlock general = Heading(), ports = Heading();
    readonly CardPanel generalCard = new CardPanel(), portsCard = new CardPanel();
    readonly SwitchRow startup = new SwitchRow();
    readonly SwitchRow hotKeys = new SwitchRow();
    readonly TextBlock languageTitle = new TextBlock { Pixels = 14 };
    readonly DropButton language = new DropButton();
    readonly WarningBar hotKeyProblem = new WarningBar { Pixels = 13 };
    readonly TextBlock nameTitle = Small(), mouseTitle = Small(), shownTitle = Small();
    readonly List<PortLine> lines = new List<PortLine>();
    readonly TextBlock homeTitle = new TextBlock { Pixels = 14 };
    readonly TextBlock homeDetail = Small();
    readonly DropButton home = new DropButton();
    readonly TextBlock version = Small("MonitorSwitch " + Application.ProductVersion);
    readonly ModernButton done = new ModernButton { Primary = true };

    static TextBlock Heading(string text = "") => new TextBlock { Text = text, Pixels = 13, Strong = true, Secondary = true };
    static TextBlock Small(string text = "") => new TextBlock { Text = text, Pixels = 12, Secondary = true };

    public SettingsForm(PanelForm panel, Action hotKeysChanged, Action languageChanged)
    {
        this.panel = panel;
        AcceptButton = CancelButton = done;
        generalCard.Controls.AddRange(new Control[] { startup, hotKeys, languageTitle, language });
        portsCard.Controls.AddRange(new Control[] { nameTitle, mouseTitle, shownTitle });
        foreach (var code in panel.Codes)
        {
            var line = new PortLine { Code = code };
            line.Mouse.Picked = host => { Ports.SetMouseHost(code, host); panel.ReloadPorts(); };
            line.Shown.Click += (sender, e) =>
            {
                Ports.Hidden = line.Shown.Checked ? Ports.Hidden.Where(hidden => hidden != code).ToArray() : Ports.Hidden.Append(code).ToArray();
                panel.ReloadPorts();
            };
            lines.Add(line);
            portsCard.Controls.AddRange(new Control[] { line.Name, line.Mouse, line.Shown });
        }
        home.Picked = index => { Ports.KeyboardPort = index == 0 ? (byte?)null : panel.Codes[index - 1]; panel.ReloadPorts(); };
        portsCard.Controls.AddRange(new Control[] { homeTitle, homeDetail, home });
        Controls.AddRange(new Control[] { general, generalCard, hotKeyProblem, ports, portsCard, version, done });

        startup.Click += (sender, e) => Startup.Enabled = startup.Checked;
        hotKeys.Click += (sender, e) => { Ports.HotKeysEnabled = hotKeys.Checked; hotKeysChanged(); panel.ReloadPorts(); };
        language.Picked = index => { Chosen = Languages[index].Code; languageChanged(); };
        done.Click += (sender, e) => Close();
        Activated += (sender, e) => startup.Checked = Startup.Enabled; // 작업 관리자에서 바꿨을 수 있다.
        panel.PortsChanged += ReloadValues;
        ReloadValues();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) panel.PortsChanged -= ReloadValues;
        base.Dispose(disposing);
    }

    void ReloadValues()
    {
        Text = Tr("settings");
        general.Text = Tr("general");
        startup.Text = Tr("startup");
        startup.Detail = Tr("startupDetail");
        hotKeys.Text = Tr("hotKeys");
        hotKeys.Detail = Tr("hotKeyHint", "Ctrl+Alt+Shift");
        languageTitle.Text = Tr("language");
        ports.Text = Tr("ports");
        nameTitle.Text = Tr("name");
        mouseTitle.Text = Tr("mouseColumn");
        shownTitle.Text = Tr("show");
        homeTitle.Text = Tr("homePort");
        homeDetail.Text = Tr("homeDetail");
        done.Text = Tr("done");
        language.Show(Languages.Select(choice => choice.Name).ToArray(), CurrentIndex);
        language.AccessibleName = $"{languageTitle.Text} {language.Text}";
        startup.Checked = Startup.Enabled;
        hotKeys.Checked = Ports.HotKeysEnabled;
        hotKeyProblem.Text = panel.HotKeyProblem;
        foreach (var line in lines)
        {
            var name = Ports.Name(line.Code);
            line.Name.Text = name;
            line.Mouse.Show(new[] { Tr("mouseNone"), Tr("mouseHost", 1), Tr("mouseHost", 2), Tr("mouseHost", 3) }, Ports.MouseHost(line.Code));
            line.Mouse.AccessibleName = $"{name}, {Tr("mouseNumber")} {line.Mouse.Text}";
            line.Shown.Checked = !Ports.Hidden.Contains(line.Code);
            line.Shown.AccessibleName = Tr("showPort", name);
        }
        home.Show(new[] { Tr("homeNone") }.Concat(panel.Codes.Select(Ports.Name)).ToArray(), Ports.KeyboardPort is byte code ? Array.IndexOf(panel.Codes, code) + 1 : 0);
        home.AccessibleName = $"{Tr("homePort")} {home.Text}";
        Relayout();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        CenterOn(Screen.FromPoint(Cursor.Position).WorkingArea);
    }

    protected override Size Arrange()
    {
        int width = S(430), pad = S(20), inner = width - pad * 2, gap = S(12), row = S(60), edge = S(14), drop = S(112), shown = S(46), line = S(45);

        void Middle(TextBlock text, int x, int top, int height, int space) => text.Place(x, top + (height - text.HeightFor(space)) / 2, space);

        PlaceHeader(width);
        var y = general.Place(pad + S(2), HeaderHeight, inner) + S(8);
        generalCard.SetBounds(pad, y, inner, row * 2 + line);
        startup.SetBounds(S(10), S(3), inner - S(20), row - S(6));
        hotKeys.SetBounds(S(10), row + S(3), inner - S(20), row - S(6));
        Middle(languageTitle, edge, row * 2, line, inner - edge * 3 - drop);
        language.SetBounds(inner - edge - drop, row * 2 + (line - S(30)) / 2, drop, S(30));
        generalCard.SetLines(new[] { row, row * 2 });
        y = generalCard.Bottom + gap;
        hotKeyProblem.Visible = hotKeyProblem.Text != "";
        if (hotKeyProblem.Text != "") y = hotKeyProblem.Place(pad, y, inner) + gap;

        y = ports.Place(pad + S(2), y, inner) + S(8);
        int header = S(34), shownLeft = inner - edge - shown, mouseLeft = shownLeft - S(12) - drop;
        Middle(nameTitle, edge, 0, header, mouseLeft - edge);
        Middle(mouseTitle, mouseLeft, 0, header, drop);
        var titleWidth = Theme.TextWidth(shownTitle.Text, Theme.Font(12 * Ratio)) + S(2);
        Middle(shownTitle, inner - edge - titleWidth, 0, header, titleWidth);
        var top = header;
        var tops = new List<int>();
        foreach (var port in lines)
        {
            tops.Add(top);
            Middle(port.Name, edge, top, line, mouseLeft - edge - S(8));
            port.Mouse.SetBounds(mouseLeft, top + (line - S(30)) / 2, drop, S(30));
            port.Shown.SetBounds(shownLeft + S(4), top + (line - S(30)) / 2, shown, S(30));
            top += line;
        }
        tops.Add(top);
        homeTitle.Place(edge, top + S(9), inner - edge * 3 - drop);
        homeDetail.Place(edge, top + S(31), inner - edge * 3 - drop);
        home.SetBounds(inner - edge - drop, top + (row - S(30)) / 2, drop, S(30));
        portsCard.SetBounds(pad, y, inner, top + row);
        portsCard.SetLines(tops);

        y = portsCard.Bottom + gap;
        done.SetBounds(width - pad - S(76), y, S(76), S(34));
        Middle(version, pad + S(2), y, done.Height, inner - S(90));
        return new Size(width, done.Bottom + pad);
    }
}

// 트레이 아이콘과 단축키. 왼쪽 클릭은 패널, 오른쪽 클릭은 메뉴를 연다.
sealed class TrayApp : ApplicationContext
{
    readonly NotifyIcon tray = new NotifyIcon { Text = Tr("appTitle"), Icon = LoadIcon(), Visible = true };
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly PanelForm panel = new PanelForm();
    readonly HotKeys hotKeys;
    SettingsForm settings;
    LanguageForm languages;
    bool closing;

    public TrayApp(EventWaitHandle showRequest, bool background)
    {
        hotKeys = new HotKeys(index => panel.SwitchByHotKey(index + 1));
        ApplyHotKeys();
        panel.SettingsRequested += OpenSettings;

        menu.Items.Add(Tr("settingsMenu"), null, (sender, e) => OpenSettings());
        menu.Items.Add(Tr("quit"), null, (sender, e) => { tray.Visible = false; ExitThread(); });
        menu.Opening += (sender, e) => MenuRenderer.Apply(menu, Native.ScaleAt(Cursor.Position));
        tray.ContextMenuStrip = menu;
        tray.MouseDown += (sender, e) => closing = panel.OpenOrJustClosed;
        tray.MouseClick += (sender, e) => 
        {
            if (e.Button != MouseButtons.Left) return;
            if (closing) panel.ClosePanel();
            else OpenPanel(Cursor.Position);
        };

        if (background)
        {
            // 패널을 띄우지 않아도 다른 스레드의 BeginInvoke를 받으려면 핸들이 있어야 한다.
            _ = panel.Handle;
            panel.RefreshCurrent();
        }
        else OpenPanel();
        panel.WatchKeyboard();
        // 이미 실행 중일 때 exe를 다시 실행하면 패널을 연다.
        ThreadPool.RegisterWaitForSingleObject(showRequest, (state, timedOut) => panel.BeginInvoke((Action)(() => OpenPanel())), null, Timeout.Infinite, false);
    }

    // 처음 열 때는 언어부터 고른다. 로그인할 때 창 없이 실행했다면 아이콘을 처음 누를 때 묻는다.
    void OpenPanel(Point? icon = null)
    {
        if (Chosen != null)
        {
            panel.Open(icon);
            return;
        }
        if (languages == null)
        {
            languages = new LanguageForm();
            languages.FormClosed += (sender, e) =>
            {
                languages = null;
                if (e.CloseReason != CloseReason.UserClosing) return;
                ApplyLanguage();
                panel.BeginInvoke((Action)(() => panel.Open(icon)));
            };
            languages.Show();
        }
        languages.Activate();
    }

    void OpenSettings()
    {
        if (settings == null)
        {
            settings = new SettingsForm(panel, ApplyHotKeys, ApplyLanguage);
            settings.FormClosed += (sender, e) => settings = null;
            settings.Show();
        }
        settings.WindowState = FormWindowState.Normal;
        settings.Activate();
    }

    void ApplyLanguage()
    {
        tray.Text = Tr("appTitle");
        menu.Items[0].Text = Tr("settingsMenu");
        menu.Items[1].Text = Tr("quit");
        ApplyHotKeys();
        panel.ApplyLanguage();
    }

    void ApplyHotKeys()
    {
        var all = Enumerable.Range(0, Math.Min(panel.Codes.Length, 9)).ToArray();
        foreach (var index in all) hotKeys.Unregister(index);
        var failed = Ports.HotKeysEnabled ? all.Where(index => !hotKeys.Register(index)).ToArray() : new int[0];
        panel.HotKeyProblem = failed.Length == 0 ? "" : Tr("hotKeysTaken", string.Join(", ", failed.Select(index => $"Ctrl+Alt+Shift+{index + 1}")));
    }

    static Icon LoadIcon()
    {
        using (var stream = typeof(TrayApp).Assembly.GetManifestResourceStream("app.ico"))
            return new Icon(stream, SystemInformation.SmallIconSize);
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] arguments)
    {
        if (arguments.Contains("--quit"))
        {
            QuitOthers();
            return;
        }
        Application.EnableVisualStyles();
        // 설치 프로그램이 이 exe의 사본으로 설치·제거 화면을 띄운다(installer.nsi).
        if (arguments.Length == 2 && (arguments[0] == "--setup" || arguments[0] == "--uninstall"))
        {
            Application.Run(new SetupForm(arguments[1], arguments[0] == "--uninstall"));
            return;
        }
        using (var showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "MonitorSwitch.Show", out var isFirst))
        {
            if (!isFirst)
            {
                showRequest.Set();
                return;
            }
            Application.Run(new TrayApp(showRequest, arguments.Contains(Startup.BackgroundArgument)));
        }
    }

    // 설치 프로그램이 파일을 바꾸기 전에 부른다. 예전 단독 exe는 이름에 버전이 붙어 있어(MonitorSwitch-1.3.0.exe) 앞부분만 견준다.
    static void QuitOthers()
    {
        using (var self = Process.GetCurrentProcess())
            foreach (var process in Process.GetProcesses())
                using (process)
                {
                    if (process.Id == self.Id || process.SessionId != self.SessionId
                        || !process.ProcessName.StartsWith("MonitorSwitch", StringComparison.OrdinalIgnoreCase)
                        || process.ProcessName.IndexOf("Setup", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    try
                    {
                        process.Kill();
                        process.WaitForExit(5000);
                    }
                    catch (Exception error) when (error is InvalidOperationException || error is System.ComponentModel.Win32Exception) { }
                }
    }
}
