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
        Standard.FirstOrDefault(port => port.Code == code).Name ?? $"기타 입력 0x{code:X2}";

    // 전환할 때 보낼 번호. DX320UHD60은 HDMI 1을 0x11로 알려 주지만 0x12를 받아야 HDMI 1로 간다(0x11은 DP 1로 감).
    public static byte WriteCode(byte code) => code == 0x11 ? (byte)0x12 : code;

    public static string Name(byte code) =>
        Registry.GetValue(Key, $"name.{code}", null) is string name && name != "" ? name : DefaultName(code);

    public static void Rename(byte code, string name) => Registry.SetValue(Key, $"name.{code}", name);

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

// 포트 목록과 설정이 있는 창. 닫으면 트레이로 숨는다.
sealed class MainForm : ModernForm
{
    readonly byte[] codes = Ports.Load();
    readonly TextBlock status = new TextBlock { Pixels = 18, Strong = true };
    readonly WarningBar mouseProblem = new WarningBar { Pixels = 13 };
    readonly List<PortCard> cards = new List<PortCard>();
    readonly ModernButton showAll = new ModernButton { Text = "숨긴 포트 모두 보기" };
    readonly IconButton gear = new IconButton(Glyph.Gear, "설정");
    readonly IconButton back = new IconButton(Glyph.Back, "뒤로");
    readonly TextBlock settingsTitle = new TextBlock { Text = "설정", Pixels = 18, Strong = true };
    readonly SwitchRow startup = new SwitchRow { Text = "컴퓨터를 켜면 자동 실행", Detail = "로그인하면 창 없이 트레이에서 실행합니다." };
    readonly SwitchRow hotKeys = new SwitchRow { Text = "단축키로 포트 전환", Detail = "Ctrl+Alt+Shift + 숫자" };
    bool showsSettings, placed;
    // 모니터가 신호를 찾다가 되돌아올 수 있어 잠시 뒤에 실제 입력을 다시 읽는다.
    readonly System.Windows.Forms.Timer check = new System.Windows.Forms.Timer { Interval = 4000 };
    readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 3000 };
    KeyboardWatcher keyboard;
    byte target;
    int attemptsLeft;
    byte? lastPolled;
    DateTime lastTick = DateTime.Now;
    int followAttemptsLeft;
    DateTime lastPull;

    public byte? Current { get; private set; }
    public string MouseProblem => mouseProblem.Text;
    public event Action HotKeysChanged;
    public int PortCount => codes.Length;

    // 단축키 숫자는 포트를 숨겨도 바뀌지 않는다.
    public IEnumerable<(byte Code, int Number)> VisiblePorts
    {
        get
        {
            var hidden = Ports.Hidden;
            return codes.Select((code, index) => (code, index + 1)).Where(port => !hidden.Contains(port.code));
        }
    }

    public MainForm()
    {
        Text = "모니터 입력 전환 " + Application.ProductVersion;
        Controls.AddRange(new Control[] { status, mouseProblem, showAll, gear, back, settingsTitle, startup, hotKeys });

        showAll.Click += (sender, e) => { Ports.Hidden = new byte[0]; FillButtons(); };
        gear.Click += (sender, e) => ShowPage(true);
        back.Click += (sender, e) => ShowPage(false);
        startup.Click += (sender, e) => Startup.Enabled = startup.Checked;
        hotKeys.Click += (sender, e) =>
        {
            Ports.HotKeysEnabled = hotKeys.Checked;
            FillButtons();
            HotKeysChanged?.Invoke();
        };
        status.TextChanged += (sender, e) => Relayout();
        mouseProblem.TextChanged += (sender, e) => Relayout();
        check.Tick += (sender, e) =>
        {
            RefreshCurrent();
            // 전환 직후에는 모니터가 답하지 않을 때가 있어 몇 번 더 묻는다.
            if (Current == null && --attemptsLeft > 0) return;
            check.Stop();
            if (Current != null && Current != target)
                status.Text = $"{Ports.Name(target)}(으)로 바뀌지 않았습니다. 기기가 꺼져 있거나 연결되지 않은 포트일 수 있습니다.";
        };
        poll.Tick += (sender, e) => PollMonitor();
        Activated += (sender, e) =>
        {
            if (!check.Enabled) RefreshCurrent();
            startup.Checked = Startup.Enabled; // 트레이 메뉴나 작업 관리자에서 바꿨을 수 있다.
        };
        FormClosing += (sender, e) =>
        {
            if (e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            Hide();
        };
        FillButtons();
    }

    void ShowPage(bool settings)
    {
        showsSettings = settings;
        startup.Checked = Startup.Enabled;
        hotKeys.Checked = Ports.HotKeysEnabled;
        Relayout();
        if (settings) back.Focus();
        else gear.Focus();
    }

    protected override Size Arrange()
    {
        int width = S(460), pad = S(20), inner = width - pad * 2, top = S(14), button = S(36), row = S(66), gap = S(6);
        foreach (var control in new Control[] { back, settingsTitle, startup, hotKeys }) control.Visible = showsSettings;
        foreach (var control in new Control[] { status, gear }.Concat(cards)) control.Visible = !showsSettings;
        mouseProblem.Visible = !showsSettings && mouseProblem.Text != "";
        showAll.Visible = !showsSettings && Ports.Hidden.Length > 0;

        // 제목 한 줄은 오른쪽(왼쪽) 아이콘 버튼과 높이를 맞춘다.
        int Title(TextBlock text, int x, int space)
        {
            var height = text.HeightFor(space);
            return Math.Max(text.Place(x, top + Math.Max(0, (button - height) / 2), space), top + button) + S(12);
        }
        if (showsSettings)
        {
            back.SetBounds(pad - S(8), top, button, button);
            var next = Title(settingsTitle, back.Right + S(6), inner - button);
            foreach (var option in new[] { startup, hotKeys })
            {
                option.SetBounds(pad, next, inner, row);
                next = option.Bottom + gap;
            }
            return new Size(width, next - gap + pad);
        }
        gear.SetBounds(width - pad - button + S(8), top, button, button);
        var y = Title(status, pad, inner - button);
        if (mouseProblem.Text != "") y = mouseProblem.Place(pad, y, inner) + S(10);
        foreach (var card in cards)
        {
            card.SetBounds(pad, y, inner, row);
            y = card.Bottom + gap;
        }
        if (Ports.Hidden.Length > 0)
        {
            showAll.SetBounds(pad, y + S(6), showAll.NaturalWidth, S(34));
            y = showAll.Bottom + gap;
        }
        return new Size(width, y - gap + pad);
    }

    public void WatchKeyboard()
    {
        keyboard = new KeyboardWatcher(KeyPressed);
        poll.Start();
    }

    // 모니터가 다른 포트를 보여 주는데 이 컴퓨터에서 키가 눌리면, 키보드가 넘어온 것이므로 모니터를 불러온다.
    void KeyPressed()
    {
        if (!(Ports.KeyboardPort is byte home) || Current == null || Current == home) return;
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
        if (now != Current) RefreshCurrent();
        if (now == home) followAttemptsLeft = 0;
        else if (lastPolled == home) followAttemptsLeft = 3;
        lastPolled = now;
        if (followAttemptsLeft > 0)
            followAttemptsLeft = SendMouse(now, true) == Mouse.SendResult.Failed ? followAttemptsLeft - 1 : 0;
    }

    public void OpenSettings()
    {
        Open();
        ShowPage(true);
    }

    public void Open()
    {
        if (!placed)
        {
            _ = Handle;
            CenterOn(Screen.PrimaryScreen.WorkingArea);
            placed = true;
        }
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    public void RefreshCurrent()
    {
        Current = Monitor.CurrentInput();
        status.Text = Current is byte code ? $"현재 입력: {Ports.Name(code)}" : "모니터가 응답하지 않습니다.";
        HighlightCurrent();
    }

    public void SwitchInput(byte code, bool withMouse = true)
    {
        ShowMouseProblem("");
        if (!Monitor.SwitchInput(Ports.WriteCode(code)))
        {
            System.Media.SystemSounds.Beep.Play();
            status.Text = "모니터에 명령을 보내지 못했습니다.";
            return;
        }
        target = code;
        attemptsLeft = 4;
        status.Text = $"{Ports.Name(code)}(으)로 전환하는 중…";
        check.Stop();
        check.Start();
        if (withMouse) SendMouse(code);
    }

    Mouse.SendResult? SendMouse(byte code, bool following = false)
    {
        var host = Ports.MouseHost(code);
        if (host == 0) return null;
        var result = Mouse.SendTo(host);
        // 이 컴퓨터로 불러올 때는 마우스를 가진 컴퓨터가 보내 주고, 뒤따라 보낼 때는 이미 떠났을 수 있다.
        var expected = following || code == Ports.KeyboardPort;
        ShowMouseProblem(result == Mouse.SendResult.NotHere ? expected ? "" : "마우스가 이 컴퓨터에 연결되어 있지 않아 보내지 못했습니다."
            : result == Mouse.SendResult.Failed ? "마우스가 전환 명령에 응답하지 않았습니다." : "");
        return result;
    }

    void ShowMouseProblem(string text) => mouseProblem.Text = text;

    void FillButtons()
    {
        foreach (var old in cards) old.Dispose();
        cards.Clear();
        foreach (var (code, number) in VisiblePorts)
        {
            var mouseHost = Ports.MouseHost(code);
            var followsKeyboard = Ports.KeyboardPort == code;
            var name = Ports.Name(code);
            var details = new[] { name == Ports.DefaultName(code) ? null : Ports.DefaultName(code), mouseHost == 0 ? null : $"마우스 {mouseHost}번", followsKeyboard ? "이 컴퓨터" : null };
            var card = new PortCard
            {
                Code = code, Title = name, Detail = string.Join("  ·  ", details.Where(detail => detail != null)),
                Shortcut = Ports.HotKeysEnabled ? $"Ctrl+Alt+Shift+{number}" : "",
            };
            card.Click += (sender, e) => SwitchInput(code);
            var menu = new ContextMenuStrip();
            menu.Opening += (sender, e) => MenuRenderer.Apply(menu, Ratio);
            menu.Items.Add("이름 바꾸기…", null, (sender, e) => RenamePort(code));
            var mouse = new ToolStripMenuItem("함께 보낼 마우스 번호");
            for (var host = 0; host <= 3; host++)
            {
                var choice = host;
                mouse.DropDownItems.Add(new ToolStripMenuItem(host == 0 ? "보내지 않음" : $"{host}번", null,
                    (sender, e) => { Ports.SetMouseHost(code, choice); BeginInvoke((Action)FillButtons); }) { Checked = host == mouseHost });
            }
            menu.Items.Add(mouse);
            menu.Items.Add(new ToolStripMenuItem("키보드를 쓰면 이 포트로 (이 컴퓨터의 포트)", null,
                (sender, e) => { Ports.KeyboardPort = followsKeyboard ? (byte?)null : code; BeginInvoke((Action)FillButtons); }) { Checked = followsKeyboard });
            menu.Items.Add("이 포트 숨기기", null, (sender, e) => { Ports.Hidden = Ports.Hidden.Append(code).ToArray(); BeginInvoke((Action)FillButtons); });
            card.ContextMenuStrip = menu;
            card.Disposed += (sender, e) => menu.Dispose();
            cards.Add(card);
            Controls.Add(card);
            card.TabIndex = number;
        }
        HighlightCurrent();
        Relayout();
    }

    void HighlightCurrent()
    {
        foreach (var card in cards) card.IsCurrent = card.Code == Current;
    }

    void RenamePort(byte code)
    {
        using (var dialog = new RenameDialog(Ports.DefaultName(code) + " 이름", Ports.Name(code)))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            Ports.Rename(code, dialog.Value);
            BeginInvoke((Action)FillButtons);
        }
    }
}

