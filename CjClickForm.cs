using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]

namespace CjClick
{
    [System.ComponentModel.DesignerCategory("")]
    public class CjClickForm : Form
    {
        // 发送鼠标事件的结构
        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int dx;
            public int dy;
            public int mouseData;
            public MouseEventFlag dwFlags;
            public int time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public int type;
            public MouseInput mi;
        }

        [Flags]
        private enum MouseEventFlag : uint
        {
            MOUSEEVENTF_LEFTDOWN = 0x0002,
            MOUSEEVENTF_LEFTUP = 0x0004,
            MOUSEEVENTF_RIGHTDOWN = 0x0008,
            MOUSEEVENTF_RIGHTUP = 0x0010,
            MOUSEEVENTF_WHEEL = 0x0800,
        }

        private const int HotkeyId = 0x1234;
        private const int WmHotkey = 0x0312;
        private const int ModNorepeat = 0x4000;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, int fsModifiers, Keys vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern int SendInput(uint nInputs, ref Input pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        // 应用配置（保存在系统临时目录）
        private sealed class AppConfig
        {
            public string Hotkey = "F6";
            public int IntervalMs = 100;
            public int ActionIndex = 0;
            public int ScrollAmount = 120;
            public string Count = "0";
            public string ProgramPath = string.Empty;

            public static AppConfig Load(string path)
            {
                var cfg = new AppConfig();

                if (!File.Exists(path))
                {
                    return cfg;
                }

                try
                {
                    var lines = File.ReadAllLines(path);
                    if (lines.Length >= 6)
                    {
                        cfg.Hotkey = string.IsNullOrWhiteSpace(lines[0]) ? cfg.Hotkey : lines[0];

                        int interval;
                        if (int.TryParse(lines[1], out interval))
                        {
                            cfg.IntervalMs = Math.Max(0, interval);
                        }

                        int actionIndex;
                        if (int.TryParse(lines[2], out actionIndex))
                        {
                            cfg.ActionIndex = Math.Max(0, actionIndex);
                        }

                        int scroll;
                        if (int.TryParse(lines[3], out scroll))
                        {
                            cfg.ScrollAmount = scroll == 0 ? 120 : scroll;
                        }

                        cfg.Count = lines[4];
                        cfg.ProgramPath = lines[5];
                    }
                }
                catch
                {
                    // 忽略解析错误，使用默认配置
                }

                return cfg;
            }

            public void Save(string path)
            {
                try
                {
                    var lines = new[]
                    {
                        Hotkey,
                        IntervalMs.ToString(CultureInfo.InvariantCulture),
                        ActionIndex.ToString(CultureInfo.InvariantCulture),
                        ScrollAmount.ToString(CultureInfo.InvariantCulture),
                        Count ?? string.Empty,
                        ProgramPath ?? string.Empty,
                    };

                    File.WriteAllLines(path, lines);
                }
                catch
                {
                    // 写失败就算了，不影响使用
                }
            }
        }

        // 字段
        private readonly bool _isZh;
        private readonly string _iniPath;
        private readonly AppConfig _cfg;

        private Input _input;
        private CancellationTokenSource _cts;
        private NotifyIcon _trayIcon;

        private TextBox _txtInterval;
        private TextBox _txtCountOrPath;
        private ComboBox _cbAction;
        private DateTimePicker _dtTrigger;
        private ComboBox _cbHotkey;
        private Button _btnToggle;
        private Label _lblCountOrPath;
        private Label _lblStatus;

        public CjClickForm()
        {
            // 语言、DPI
            CultureInfo culture = InputLanguage.CurrentInputLanguage.Culture;
            _isZh = culture.Name.IndexOf("zh-", StringComparison.OrdinalIgnoreCase) > -1;

            try
            {
                SetProcessDPIAware();
            }
            catch
            {
            }

            // 配置文件路径（系统临时目录）
            _iniPath = Path.Combine(Path.GetTempPath(), "CjClick.ini");
            _cfg = AppConfig.Load(_iniPath);

            // 默认 INPUT_MOUSE
            _input.type = 0;

            // ----- 窗体外观 -----
            Text = "CjClick - 鼠标连点器";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = true;
            ClientSize = new Size(430, 250);
            Font = new Font("Segoe UI", 9F);

            // 根据系统浅/深色调整背景
            bool dark = false;
            try
            {
                dark = (int)Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme",
                    -1) == 0;
            }
            catch
            {
            }

            BackColor = dark ? Color.FromArgb(40, 40, 40) : Color.WhiteSmoke;
            ForeColor = dark ? Color.Gainsboro : Color.Black;

            InitControls();
            InitTrayIcon();
            UpdateUiFromConfig();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterGlobalHotkey();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 直接真正退出程序

            // 停止连点任务
            StopClicking();

            // 保存配置到临时目录
            _cfg.Save(_iniPath);

            // 清理托盘图标
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }

