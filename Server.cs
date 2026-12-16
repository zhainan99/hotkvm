using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace HotKvm
{
    internal enum Target
    {
        Desktop = 0,
        Laptop = 1,
        E5 = 2
    }

    internal sealed class ServerForm : Form
    {
        private const int HeartbeatIntervalMs = 2000;
        private const double HeartbeatTimeoutSeconds = 8.0;
        private const int ClipboardDebounceMs = 150;

        private struct KeyInfo
        {
            public int Scan;
            public int Vk;
            public bool Extended;
        }

        private readonly NotifyIcon _tray;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _statusItem;
        private readonly ToolStripMenuItem _clientsItem;
        private readonly ToolStripMenuItem _noticeItem;
        private readonly ToolStripMenuItem _clipboardToggle;
        private readonly System.Windows.Forms.Timer _heartbeatTimer;
        private readonly System.Windows.Forms.Timer _clipboardTimer;
        private readonly Dictionary<string, Wire> _clients = new Dictionary<string, Wire>(StringComparer.OrdinalIgnoreCase);
        private readonly object _clientsLock = new object();
        private readonly Dictionary<int, KeyInfo> _forwardedKeys = new Dictionary<int, KeyInfo>();
        private readonly HashSet<int> _downKeys = new HashSet<int>();
        private readonly HashSet<int> _swallowedDigits = new HashSet<int>();
        private readonly HashSet<int> _staleKeys = new HashSet<int>();
        private readonly HashSet<int> _localReleaseKeys = new HashSet<int>();
        private readonly HashSet<byte> _downButtons = new HashSet<byte>();
        private readonly HashSet<byte> _forwardedButtons = new HashSet<byte>();
        private readonly HashSet<byte> _staleButtons = new HashSet<byte>();
        private readonly HashSet<byte> _localReleaseButtons = new HashSet<byte>();
        private TcpListener _listener;
        private Thread _acceptThread;
        private Native.LowLevelProc _keyboardProc;
        private Native.LowLevelProc _mouseProc;
        private IntPtr _keyboardHook = IntPtr.Zero;
        private IntPtr _mouseHook = IntPtr.Zero;
        private IntPtr _rawBuffer = IntPtr.Zero;
        private uint _rawBufferSize = 0;
        private volatile int _target = 0;
        private volatile bool _closing = false;
        private bool _clipboardSync = false;
        private string _lastNotice = "";
        private byte[] _remoteClipboardHash;
        private long _remoteClipboardTicks;
        private uint _remoteImageSequence;
        private const double ClipboardEchoSeconds = 2.0;
        private static readonly string[] ClipboardExclusionFormats = new string[]
        {
            "ExcludeClipboardContentFromMonitorProcessing",
            "CanIncludeInClipboardHistory",
            "CanUploadToCloudClipboard",
            "Clipboard Viewer Ignore"
        };

        public ServerForm()
        {
            Text = "HotKvm Server";
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Minimized;
            _menu = new ContextMenuStrip();
            _statusItem = new ToolStripMenuItem("当前：台式机");
            _statusItem.Enabled = false;
            _menu.Items.Add(_statusItem);
            _clientsItem = new ToolStripMenuItem("笔记本 离线   E5 离线");
            _clientsItem.Enabled = false;
            _menu.Items.Add(_clientsItem);
            _noticeItem = new ToolStripMenuItem("最近：无异常");
            _noticeItem.Enabled = false;
            _menu.Items.Add(_noticeItem);
            _menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem d = new ToolStripMenuItem("台式机   Ctrl+Alt+1");
            d.Click += delegate { SwitchTarget(Target.Desktop, false); };
            _menu.Items.Add(d);
            ToolStripMenuItem l = new ToolStripMenuItem("笔记本   Ctrl+Alt+2");
            l.Click += delegate { SwitchTarget(Target.Laptop, false); };
            _menu.Items.Add(l);
            ToolStripMenuItem e = new ToolStripMenuItem("E5   Ctrl+Alt+3");
            e.Click += delegate { SwitchTarget(Target.E5, false); };
            _menu.Items.Add(e);
            _menu.Items.Add(new ToolStripSeparator());
            _clipboardToggle = new ToolStripMenuItem("同步剪贴板（文本 + PNG，仅当前目标）");
            _clipboardToggle.CheckOnClick = true;
            _clipboardToggle.Click += delegate { ToggleClipboardSync(); };
            _menu.Items.Add(_clipboardToggle);
            ToolStripMenuItem sendNow = new ToolStripMenuItem("发送当前剪贴板到当前目标");
            sendNow.Click += delegate { SendClipboardNow(false); };
            _menu.Items.Add(sendNow);
            _menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem exit = new ToolStripMenuItem("退出");
            exit.Click += delegate { Close(); };
            _menu.Items.Add(exit);
            _tray = new NotifyIcon();
            _tray.Icon = SystemIcons.Application;
            _tray.Text = "HotKvm · 台式机";
            _tray.ContextMenuStrip = _menu;
            _tray.Visible = true;
            _heartbeatTimer = new System.Windows.Forms.Timer();
            _heartbeatTimer.Interval = HeartbeatIntervalMs;
            _heartbeatTimer.Tick += delegate { HeartbeatTick(); };
            _clipboardTimer = new System.Windows.Forms.Timer();
            _clipboardTimer.Interval = ClipboardDebounceMs;
            _clipboardTimer.Tick += delegate { ClipboardDebounceElapsed(); };
            UpdateTray();
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!IsHandleCreated) CreateHandle();
            base.SetVisibleCore(false);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Log.Write("HotKvm v" + Protocol.AppVersion + " wire=v" + Protocol.WireVersion + " starting");
            Log.Write("ui handle=0x" + Handle.ToInt64().ToString("X"));
            _keyboardProc = KeyboardProc;
            _mouseProc = MouseProc;
            IntPtr module = Native.GetModuleHandle(null);
            _keyboardHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _keyboardProc, module, 0);
            if (_keyboardHook == IntPtr.Zero)
            {
                Log.Write("SetWindowsHookEx keyboard FAILED err=" + Marshal.GetLastWin32Error());
                ShowBalloon("HotKvm 启动失败", "键盘钩子安装失败");
            }
            _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, module, 0);
            if (_mouseHook == IntPtr.Zero)
            {
                Log.Write("SetWindowsHookEx mouse FAILED err=" + Marshal.GetLastWin32Error());
                ShowBalloon("HotKvm 启动失败", "鼠标钩子安装失败");
            }
            Native.RAWINPUTDEVICE rid = new Native.RAWINPUTDEVICE();
            rid.usUsagePage = 0x01;
            rid.usUsage = 0x02;
            rid.dwFlags = 0x00000100; // RIDEV_INPUTSINK
            rid.hwndTarget = Handle;
            Native.RAWINPUTDEVICE[] arr = new Native.RAWINPUTDEVICE[] { rid };
            bool ok = Native.RegisterRawInputDevices(arr, 1, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE)));
            bool clip = Native.AddClipboardFormatListener(Handle);
            Log.Write("hooks kb=" + (_keyboardHook != IntPtr.Zero) + " mouse=" + (_mouseHook != IntPtr.Zero) + " raw=" + ok + " clip=" + clip + " err=" + Marshal.GetLastWin32Error());
            _heartbeatTimer.Start();
            try
            {
                _listener = new TcpListener(Protocol.BindAddress, Protocol.Port);
                _listener.Start();
                _acceptThread = new Thread(AcceptLoop);
                _acceptThread.IsBackground = true;
                _acceptThread.Name = "HotKvmAccept";
                _acceptThread.Start();
                Log.Write("listening " + Protocol.BindAddress + ":" + Protocol.Port);
            }
            catch (Exception ex)
            {
                Log.Write("listen FAILED: " + ex);
                ShowBalloon("HotKvm 启动失败", "端口 " + Protocol.Port + " 监听失败");
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _closing = true;
            Log.Write("shutting down");
            try { _heartbeatTimer.Stop(); _heartbeatTimer.Dispose(); } catch { }
            try { _clipboardTimer.Stop(); _clipboardTimer.Dispose(); } catch { }
            try { if (IsHandleCreated) Native.RemoveClipboardFormatListener(Handle); } catch { }
            try { if (_keyboardHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_keyboardHook); } catch { }
            try { if (_mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_mouseHook); } catch { }
            try { if (_listener != null) _listener.Stop(); } catch { }
            lock (_clientsLock)
            {
                foreach (Wire w in _clients.Values) { try { w.Close(); } catch { } }
                _clients.Clear();
            }
            try { if (_rawBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_rawBuffer); } catch { }
            try { _tray.Visible = false; _tray.Dispose(); } catch { }
            base.OnFormClosed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_INPUT)
            {
                try { HandleRawInput(m.LParam); } catch (Exception ex) { Log.Write("raw error " + ex.Message); }
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == Native.WM_CLIPBOARDUPDATE)
            {
                if (_clipboardSync)
                {
                    _clipboardTimer.Stop();
                    _clipboardTimer.Start();
                }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        private string NameFor(Target t)
        {
            if (t == Target.Laptop) return "laptop";
            if (t == Target.E5) return "e5";
            return "desktop";
        }

        private string LabelFor(Target t)
        {
            if (t == Target.Laptop) return "笔记本";
            if (t == Target.E5) return "E5";
            return "台式机";
        }

        private Target TargetForName(string name)
        {
            if (string.Equals(name, "laptop", StringComparison.OrdinalIgnoreCase)) return Target.Laptop;
            if (string.Equals(name, "e5", StringComparison.OrdinalIgnoreCase)) return Target.E5;
            return Target.Desktop;
        }

        private void UpdateTray()
        {
            Target t = (Target)_target;
            string label = LabelFor(t);
            Wire laptop = GetClient(Target.Laptop);
            Wire e5 = GetClient(Target.E5);
            bool laptopUp = laptop != null && !laptop.IsClosed;
            bool e5Up = e5 != null && !e5.IsClosed;
            try { _statusItem.Text = "当前：" + label + "   剪贴板同步：" + (_clipboardSync ? "开" : "关"); } catch { }
            try { _clientsItem.Text = DescribeClient(Target.Laptop, laptop) + "   " + DescribeClient(Target.E5, e5); } catch { }
            try { _noticeItem.Text = "最近：" + (_lastNotice.Length == 0 ? "无异常" : _lastNotice); } catch { }
            string tip = "HotKvm v" + Protocol.AppVersion + " · " + label + " · 笔" + (laptopUp ? "●" : "○") + " E5" + (e5Up ? "●" : "○");
            try { _tray.Text = tip.Substring(0, Math.Min(63, tip.Length)); } catch { }
        }

        private string DescribeClient(Target t, Wire w)
        {
            if (w == null || w.IsClosed) return LabelFor(t) + " 离线";
            string s = LabelFor(t) + " 在线";
            s += w.Version > 0 ? " v" + w.Version : " 旧版";
            if (w.SupportsClipboardText) s += " 剪贴板";
            return s;
        }

        private void PostUpdateTray()
        {
            try
            {
                if (!_closing && !IsDisposed && IsHandleCreated) BeginInvoke(new Action(UpdateTray));
            }
            catch { }
        }

        private void Note(string notice)
        {
            _lastNotice = notice;
            UpdateTray();
        }

        private void ShowBalloon(string title, string text)
        {
            try { _tray.ShowBalloonTip(2000, title, text, ToolTipIcon.Info); } catch { }
        }

        private void HeartbeatTick()
        {
            if (_closing) return;
            List<Wire> clients;
            lock (_clientsLock) { clients = new List<Wire>(_clients.Values); }
            long now = Stopwatch.GetTimestamp();
            foreach (Wire w in clients)
            {
                if (w.IsClosed) continue;
                if (w.SupportsHeartbeat)
                {
                    double silent = (now - w.LastPongTicks) / (double)Stopwatch.Frequency;
                    if (silent > HeartbeatTimeoutSeconds)
                    {
                        Log.Write("heartbeat timeout: " + w.Name + " silent=" + silent.ToString("0.0") + "s");
                        w.Close();
                        continue;
                    }
                }
                if (!w.SendPing()) w.Close();
            }
        }

        private void ToggleClipboardSync()
        {
            _clipboardSync = _clipboardToggle.Checked;
            if (!_clipboardSync)
            {
                _clipboardTimer.Stop();
                _remoteClipboardHash = null;
                _remoteImageSequence = 0;
            }
            if (_target != 0) SendClipboardModeTo((Target)_target, _clipboardSync);
            Log.Write("clipboard sync " + (_clipboardSync ? "on" : "off"));
            UpdateTray();
        }

        private void ClipboardDebounceElapsed()
        {
            _clipboardTimer.Stop();
            if (!_clipboardSync) return;
            if (_target == 0) return;
            SendClipboardNow(true);
        }

        private static bool IsClipboardExcluded(IDataObject data)
        {
            foreach (string format in ClipboardExclusionFormats)
            {
                try
                {
                    if (data.GetDataPresent(format, false)) return true;
                }
                catch { }
            }
            return false;
        }

        private string ReadClipboardText(out bool blocked)
        {
            blocked = false;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    if (!Clipboard.ContainsText(TextDataFormat.UnicodeText)) return null;
                    IDataObject data = Clipboard.GetDataObject();
                    if (data == null) return null;
                    if (IsClipboardExcluded(data))
                    {
                        Log.Write("clipboard skipped: source marked private");
                        blocked = true;
                        return null;
                    }
                    return Clipboard.GetText(TextDataFormat.UnicodeText);
                }
                catch (ExternalException)
                {
                    Thread.Sleep(20);
                }
                catch (Exception ex)
                {
                    Log.Write("clipboard read failed: " + ex.GetType().Name);
                    blocked = true;
                    return null;
                }
            }
            Log.Write("clipboard read failed: busy");
            blocked = true;
            return null;
        }

        private static bool IsPng(byte[] bytes)
        {
            return bytes != null && bytes.Length >= 8 &&
                bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
                bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A;
        }

        private byte[] ReadClipboardPng(out bool blocked)
        {
            blocked = false;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    if (!Clipboard.ContainsImage()) return null;
                    IDataObject data = Clipboard.GetDataObject();
                    if (data == null) return null;
                    if (IsClipboardExcluded(data))
                    {
                        Log.Write("clipboard skipped: source marked private");
                        blocked = true;
                        return null;
                    }
                    using (Image image = Clipboard.GetImage())
                    {
                        if (image == null) return null;
                        using (MemoryStream ms = new MemoryStream())
                        {
                            image.Save(ms, ImageFormat.Png);
                            byte[] png = ms.ToArray();
                            if (png.Length > Protocol.MaxImageBytes)
                            {
                                Log.Write("clipboard skipped: image too large bytes=" + png.Length);
                                blocked = true;
                                return null;
                            }
                            return png;
                        }
                    }
                }
                catch (ExternalException)
                {
                    Thread.Sleep(20);
                }
                catch (Exception ex)
                {
                    Log.Write("clipboard image read failed: " + ex.GetType().Name);
                    blocked = true;
                    return null;
                }
            }
            Log.Write("clipboard image read failed: busy");
            blocked = true;
            return null;
        }

        private void SendClipboardNow(bool automatic)
        {
            Target t = (Target)_target;
            if (t == Target.Desktop)
            {
                Log.Write("clipboard skipped: desktop is active");
                if (!automatic) Note("未发送：当前目标是台式机");
                return;
            }
            Wire w = GetClient(t);
            if (w == null || w.IsClosed || (!w.SupportsClipboardText && !w.SupportsClipboardImage))
            {
                Log.Write("clipboard skipped: " + NameFor(t) + " cannot receive");
                if (!automatic) Note("未发送：" + LabelFor(t) + " 不在线或不支持剪贴板");
                return;
            }
            bool blocked;
            string text = ReadClipboardText(out blocked);
            if (blocked)
            {
                if (!automatic) Note("未发送：剪贴板带隐私标记或正忙");
                return;
            }
            if (!string.IsNullOrEmpty(text))
            {
                if (!w.SupportsClipboardText)
                {
                    Log.Write("clipboard skipped: " + w.Name + " cannot receive text");
                    if (!automatic) Note("未发送：" + LabelFor(t) + " 不支持文本剪贴板");
                    return;
                }
                if (text.Length > Protocol.MaxClipboardBytes)
                {
                    Log.Write("clipboard skipped: too large chars=" + text.Length);
                    if (!automatic) Note("未发送：剪贴板超过 256 KiB");
                    return;
                }
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                if (bytes.Length > Protocol.MaxClipboardBytes)
                {
                    Log.Write("clipboard skipped: too large bytes=" + bytes.Length);
                    if (!automatic) Note("未发送：剪贴板超过 256 KiB");
                    return;
                }
                if (automatic && IsRecentRemoteClipboard(bytes))
                {
                    Log.Write("clipboard skipped: remote echo");
                    return;
                }
                if (!w.SendClipboardText(bytes))
                {
                    Log.Write("clipboard send failed: " + w.Name);
                    HandleWriteFailure(w);
                    return;
                }
                Log.Write("clipboard text sent to " + w.Name + " bytes=" + bytes.Length);
                if (!automatic) Note("已发送 " + bytes.Length + " 字节文本到 " + LabelFor(t) + " " + DateTime.Now.ToString("HH:mm:ss"));
                return;
            }
            byte[] png = ReadClipboardPng(out blocked);
            if (blocked)
            {
                if (!automatic) Note("未发送：图片过大、带隐私标记或读取失败");
                return;
            }
            if (png == null || png.Length == 0)
            {
                Log.Write("clipboard skipped: no text or image");
                if (!automatic) Note("未发送：没有可同步的纯文本或图片");
                return;
            }
            if (!w.SupportsClipboardImage)
            {
                Log.Write("clipboard skipped: " + w.Name + " cannot receive images");
                if (!automatic) Note("未发送：" + LabelFor(t) + " 不支持图片剪贴板");
                return;
            }
            if (automatic && IsRecentRemoteImage())
            {
                Log.Write("clipboard skipped: remote image echo");
                return;
            }
            if (!w.SendClipboardImageAsync(png))
            {
                Log.Write("clipboard image send failed: " + w.Name);
                HandleWriteFailure(w);
                return;
            }
            Log.Write("clipboard image queued to " + w.Name + " bytes=" + png.Length);
            if (!automatic) Note("已发送图片 " + png.Length + " 字节到 " + LabelFor(t) + " " + DateTime.Now.ToString("HH:mm:ss"));
        }

        private static byte[] HashClipboard(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create()) return sha.ComputeHash(bytes);
        }

        private static bool SameHash(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private bool IsRecentRemoteClipboard(byte[] bytes)
        {
            byte[] expected = _remoteClipboardHash;
            if (expected == null) return false;
            double age = (Stopwatch.GetTimestamp() - _remoteClipboardTicks) / (double)Stopwatch.Frequency;
            if (age > ClipboardEchoSeconds) return false;
            return SameHash(expected, HashClipboard(bytes));
        }

        private bool IsRecentRemoteImage()
        {
            return _remoteImageSequence != 0 && Native.GetClipboardSequenceNumber() == _remoteImageSequence;
        }

        private void SendClipboardModeTo(Target t, bool enabled)
        {
            if (t == Target.Desktop) return;
            Wire w = GetClient(t);
            if (w == null || w.IsClosed || !w.SupportsReverseClipboard) return;
            if (!w.SendClipboardMode(enabled)) w.Close();
        }

        private void HandleRemoteClipboard(byte[] bytes, Wire wire)
        {
            if (_closing || !_clipboardSync) return;
            Target t = TargetForName(wire.Name);
            if ((int)t != _target || !wire.SupportsClipboardUp) return;
            Wire cur = GetClient(t);
            if (cur == null || !object.ReferenceEquals(cur, wire)) return;
            string text;
            try { text = Encoding.UTF8.GetString(bytes); }
            catch { return; }
            if (string.IsNullOrEmpty(text)) return;
            bool applied = false;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    Clipboard.SetText(text, TextDataFormat.UnicodeText);
                    applied = true;
                    break;
                }
                catch (ExternalException)
                {
                    Thread.Sleep(20);
                }
                catch (Exception ex)
                {
                    Log.Write("clipboard apply from " + wire.Name + " failed: " + ex.GetType().Name);
                    return;
                }
            }
            if (!applied)
            {
                Log.Write("clipboard apply from " + wire.Name + " failed: busy");
                return;
            }
            _remoteClipboardHash = HashClipboard(bytes);
            _remoteClipboardTicks = Stopwatch.GetTimestamp();
            _remoteImageSequence = 0;
            Log.Write("clipboard text applied from " + wire.Name + " bytes=" + bytes.Length);
        }

        private void HandleRemoteClipboardImage(byte[] png, Wire wire)
        {
            if (_closing || !_clipboardSync) return;
            Target t = TargetForName(wire.Name);
            if ((int)t != _target || !wire.SupportsClipboardImageUp) return;
            Wire cur = GetClient(t);
            if (cur == null || !object.ReferenceEquals(cur, wire)) return;
            if (png == null || png.Length == 0 || png.Length > Protocol.MaxImageBytes || !IsPng(png)) return;
            bool applied = false;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    using (MemoryStream ms = new MemoryStream(png))
                    using (Image image = Image.FromStream(ms))
                    {
                        Clipboard.SetImage(image);
                    }
                    applied = true;
                    break;
                }
                catch (ExternalException)
                {
                    Thread.Sleep(20);
                }
                catch (Exception ex)
                {
                    Log.Write("clipboard image apply from " + wire.Name + " failed: " + ex.GetType().Name);
                    return;
                }
            }
            if (!applied)
            {
                Log.Write("clipboard image apply from " + wire.Name + " failed: busy");
                return;
            }
            _remoteClipboardHash = null;
            _remoteImageSequence = Native.GetClipboardSequenceNumber();
            Log.Write("clipboard image applied from " + wire.Name + " bytes=" + png.Length);
        }

        private Wire GetClient(Target t)
        {
            string name = NameFor(t);
            lock (_clientsLock)
            {
                Wire w;
                if (_clients.TryGetValue(name, out w)) return w;
            }
            return null;
        }

        private void AcceptLoop()
        {
            while (!_closing)
            {
                TcpClient tcp;
                try
                {
                    tcp = _listener.AcceptTcpClient();
                }
                catch (Exception ex)
                {
                    if (_closing) break;
                    Log.Write("accept error " + ex.Message);
                    Thread.Sleep(200);
                    continue;
                }
                ThreadPool.QueueUserWorkItem(HandleClient, tcp);
            }
        }

        private void HandleClient(object state)
        {
            TcpClient tcp = (TcpClient)state;
            Wire wire = null;
            string name = null;
            try
            {
                tcp.NoDelay = true;
                tcp.SendTimeout = 300;
                NetworkStream ns = tcp.GetStream();
                BinaryReader br = new BinaryReader(ns);
                byte hello = br.ReadByte();
                if (hello != Protocol.Hello) throw new IOException("bad hello " + hello);
                name = br.ReadString().Trim().ToLowerInvariant();
                Target t = TargetForName(name);
                if (t == Target.Desktop) throw new IOException("unknown client name " + name);
                tcp.ReceiveTimeout = 5000;
                byte[] serverNonce = Auth.RandomNonce();
                Auth.WriteFrame(ns, Protocol.AuthChallenge, serverNonce);
                int authType = ns.ReadByte();
                if (authType != Protocol.AuthResponse) throw new IOException("authentication response expected");
                byte[] authResponse = Auth.ReadExact(ns, Auth.NonceSize * 2);
                byte[] clientNonce = new byte[Auth.NonceSize];
                byte[] clientProof = new byte[Auth.NonceSize];
                Buffer.BlockCopy(authResponse, 0, clientNonce, 0, Auth.NonceSize);
                Buffer.BlockCopy(authResponse, Auth.NonceSize, clientProof, 0, Auth.NonceSize);
                byte[] expectedClient = Auth.ClientProof(Protocol.AuthKey, name, serverNonce, clientNonce);
                if (!Auth.FixedEquals(expectedClient, clientProof))
                {
                    Log.Write("auth failed: client=" + name + " from " + tcp.Client.RemoteEndPoint);
                    throw new IOException("client authentication failed");
                }
                byte[] serverProof = Auth.ServerProof(Protocol.AuthKey, name, serverNonce, clientNonce);
                Auth.WriteFrame(ns, Protocol.AuthOk, serverProof);
                tcp.ReceiveTimeout = 0;
                wire = new Wire(tcp, name);
                Wire old = null;
                lock (_clientsLock)
                {
                    if (_clients.TryGetValue(name, out old)) { }
                    _clients[name] = wire;
                }
                if (old != null)
                {
                    try { old.Close(); } catch { }
                }
                Log.Write("client connected: " + name + " from " + tcp.Client.RemoteEndPoint);
                PostUpdateTray();
                if ((int)t == _target)
                {
                    wire.SendActivate();
                }
                wire.SendPing();
                byte[] incomingImage = null;
                int incomingTotal = 0;
                int incomingOffset = 0;
                while (!_closing)
                {
                    int b = ns.ReadByte();
                    if (b < 0) break;
                    if (b == Protocol.ClientInfo)
                    {
                        int version = ns.ReadByte();
                        int capabilities = ns.ReadByte();
                        if (version < 0 || capabilities < 0) break;
                        wire.OnClientInfo((byte)version, (byte)capabilities);
                        Log.Write("client info: " + wire.Name + " wire=v" + version + " caps=0x" + capabilities.ToString("X2"));
                        PostUpdateTray();
                        if ((int)TargetForName(wire.Name) == _target && _clipboardSync && wire.SupportsReverseClipboard)
                        {
                            if (!wire.SendClipboardMode(true)) wire.Close();
                        }
                    }
                    else if (b == Protocol.Pong)
                    {
                        wire.OnPong();
                    }
                    else if (b == Protocol.ClipboardUp)
                    {
                        int length = br.ReadInt32();
                        if (length <= 0 || length > Protocol.MaxClipboardBytes) throw new IOException("bad clipboard up length " + length);
                        byte[] bytes = br.ReadBytes(length);
                        if (bytes.Length != length) throw new IOException("truncated clipboard up");
                        Target src = TargetForName(wire.Name);
                        if (!_clipboardSync || (int)src != _target || !wire.SupportsClipboardUp)
                        {
                            Log.Write("clipboard upstream ignored: " + wire.Name);
                        }
                        else
                        {
                            try
                            {
                                if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action<byte[], Wire>(HandleRemoteClipboard), new object[] { bytes, wire });
                            }
                            catch { }
                        }
                    }
                    else if (b == Protocol.ImageChunkUp)
                    {
                        int total = br.ReadInt32();
                        int offset = br.ReadInt32();
                        int chunkLen = br.ReadInt32();
                        if (chunkLen <= 0 || chunkLen > Protocol.ImageChunkBytes) throw new IOException("bad image chunk length " + chunkLen);
                        byte[] chunk = br.ReadBytes(chunkLen);
                        if (chunk.Length != chunkLen) throw new IOException("truncated image chunk");
                        Target src = TargetForName(wire.Name);
                        if (!_clipboardSync || (int)src != _target || !wire.SupportsClipboardImageUp)
                        {
                            incomingImage = null;
                            continue;
                        }
                        if (total <= 0 || total > Protocol.MaxImageBytes || offset < 0 || chunkLen > total || offset > total - chunkLen)
                        {
                            Log.Write("image upstream invalid chunk from " + wire.Name);
                            incomingImage = null;
                            continue;
                        }
                        if (incomingImage == null || incomingTotal != total || incomingOffset != offset)
                        {
                            if (offset != 0)
                            {
                                Log.Write("image upstream chunk gap from " + wire.Name);
                                incomingImage = null;
                                continue;
                            }
                            incomingImage = new byte[total];
                            incomingTotal = total;
                            incomingOffset = 0;
                        }
                        Buffer.BlockCopy(chunk, 0, incomingImage, offset, chunkLen);
                        incomingOffset = offset + chunkLen;
                        if (incomingOffset == total)
                        {
                            byte[] complete = incomingImage;
                            incomingImage = null;
                            incomingOffset = 0;
                            try
                            {
                                if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action<byte[], Wire>(HandleRemoteClipboardImage), new object[] { complete, wire });
                            }
                            catch { }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_closing) Log.Write("client read end name=" + (name ?? "?") + " : " + ex.Message);
            }
            finally
            {
                try { if (tcp != null) tcp.Close(); } catch { }
                if (wire != null)
                {
                    lock (_clientsLock)
                    {
                        Wire cur;
                        if (_clients.TryGetValue(wire.Name, out cur) && object.ReferenceEquals(cur, wire)) _clients.Remove(wire.Name);
                    }
                    try
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            BeginInvoke(new Action<string, Wire>(OnClientLost), new object[] { wire.Name, wire });
                        }
                    }
                    catch { }
                }
            }
        }

        private void OnClientLost(string name, Wire wire)
        {
            if (_closing) return;
            Target t = TargetForName(name);
            Wire cur;
            lock (_clientsLock) { _clients.TryGetValue(name, out cur); }
            if (cur != null && !object.ReferenceEquals(cur, wire)) return;
            if ((int)t != _target)
            {
                Log.Write("client lost: " + name);
                Note(LabelFor(t) + " 断开");
                return;
            }
            foreach (int vk in _forwardedKeys.Keys) _staleKeys.Add(vk);
            _forwardedKeys.Clear();
            foreach (byte b in _forwardedButtons) _staleButtons.Add(b);
            _forwardedButtons.Clear();
            _target = 0;
            Log.Write("active client " + name + " lost; back to desktop");
            Note(LabelFor(t) + " 断开，已回台式机");
            ShowBalloon("HotKvm", LabelFor(t) + " 断开了，已回到台式机");
        }

        private bool CtrlDown
        {
            get { return _downKeys.Contains(Native.VK_LCONTROL) || _downKeys.Contains(Native.VK_RCONTROL) || _downKeys.Contains(Native.VK_CONTROL); }
        }

        private bool AltDown
        {
            get { return _downKeys.Contains(Native.VK_LMENU) || _downKeys.Contains(Native.VK_RMENU) || _downKeys.Contains(Native.VK_MENU); }
        }

        private IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    if (HandleKey(lParam)) return (IntPtr)1;
                }
                catch (Exception ex)
                {
                    Log.Write("key handler error " + ex);
                }
            }
            return Native.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        private bool HandleKey(IntPtr lParam)
        {
            Native.KBDLLHOOKSTRUCT k = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
            int vk = (int)k.vkCode;
            int scan = (int)k.scanCode;
            bool down = (k.flags & Native.LLKHF_UP) == 0;
            bool ext = (k.flags & Native.LLKHF_EXTENDED) != 0;
            // Software-injected input (DSH computer control, macros) belongs to the
            // desktop that generated it. It must not switch targets or leak across.
            if ((k.flags & Native.LLKHF_INJECTED) != 0) return false;
            // Windows marks right Shift as an extended key in the low-level hook.
            // Replaying it with KEYEVENTF_EXTENDEDKEY makes it stop acting as Shift
            // on the receiving side (e.g. Shift+/ becomes a bare slash).
            if (vk == 0xA1 || scan == 0x36) ext = false;
            if (down)
            {
                bool already = _downKeys.Contains(vk);
                if (!already) _downKeys.Add(vk);

                if (!already && vk >= 0x31 && vk <= 0x33 && CtrlDown && AltDown)
                {
                    Target newTarget = vk == 0x31 ? Target.Desktop : (vk == 0x32 ? Target.Laptop : Target.E5);
                    _swallowedDigits.Add(vk);
                    Log.Write("hotkey Ctrl+Alt+" + (vk - 0x30));
                    SwitchTarget(newTarget, true);
                    return true;
                }
                if (_swallowedDigits.Contains(vk)) return true;
                if (_staleKeys.Contains(vk)) return true;
                if (_localReleaseKeys.Contains(vk)) return false;
                if (_target != 0)
                {
                    KeyInfo ki;
                    ki.Scan = scan; ki.Vk = vk; ki.Extended = ext;
                    _forwardedKeys[vk] = ki;
                    Wire w = GetClient((Target)_target);
                    if (w == null || !w.SendKey(scan, vk, true, ext))
                    {
                        if (w != null) HandleWriteFailure(w);
                    }
                    return true;
                }
                return false;
            }
            else
            {
                _downKeys.Remove(vk);
                if (_swallowedDigits.Remove(vk)) return true;
                if (_staleKeys.Remove(vk)) return true;
                if (_localReleaseKeys.Remove(vk)) return false;
                if (_target != 0)
                {
                    KeyInfo ki;
                    if (_forwardedKeys.TryGetValue(vk, out ki))
                    {
                        _forwardedKeys.Remove(vk);
                        Wire w = GetClient((Target)_target);
                        if (w == null || !w.SendKey(ki.Scan, ki.Vk, false, ki.Extended))
                        {
                            if (w != null) HandleWriteFailure(w);
                        }
                    }
                    return true;
                }
                return false;
            }
        }

        private void HandleWriteFailure(Wire w)
        {
            Target t = TargetForName(w.Name);
            if ((int)t != _target) return;
            foreach (int vk in _forwardedKeys.Keys) _staleKeys.Add(vk);
            _forwardedKeys.Clear();
            foreach (byte b in _forwardedButtons) _staleButtons.Add(b);
            _forwardedButtons.Clear();
            _target = 0;
            Log.Write("write failed to " + w.Name + "; back to desktop");
            Note(LabelFor(t) + " 写入失败，已回台式机");
            ShowBalloon("HotKvm", LabelFor(t) + " 写入失败，已回到台式机");
        }

        private void ReleaseForwarded(Target old)
        {
            Wire oldWire = old == Target.Desktop ? null : GetClient(old);
            foreach (KeyValuePair<int, KeyInfo> kv in _forwardedKeys)
            {
                if (oldWire != null && !oldWire.IsClosed)
                {
                    oldWire.SendKey(kv.Value.Scan, kv.Value.Vk, false, kv.Value.Extended);
                }
                _staleKeys.Add(kv.Key);
            }
            _forwardedKeys.Clear();
            foreach (byte b in _forwardedButtons)
            {
                if (oldWire != null && !oldWire.IsClosed) oldWire.SendButton(b, false);
                _staleButtons.Add(b);
            }
            _forwardedButtons.Clear();
        }

        private void SwitchTarget(Target newTarget, bool fromHotkey)
        {
            Target old = (Target)_target;
            if (old == newTarget)
            {
                if (!fromHotkey && newTarget != Target.Desktop)
                {
                    Wire same = GetClient(newTarget);
                    if (same != null) same.SendActivate();
                }
                return;
            }
            if (newTarget != Target.Desktop)
            {
                Wire nw = GetClient(newTarget);
                if (nw == null || nw.IsClosed)
                {
                    Log.Write("switch refused: " + NameFor(newTarget) + " not connected");
                    Note(LabelFor(newTarget) + " 未连接");
                    ShowBalloon("HotKvm", LabelFor(newTarget) + " 还没连上");
                    return;
                }
                if (!nw.SendActivate())
                {
                    Log.Write("switch refused: activate failed for " + NameFor(newTarget));
                    Note(LabelFor(newTarget) + " 连接已断");
                    ShowBalloon("HotKvm", LabelFor(newTarget) + " 连接已断");
                    return;
                }
            }
            if (old != Target.Desktop)
            {
                ReleaseForwarded(old);
            }
            else
            {
                foreach (int k in _downKeys)
                {
                    if (!_swallowedDigits.Contains(k) && !_staleKeys.Contains(k)) _localReleaseKeys.Add(k);
                }
                foreach (byte b in _downButtons)
                {
                    if (!_staleButtons.Contains(b)) _localReleaseButtons.Add(b);
                }
            }
            _target = (int)newTarget;
            if (old != Target.Desktop) SendClipboardModeTo(old, false);
            if (newTarget != Target.Desktop) SendClipboardModeTo(newTarget, _clipboardSync);
            if (_clipboardSync && newTarget != Target.Desktop)
            {
                _clipboardTimer.Stop();
                _clipboardTimer.Start();
            }
            if (newTarget == Target.Desktop)
            {
                int w = Native.GetSystemMetrics(0);
                int h = Native.GetSystemMetrics(1);
                Native.SetCursorPos(w / 2, h / 2);
            }
            UpdateTray();
            Log.Write("switch " + old + " -> " + newTarget + (fromHotkey ? " (hotkey)" : " (tray)"));
        }

        private IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    Native.MSLLHOOKSTRUCT m = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                    // Injected clicks, wheels and moves stay on the source desktop.
                    if ((m.flags & Native.LLMHF_INJECTED) != 0) return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                    int msg = wParam.ToInt32();
                    if (msg == Native.WM_MOUSEMOVE)
                    {
                        return _target != 0 ? (IntPtr)1 : Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                    }

                    byte button = 0xFF;
                    bool down = false;
                    if (msg == Native.WM_LBUTTONDOWN || msg == Native.WM_LBUTTONUP) { button = Buttons.Left; down = msg == Native.WM_LBUTTONDOWN; }
                    else if (msg == Native.WM_RBUTTONDOWN || msg == Native.WM_RBUTTONUP) { button = Buttons.Right; down = msg == Native.WM_RBUTTONDOWN; }
                    else if (msg == Native.WM_MBUTTONDOWN || msg == Native.WM_MBUTTONUP) { button = Buttons.Middle; down = msg == Native.WM_MBUTTONDOWN; }
                    else if (msg == Native.WM_XBUTTONDOWN || msg == Native.WM_XBUTTONUP)
                    {
                        int which = (int)((m.mouseData >> 16) & 0xFFFF);
                        button = which == 1 ? Buttons.X1 : Buttons.X2;
                        down = msg == Native.WM_XBUTTONDOWN;
                    }
                    if (button != 0xFF)
                    {
                        return HandleButton(button, down) ? (IntPtr)1 : Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                    }

                    if (_target != 0)
                    {
                        Wire w = GetClient((Target)_target);
                        bool ok = true;
                        if (w == null) ok = false;
                        else if (msg == Native.WM_MOUSEWHEEL) ok = w.SendWheel((short)((m.mouseData >> 16) & 0xFFFF), false);
                        else if (msg == Native.WM_MOUSEHWHEEL) ok = w.SendWheel((short)((m.mouseData >> 16) & 0xFFFF), true);
                        if (!ok && w != null) HandleWriteFailure(w);
                        return (IntPtr)1;
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("mouse handler error " + ex.Message);
                }
            }
            return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private bool HandleButton(byte button, bool down)
        {
            if (down)
            {
                _downButtons.Add(button);
                if (_staleButtons.Contains(button)) return true;
                if (_localReleaseButtons.Contains(button)) return false;
                if (_target != 0)
                {
                    Wire w = GetClient((Target)_target);
                    if (w == null) return true;
                    if (w.SendButton(button, true)) _forwardedButtons.Add(button);
                    else HandleWriteFailure(w);
                    return true;
                }
                return false;
            }

            _downButtons.Remove(button);
            if (_staleButtons.Remove(button)) return true;
            if (_localReleaseButtons.Remove(button)) return false;
            if (_target != 0)
            {
                if (_forwardedButtons.Remove(button))
                {
                    Wire w = GetClient((Target)_target);
                    if (w == null || !w.SendButton(button, false))
                    {
                        if (w != null) HandleWriteFailure(w);
                    }
                }
                return true;
            }
            return false;
        }

        private void HandleRawInput(IntPtr hRawInput)
        {
            if (_target == 0) return;
            uint headerSize = (uint)(IntPtr.Size == 8 ? 24 : 16);
            uint size = 0;
            uint got = Native.GetRawInputData(hRawInput, Native.RID_INPUT, IntPtr.Zero, ref size, headerSize);
            if (got == uint.MaxValue || size == 0) return;
            if (_rawBuffer == IntPtr.Zero || size > _rawBufferSize)
            {
                if (_rawBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_rawBuffer);
                _rawBufferSize = size + 64;
                _rawBuffer = Marshal.AllocHGlobal((int)_rawBufferSize);
            }
            uint actual = Native.GetRawInputData(hRawInput, Native.RID_INPUT, _rawBuffer, ref size, headerSize);
            if (actual == uint.MaxValue || size < 44) return;
            uint type = (uint)Marshal.ReadInt32(_rawBuffer, 0);
            if (type != Native.RIM_TYPEMOUSE) return;
            // SendInput/WM_INPUT movement carries no device handle. Raw Input from
            // real hardware does; only those relative moves may cross to a target.
            if (Marshal.ReadIntPtr(_rawBuffer, 8) == IntPtr.Zero) return;
            // RAWINPUTHEADER is 24 bytes on x64. RAWMOUSE starts at +24:
            // +0 usFlags, +4 ulButtons, +8 ulRawButtons, +12 lLastX, +16 lLastY.
            int dx = Marshal.ReadInt32(_rawBuffer, 36);
            int dy = Marshal.ReadInt32(_rawBuffer, 40);
            if (dx == 0 && dy == 0) return;
            Wire w = GetClient((Target)_target);
            if (w == null || !w.SendMove(dx, dy))
            {
                if (w != null) HandleWriteFailure(w);
            }
        }
    }
}