// 트레이 아이콘과 단축키
sealed class TrayApp : ApplicationContext
{
    readonly NotifyIcon tray = new NotifyIcon { Text = "모니터 입력 전환", Icon = LoadIcon(), Visible = true };
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly MainForm form = new MainForm();
    readonly HotKeys hotKeys;

    public TrayApp(EventWaitHandle showRequest, bool background)
    {
        // 숨긴 포트의 단축키는 무시한다.
        hotKeys = new HotKeys(index =>
        {
            foreach (var port in form.VisiblePorts.Where(port => port.Number == index + 1)) SwitchWithoutWindow(port.Code);
        });
        ApplyHotKeys();
        form.HotKeysChanged += ApplyHotKeys;

        menu.Opening += (sender, e) => { FillMenu(); MenuRenderer.Apply(menu, Native.ScaleAt(Cursor.Position)); e.Cancel = false; };
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (sender, e) => { if (e.Button == MouseButtons.Left) form.Open(); };

        if (background)
        {
            // 창을 띄우지 않아도 다른 스레드의 BeginInvoke를 받으려면 핸들이 있어야 한다.
            _ = form.Handle;
            form.RefreshCurrent();
        }
        else form.Open();
        form.WatchKeyboard();
        // 이미 실행 중일 때 exe를 다시 실행하면 창을 연다.
        ThreadPool.RegisterWaitForSingleObject(showRequest, (state, timedOut) => form.BeginInvoke((Action)form.Open), null, Timeout.Infinite, false);
    }