            // 注销全局热键
            UnregisterHotKey(Handle, HotkeyId);

            base.OnFormClosing(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmHotkey && m.WParam.ToInt32() == HotkeyId)
            {
                ToggleStartStop();
                return;
            }

            base.WndProc(ref m);
        }

        // =============== 初始化 UI ===============

        private void InitControls()
        {
            int marginX = 20;
            int labelWidth = 170;
            int controlLeft = marginX + labelWidth + 10;
            int top = 20;
            int rowHeight = 30;

            // 标题
            Label lblTitle = new Label();
            lblTitle.Text = _isZh ? "CjClick 鼠标连点器" : "CjClick Mouse Clicker";
            lblTitle.AutoSize = true;
            lblTitle.Font = new Font(Font.FontFamily, 11F, FontStyle.Bold);
            lblTitle.Location = new Point(marginX, top);
            Controls.Add(lblTitle);

            top += rowHeight + 10;

            // 间隔
            Label lblInterval = new Label();
            lblInterval.Text = _isZh ? "间隔 (毫秒 ms)：" : "Interval (ms):";
            lblInterval.AutoSize = true;
            lblInterval.Location = new Point(marginX, top + 3);

            _txtInterval = new TextBox();
            _txtInterval.Width = 80;
            _txtInterval.Location = new Point(controlLeft, top);
            _txtInterval.TextChanged += delegate
            {
                int v;
                if (int.TryParse(_txtInterval.Text.Trim(), out v) && v >= 0)
                {
                    _cfg.IntervalMs = v;
                }
            };

            Controls.Add(lblInterval);
            Controls.Add(_txtInterval);

            top += rowHeight;

            // 点击次数 / 程序路径
            _lblCountOrPath = new Label();
            _lblCountOrPath.AutoSize = true;
            _lblCountOrPath.Location = new Point(marginX, top + 3);

            _txtCountOrPath = new TextBox();
            _txtCountOrPath.Width = 180;
            _txtCountOrPath.Location = new Point(controlLeft, top);
            _txtCountOrPath.TextChanged += delegate
            {
                if (IsLaunchProgramSelected())
                {
                    _cfg.ProgramPath = _txtCountOrPath.Text.Trim();
                }
                else
                {
                    _cfg.Count = _txtCountOrPath.Text.Trim();
                }
            };

            Controls.Add(_lblCountOrPath);
            Controls.Add(_txtCountOrPath);

            top += rowHeight;

            // 动作
            Label lblAction = new Label();
            lblAction.Text = _isZh ? "动作 (Action)：" : "Action:";
            lblAction.AutoSize = true;
            lblAction.Location = new Point(marginX, top + 3);

            _cbAction = new ComboBox();
            _cbAction.DropDownStyle = ComboBoxStyle.DropDownList;
            _cbAction.Location = new Point(controlLeft, top);
            _cbAction.Width = 200;

            _cbAction.Items.Add(_isZh ? "左键单击 (Left Click)" : "Left Click");
            _cbAction.Items.Add(_isZh ? "右键单击 (Right Click)" : "Right Click");
            _cbAction.Items.Add(_isZh ? "左键长按 (Left Long Press)" : "Left Long Press");
            _cbAction.Items.Add(_isZh ? "右键长按 (Right Long Press)" : "Right Long Press");
            _cbAction.Items.Add(_isZh ? "滚轮向上 (Scroll Up)" : "Scroll Up");
            _cbAction.Items.Add(_isZh ? "滚轮向下 (Scroll Down)" : "Scroll Down");
            _cbAction.Items.Add(_isZh ? "启动程序 (Launch Program)" : "Launch Program");

            _cbAction.SelectedIndexChanged += delegate
            {
                _cfg.ActionIndex = _cbAction.SelectedIndex;
                UpdateCountOrPathLabelAndText();
            };

            Controls.Add(lblAction);
            Controls.Add(_cbAction);

            top += rowHeight;

            // 定时开始
            Label lblTrigger = new Label();
            lblTrigger.Text = _isZh ? "定时开始 (Start at)：" : "Start at:";
            lblTrigger.AutoSize = true;
            lblTrigger.Location = new Point(marginX, top + 3);

            _dtTrigger = new DateTimePicker();
            _dtTrigger.Format = DateTimePickerFormat.Custom;
            _dtTrigger.CustomFormat = "yyyy-MM-dd HH:mm:ss";
            _dtTrigger.Width = 200;
            _dtTrigger.Location = new Point(controlLeft, top);
            _dtTrigger.Value = DateTime.Now;

            Controls.Add(lblTrigger);
            Controls.Add(_dtTrigger);

            top += rowHeight;

            // 热键
            Label lblHotkey = new Label();
            lblHotkey.Text = _isZh ? "全局热键：" : "Global Hotkey:";
            lblHotkey.AutoSize = true;
            lblHotkey.Location = new Point(marginX, top + 3);

            _cbHotkey = new ComboBox();
            _cbHotkey.DropDownStyle = ComboBoxStyle.DropDownList;
            _cbHotkey.Width = 80;
            _cbHotkey.Location = new Point(controlLeft, top);

            for (int i = 1; i <= 12; i++)
            {
                _cbHotkey.Items.Add("F" + i.ToString(CultureInfo.InvariantCulture));
            }

            _cbHotkey.SelectedIndexChanged += delegate
            {
                _cfg.Hotkey = _cbHotkey.SelectedItem != null ? _cbHotkey.SelectedItem.ToString() : "F6";
                RegisterGlobalHotkey();
                UpdateButtonText();
            };

            Controls.Add(lblHotkey);
            Controls.Add(_cbHotkey);

            // 启动/停止按钮
            _btnToggle = new Button();
            _btnToggle.Width = 160;
            _btnToggle.Height = 32;
            _btnToggle.Location = new Point(controlLeft, top + rowHeight + 5);
            _btnToggle.Click += delegate
            {
                ToggleStartStop();
            };
            Controls.Add(_btnToggle);

            // 状态栏
            _lblStatus = new Label();
            _lblStatus.AutoSize = true;
            _lblStatus.Location = new Point(marginX, ClientSize.Height - 30);
            _lblStatus.Text = _isZh ? "状态：就绪" : "Status: Ready";
            Controls.Add(_lblStatus);
        }

        private void InitTrayIcon()
        {
            Icon icon = null;
            try
            {
                icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = icon ?? SystemIcons.Application;
            _trayIcon.Visible = true;
            _trayIcon.Text = "CjClick";

            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem showItem = new ToolStripMenuItem(_isZh ? "显示窗口" : "Show Window");
            ToolStripMenuItem exitItem = new ToolStripMenuItem(_isZh ? "退出" : "Exit");

            showItem.Click += delegate
            {
                Show();
                ShowInTaskbar = true;
                WindowState = FormWindowState.Normal;
                Activate();
            };

            exitItem.Click += delegate
            {
                Close();   // 触发 OnFormClosing，直接退出
            };

            menu.Items.Add(showItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.DoubleClick += delegate
            {
                Show();
                ShowInTaskbar = true;
                WindowState = FormWindowState.Normal;
                Activate();
            };

            Resize += delegate
            {
                if (WindowState == FormWindowState.Minimized)
                {
                    Hide();
                    ShowInTaskbar = false;
                    if (_trayIcon != null)
                    {
                        _trayIcon.ShowBalloonTip(
                            800,
                            "CjClick",
                            _isZh ? "已最小化到托盘，双击图标可恢复。" : "Minimized to tray. Double-click to restore.",
                            ToolTipIcon.Info);
                    }
                }
            };
        }

        private void UpdateUiFromConfig()
        {
            // Interval
            _txtInterval.Text = _cfg.IntervalMs.ToString(CultureInfo.InvariantCulture);

            // Action
            if (_cfg.ActionIndex >= 0 && _cfg.ActionIndex < _cbAction.Items.Count)
            {
                _cbAction.SelectedIndex = _cfg.ActionIndex;
            }
            else
            {
                _cbAction.SelectedIndex = 0;
            }

            // Count / Program path Label & Text
            UpdateCountOrPathLabelAndText();

            // Hotkey
            string hotkey = _cfg.Hotkey;
            if (string.IsNullOrWhiteSpace(hotkey))
            {
                hotkey = "F6";
            }

            int index = _cbHotkey.Items.IndexOf(hotkey);
            if (index >= 0)
            {
                _cbHotkey.SelectedIndex = index;
            }
            else
            {
                _cbHotkey.SelectedIndex = _cbHotkey.Items.IndexOf("F6");
            }

            UpdateButtonText();
        }

        private void UpdateCountOrPathLabelAndText()
        {
            if (IsLaunchProgramSelected())
            {
                _lblCountOrPath.Text = _isZh ? "程序路径：" : "Program Path:";
                _txtCountOrPath.Text = _cfg.ProgramPath;
            }
            else
            {
                _lblCountOrPath.Text = _isZh ? "点击次数 (0 = 无限)：" : "Click Count (0 = infinite):";
                _txtCountOrPath.Text = _cfg.Count;
            }
        }

        private void UpdateButtonText()
        {
            bool running = _cts != null;
            string hotkey = _cfg.Hotkey;
            if (string.IsNullOrWhiteSpace(hotkey))
            {
                hotkey = "F6";
            }

            if (running)
            {
                _btnToggle.Text = _isZh ? ("停止 (" + hotkey + ")") : ("Stop (" + hotkey + ")");
                _lblStatus.Text = _isZh ? "状态：运行中..." : "Status: Running...";
            }
            else
            {
                _btnToggle.Text = _isZh ? ("开始 (" + hotkey + ")") : ("Start (" + hotkey + ")");
                _lblStatus.Text = _isZh ? "状态：就绪" : "Status: Ready";
            }
        }

        private void RegisterGlobalHotkey()
        {
            if (!IsHandleCreated)
            {
                return;
            }

            UnregisterHotKey(Handle, HotkeyId);

            string hotkey = _cfg.Hotkey;
            if (string.IsNullOrWhiteSpace(hotkey))
            {
                hotkey = "F6";
            }

            Keys key;
            if (Enum.TryParse(hotkey, out key))
            {
                try
                {
                    RegisterHotKey(Handle, HotkeyId, ModNorepeat, key);
                }
                catch
                {
                    // 注册失败就静默
                }
            }
        }

        private bool IsLaunchProgramSelected()
        {
            return _cbAction.SelectedIndex == 6;
        }

        // =============== 点击逻辑 ===============

        private void ToggleStartStop()
        {
            if (_cts == null)
            {
                StartClicking();
            }
            else
            {
                StopClicking();
            }
        }

        private void StartClicking()
        {
            if (_cts != null)
            {
                return;
            }

            int intervalMs;
            if (!int.TryParse(_txtInterval.Text.Trim(), out intervalMs) || intervalMs < 0)
            {
                MessageBox.Show(
                    _isZh ? "间隔必须是大于等于 0 的整数（毫秒）。" : "Interval must be a non-negative integer (ms).",
                    "CjClick",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            _cfg.IntervalMs = intervalMs;

            int actionIndex = _cbAction.SelectedIndex;
            _cfg.ActionIndex = actionIndex;

            bool isLaunchProgram = IsLaunchProgramSelected();

            string inputText = _txtCountOrPath.Text.Trim();

            ulong maxCount = 0;
            bool infinite = true;

            if (isLaunchProgram)
            {
                if (string.IsNullOrWhiteSpace(inputText))
                {
                    MessageBox.Show(
                        _isZh ? "请输入要启动的程序路径（可以包含参数）。" : "Please enter a program path (and optional arguments).",
                        "CjClick",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                _cfg.ProgramPath = inputText;
            }
            else
            {
                _cfg.Count = inputText;
                if (!string.IsNullOrWhiteSpace(inputText))
                {
                    if (!ulong.TryParse(inputText, out maxCount))
                    {
                        MessageBox.Show(
                            _isZh ? "点击次数必须是非负整数。" : "Click count must be a non-negative integer.",
                            "CjClick",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                        return;
                    }

                    if (maxCount > 0)
                    {
                        infinite = false;
                    }
                }
            }

            _cfg.Save(_iniPath);

            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;

            _txtInterval.Enabled = false;
            _txtCountOrPath.Enabled = false;
            _cbAction.Enabled = false;
            _cbHotkey.Enabled = false;
            _dtTrigger.Enabled = false;
            UpdateButtonText();

            DateTime scheduled = _dtTrigger.Value;

            Task.Run(
                delegate
                {
                    try
                    {
                        // 等待到定时开始时间
                        if (scheduled > DateTime.Now)
                        {
                            TimeSpan delayTime = scheduled - DateTime.Now;
                            Task.Delay(delayTime, token).Wait();
                        }

                        if (token.IsCancellationRequested)
                        {
                            return;
                        }

                        if (isLaunchProgram)
                        {
                            LaunchProgramOnce(_cfg.ProgramPath);
                            return;
                        }

                        bool isScroll = actionIndex == 4 || actionIndex == 5;
                        bool isLongPress = actionIndex == 2 || actionIndex == 3;

                        MouseEventFlag downFlag;
                        MouseEventFlag upFlag;

                        if (actionIndex % 2 == 0)
                        {
                            // 左
                            downFlag = MouseEventFlag.MOUSEEVENTF_LEFTDOWN;
                            upFlag = MouseEventFlag.MOUSEEVENTF_LEFTUP;
                        }
                        else
                        {
                            // 右
                            downFlag = MouseEventFlag.MOUSEEVENTF_RIGHTDOWN;
                            upFlag = MouseEventFlag.MOUSEEVENTF_RIGHTUP;
                        }

                        int size = Marshal.SizeOf(_input);
                        bool pressedDown = false;
                        ulong count = 0;

                        while (!token.IsCancellationRequested && (infinite || count < maxCount))
                        {
                            if (isScroll)
                            {
                                _input.mi.dwFlags = MouseEventFlag.MOUSEEVENTF_WHEEL;
                                _input.mi.mouseData = actionIndex == 4 ? _cfg.ScrollAmount : -_cfg.ScrollAmount;
                                SendInput(1, ref _input, size);
                            }
                            else if (isLongPress)
                            {
                                if (!pressedDown)
                                {
                                    _input.mi.dwFlags = downFlag;
                                    SendInput(1, ref _input, size);
                                    pressedDown = true;
                                }
                            }
                            else
                            {
                                _input.mi.dwFlags = downFlag;
                                SendInput(1, ref _input, size);
                                _input.mi.dwFlags = upFlag;
                                SendInput(1, ref _input, size);
                            }

                            count++;

                            if (intervalMs > 0)
                            {
                                Task.Delay(intervalMs, token).Wait();
                            }
                        }

                        if (isLongPress && pressedDown)
                        {
                            _input.mi.dwFlags = upFlag;
                            SendInput(1, ref _input, size);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    finally
                    {
                        if (!IsDisposed)
                        {
                            BeginInvoke(
                                new Action(
                                    delegate
                                    {
                                        if (_cts != null)
                                        {
                                            _cts.Dispose();
                                            _cts = null;
                                        }

                                        _txtInterval.Enabled = true;
                                        _txtCountOrPath.Enabled = true;
                                        _cbAction.Enabled = true;
                                        _cbHotkey.Enabled = true;
                                        _dtTrigger.Enabled = true;

                                        UpdateButtonText();
                                    }));
                        }
                    }
                },
                token);
        }

        private void StopClicking()
        {
            if (_cts == null)
            {
                return;
            }

            try
            {
                _cts.Cancel();
            }
            catch
            {
            }
        }

        private static void LaunchProgramOnce(string raw)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return;
                }

                string path = raw;
                string args = null;
                int idx = raw.IndexOf(' ');

                if (idx > 0)
                {
                    // 这里改成 Substring，避免使用 C# 8 的范围语法
                    path = raw.Substring(0, idx);
                    if (idx + 1 < raw.Length)
                    {
                        args = raw.Substring(idx + 1);
                    }
                }

                System.Diagnostics.Process.Start(path, args);
            }
            catch
            {
                // 启动失败就静默
            }
        }
    }
}