    void ApplyHotKeys()
    {
        var all = Enumerable.Range(0, Math.Min(form.PortCount, 9)).ToArray();
        foreach (var index in all) hotKeys.Unregister(index);
        if (!Ports.HotKeysEnabled) return;
        var failed = all.Where(index => !hotKeys.Register(index)).ToArray();
        if (failed.Length > 0)
            tray.ShowBalloonTip(5000, "단축키를 쓸 수 없음",
                "다른 프로그램이 사용 중: " + string.Join(", ", failed.Select(index => $"Ctrl+Alt+Shift+{index + 1}")), ToolTipIcon.Warning);
    }

    // 창 없이 전환했을 때 마우스를 못 보냈으면 이유를 알림으로 보여 준다.
    void SwitchWithoutWindow(byte code)
    {
        form.SwitchInput(code);
        if (form.MouseProblem != "") tray.ShowBalloonTip(5000, "마우스를 보내지 못함", form.MouseProblem, ToolTipIcon.Warning);
    }

    void FillMenu()
    {
        menu.Items.Clear();
        form.RefreshCurrent();
        if (form.Current == null)
        {
            menu.Items.Add(new ToolStripMenuItem("모니터가 응답하지 않음") { Enabled = false });
            menu.Items.Add(new ToolStripSeparator());
        }
        foreach (var (code, number) in form.VisiblePorts)
        {
            var mouseHost = Ports.MouseHost(code);
            menu.Items.Add(new ToolStripMenuItem(Ports.Name(code) + (mouseHost == 0 ? "" : $"  (마우스 {mouseHost})"), null, (sender, e) => SwitchWithoutWindow(code))
            {
                Checked = code == form.Current,
                ShortcutKeyDisplayString = Ports.HotKeysEnabled ? $"Ctrl+Alt+Shift+{number}" : "",
            });
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("창 열기", null, (sender, e) => form.Open());
        menu.Items.Add("설정…", null, (sender, e) => form.OpenSettings());
        var startup = Startup.Enabled;
        menu.Items.Add(new ToolStripMenuItem("컴퓨터를 켜면 자동 실행", null, (sender, e) => Startup.Enabled = !startup) { Checked = startup });
        menu.Items.Add("종료", null, (sender, e) => { tray.Visible = false; ExitThread(); });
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
