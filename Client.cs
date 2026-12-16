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
    internal sealed class ClientContext : ApplicationContext
    {
        private sealed class ClipboardWindow : Control
        {
            public Action Updated;

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg == Native.WM_CLIPBOARDUPDATE && Updated != null)
                {
                    try { Updated(); }
                    catch (Exception ex) { Log.Write("clipboard watcher error: " + ex.GetType().Name); }
                }
            }
        }

        private struct KeyState
        {
            public int Scan;
            public int Vk;
            public bool Extended;
        }

        private readonly string _name;
        private readonly string _host;
        private readonly NotifyIcon _tray;
        private readonly ContextMenuStrip _menu;
        private readonly Thread _thread;
        private readonly object _tcpLock = new object();
        private readonly object _sendLock = new object();
        private readonly object _imageSendLock = new object();
        private volatile bool _stop;
        private TcpClient _tcp;
        private NetworkStream _stream;
        private BinaryWriter _writer;
        private readonly Dictionary<int, KeyState> _heldKeys = new Dictionary<int, KeyState>();
        private readonly HashSet<byte> _heldButtons = new HashSet<byte>();
        private readonly ClipboardWindow _uiInvoker;
        private readonly System.Windows.Forms.Timer _clipboardOutTimer;
        private volatile bool _clipboardOutEnabled;
        private byte[] _serverClipboardHash;
        private long _serverClipboardTicks;
        private uint _serverImageSequence;
        private int _imageSendGeneration;
        private const int ClipboardDebounceMs = 150;
        private const double ClipboardEchoSeconds = 2.0;
        private static readonly string[] ClipboardExclusionFormats = new string[]
        {
            "ExcludeClipboardContentFromMonitorProcessing",
            "CanIncludeInClipboardHistory",
            "CanUploadToCloudClipboard",
            "Clipboard Viewer Ignore"
        };
        private bool _shownConnected;

        public ClientContext(string name, string host)
        {
            _name = name;
            _host = host;
            _uiInvoker = new ClipboardWindow();
            _uiInvoker.Updated = OnLocalClipboardChanged;
            _uiInvoker.CreateControl();
            if (!Native.AddClipboardFormatListener(_uiInvoker.Handle)) Log.Write("clipboard watcher registration failed");
            _clipboardOutTimer = new System.Windows.Forms.Timer();
            _clipboardOutTimer.Interval = ClipboardDebounceMs;
            _clipboardOutTimer.Tick += delegate { ClipboardOutTick(); };
            _menu = new ContextMenuStrip();
            ToolStripMenuItem status = new ToolStripMenuItem("HotKvm v" + Protocol.AppVersion + " · " + name + " · 连接 " + host + ":" + Protocol.Port);
            status.Enabled = false;
            _menu.Items.Add(status);
            ToolStripMenuItem exit = new ToolStripMenuItem("退出");
            exit.Click += delegate { ExitApp(); };
            _menu.Items.Add(exit);
            _tray = new NotifyIcon();
            _tray.Icon = SystemIcons.Application;
            _tray.Text = "HotKvm v" + Protocol.AppVersion + " · " + name + " · 重连中";
            _tray.ContextMenuStrip = _menu;
            _tray.Visible = true;
            _thread = new Thread(RunLoop);
            _thread.IsBackground = true;
            _thread.Name = "HotKvmClient";
            _thread.Start();
        }

        private void SetTrayText(string text)
        {
            try
            {
                if (text.Length > 63) text = text.Substring(0, 63);
                _tray.Text = text;
            }
            catch { }
        }

        private void ExitApp()
        {
            _stop = true;
            lock (_tcpLock)
            {
                try { if (_tcp != null) _tcp.Close(); } catch { }
            }
            try { _tray.Visible = false; _tray.Dispose(); } catch { }
            try { Native.RemoveClipboardFormatListener(_uiInvoker.Handle); } catch { }
            try { _clipboardOutTimer.Stop(); _clipboardOutTimer.Dispose(); } catch { }
            try { _uiInvoker.Dispose(); } catch { }
            ExitThread();
        }

        private void ResetHeld()
        {
            foreach (byte b in new List<byte>(_heldButtons))
            {
                Injector.MouseButton(b, false);
            }
            _heldButtons.Clear();
            foreach (KeyValuePair<int, KeyState> kv in new List<KeyValuePair<int, KeyState>>(_heldKeys))
            {
                Injector.Key(kv.Value.Scan, kv.Value.Vk, false, kv.Value.Extended);
            }
            _heldKeys.Clear();
        }

        private void ApplyClipboardText(string text)
        {
            try
            {
                _uiInvoker.Invoke(new Action<string>(SetClipboardText), new object[] { text });
            }
            catch (Exception ex)
            {
                Log.Write("clipboard dispatch failed: " + ex.GetType().Name);
            }
        }

        private void SetClipboardText(string text)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    Clipboard.SetText(text, TextDataFormat.UnicodeText);
                    _serverClipboardHash = HashClipboard(utf8);
                    _serverClipboardTicks = Stopwatch.GetTimestamp();
                    _serverImageSequence = 0;
                    Log.Write("clipboard text applied bytes=" + utf8.Length);
                    return;
                }
                catch (Exception ex)
                {
                    if (attempt == 4)
                    {
                        Log.Write("clipboard set failed: " + ex.GetType().Name);
                        return;
                    }
                    Thread.Sleep(30);
                }
            }
        }

        private void ApplyClipboardImage(byte[] png)
        {
            try
            {
                _uiInvoker.Invoke(new Action<byte[]>(SetClipboardImage), new object[] { png });
            }
            catch (Exception ex)
            {
                Log.Write("clipboard image dispatch failed: " + ex.GetType().Name);
            }
        }

        private void SetClipboardImage(byte[] png)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    using (MemoryStream ms = new MemoryStream(png))
                    using (Image image = Image.FromStream(ms))
                    {
                        Clipboard.SetImage(image);
                    }
                    _serverClipboardHash = null;
                    _serverImageSequence = Native.GetClipboardSequenceNumber();
                    Log.Write("clipboard image applied bytes=" + png.Length);
                    return;
                }
                catch (Exception ex)
                {
                    if (attempt == 4)
                    {
                        Log.Write("clipboard image set failed: " + ex.GetType().Name);
                        return;
                    }
                    Thread.Sleep(30);
                }
            }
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

        private void SetClipboardOutEnabled(bool enabled)
        {
            _clipboardOutEnabled = enabled;
            if (!enabled)
            {
                _clipboardOutTimer.Stop();
                _serverClipboardHash = null;
                _serverImageSequence = 0;
                Interlocked.Increment(ref _imageSendGeneration);
            }
        }

        private void DisableClipboardOut()
        {
            SetClipboardOutEnabled(false);
        }

        private void ApplyClipboardMode(bool enabled)
        {
            try
            {
                _uiInvoker.Invoke(new Action<bool>(SetClipboardOutEnabled), new object[] { enabled });
            }
            catch (Exception ex)
            {
                Log.Write("clipboard mode dispatch failed: " + ex.GetType().Name);
            }
        }

        private void OnLocalClipboardChanged()
        {
            if (!_clipboardOutEnabled) return;
            _clipboardOutTimer.Stop();
            _clipboardOutTimer.Start();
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

        private byte[] ReadLocalClipboardUtf8(out bool blocked)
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
                        Log.Write("clipboard upstream skipped: source marked private");
                        blocked = true;
                        return null;
                    }
                    string text = Clipboard.GetText(TextDataFormat.UnicodeText);
                    if (string.IsNullOrEmpty(text)) return null;
                    if (text.Length > Protocol.MaxClipboardBytes)
                    {
                        Log.Write("clipboard upstream skipped: too large chars=" + text.Length);
                        blocked = true;
                        return null;
                    }
                    byte[] bytes = Encoding.UTF8.GetBytes(text);
                    if (bytes.Length > Protocol.MaxClipboardBytes)
                    {
                        Log.Write("clipboard upstream skipped: too large bytes=" + bytes.Length);
                        blocked = true;
                        return null;
                    }
                    return bytes;
                }
                catch (ExternalException)
                {
                    Thread.Sleep(20);
                }
                catch (Exception ex)
                {
                    Log.Write("clipboard upstream read failed: " + ex.GetType().Name);
                    blocked = true;
                    return null;
                }
            }
            Log.Write("clipboard upstream read failed: busy");
            blocked = true;
            return null;
        }

        private byte[] ReadLocalClipboardPng(out bool blocked)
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
                        Log.Write("clipboard upstream skipped: source marked private");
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
                                Log.Write("clipboard upstream skipped: image too large bytes=" + png.Length);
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
                    Log.Write("clipboard upstream image read failed: " + ex.GetType().Name);
                    blocked = true;
                    return null;
                }
            }
            Log.Write("clipboard upstream image read failed: busy");
            blocked = true;
            return null;
        }

        private void ClipboardOutTick()
        {
            _clipboardOutTimer.Stop();
            if (!_clipboardOutEnabled) return;
            bool blocked;
            byte[] bytes = ReadLocalClipboardUtf8(out blocked);
            if (blocked) return;
            if (bytes != null && bytes.Length > 0)
            {
                byte[] expected = _serverClipboardHash;
                if (expected != null)
                {
                    double age = (Stopwatch.GetTimestamp() - _serverClipboardTicks) / (double)Stopwatch.Frequency;
                    if (age <= ClipboardEchoSeconds && SameHash(expected, HashClipboard(bytes)))
                    {
                        Log.Write("clipboard upstream skipped: server echo");
                        return;
                    }
                }
                _serverClipboardHash = null;
                SendClipboardUp(bytes);
                return;
            }
            byte[] png = ReadLocalClipboardPng(out blocked);
            if (blocked || png == null || png.Length == 0) return;
            if (_serverImageSequence != 0 && Native.GetClipboardSequenceNumber() == _serverImageSequence)
            {
                Log.Write("clipboard upstream skipped: server image echo");
                return;
            }
            _serverImageSequence = 0;
            SendClipboardImageUp(png);
        }

        private void SendClipboardUp(byte[] utf8)
        {
            if (utf8 == null || utf8.Length == 0 || utf8.Length > Protocol.MaxClipboardBytes) return;
            lock (_sendLock)
            {
                if (_stop || !_clipboardOutEnabled || _writer == null || _stream == null) return;
                try
                {
                    _writer.Write((byte)Protocol.ClipboardUp);
                    _writer.Write(utf8.Length);
                    _writer.Write(utf8);
                    _writer.Flush();
                    Log.Write("clipboard text sent upstream bytes=" + utf8.Length);
                }
                catch (Exception ex)
                {
                    Log.Write("clipboard upstream send failed: " + ex.GetType().Name);
                    try { _stream.Close(); } catch { }
                }
            }
        }

        private void SendClipboardImageUp(byte[] png)
        {
            if (png == null || png.Length == 0 || png.Length > Protocol.MaxImageBytes) return;
            if (!_clipboardOutEnabled) return;
            int generation = Interlocked.Increment(ref _imageSendGeneration);
            ThreadPool.QueueUserWorkItem(delegate
            {
                lock (_imageSendLock)
                {
                    for (int offset = 0; offset < png.Length; )
                    {
                        if (_stop || !_clipboardOutEnabled || Interlocked.CompareExchange(ref _imageSendGeneration, 0, 0) != generation) return;
                        int count = Math.Min(Protocol.ImageChunkBytes, png.Length - offset);
                        lock (_sendLock)
                        {
                            if (_writer == null || _stream == null) return;
                            try
                            {
                                _writer.Write((byte)Protocol.ImageChunkUp);
                                _writer.Write(png.Length);
                                _writer.Write(offset);
                                _writer.Write(count);
                                _writer.Write(png, offset, count);
                                _writer.Flush();
                            }
                            catch (Exception ex)
                            {
                                Log.Write("clipboard image upstream failed: " + ex.GetType().Name);
                                try { _stream.Close(); } catch { }
                                return;
                            }
                        }
                        offset += count;
                    }
                    Log.Write("clipboard image sent upstream bytes=" + png.Length);
                }
            });
        }

        private void RunLoop()
        {
            while (!_stop)
            {
                TcpClient tcp = null;
                try
                {
                    tcp = new TcpClient();
                    IAsyncResult ar = tcp.BeginConnect(_host, Protocol.Port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(3000))
                    {
                        throw new IOException("connect timeout");
                    }
                    tcp.EndConnect(ar);
                    tcp.NoDelay = true;
                    tcp.SendTimeout = 1000;
                    lock (_tcpLock) { _tcp = tcp; }
                    NetworkStream ns = tcp.GetStream();
                    BinaryReader br = new BinaryReader(ns);
                    BinaryWriter bw = new BinaryWriter(ns);
                    tcp.ReceiveTimeout = 5000;
                    bw.Write((byte)Protocol.Hello);
                    bw.Write(_name);
                    bw.Flush();
                    int challengeType = ns.ReadByte();
                    if (challengeType != Protocol.AuthChallenge) throw new IOException("authentication challenge expected");
                    byte[] serverNonce = Auth.ReadExact(ns, Auth.NonceSize);
                    byte[] clientNonce = Auth.RandomNonce();
                    byte[] clientProof = Auth.ClientProof(Protocol.AuthKey, _name, serverNonce, clientNonce);
                    byte[] authPayload = new byte[Auth.NonceSize * 2];
                    Buffer.BlockCopy(clientNonce, 0, authPayload, 0, Auth.NonceSize);
                    Buffer.BlockCopy(clientProof, 0, authPayload, Auth.NonceSize, Auth.NonceSize);
                    Auth.WriteFrame(ns, Protocol.AuthResponse, authPayload);
                    int authOk = ns.ReadByte();
                    if (authOk != Protocol.AuthOk) throw new IOException("authentication rejected");
                    byte[] serverProof = Auth.ReadExact(ns, Auth.NonceSize);
                    byte[] expectedServer = Auth.ServerProof(Protocol.AuthKey, _name, serverNonce, clientNonce);
                    if (!Auth.FixedEquals(expectedServer, serverProof)) throw new IOException("server authentication failed");
                    tcp.ReceiveTimeout = 0;
                    lock (_sendLock) { _stream = ns; _writer = bw; }
                    bw.Write((byte)Protocol.ClientInfo);
                    bw.Write(Protocol.WireVersion);
                    bw.Write((byte)(Protocol.CapClipboardText | Protocol.CapClipboardUp | Protocol.CapClipboardImage | Protocol.CapClipboardImageUp));
                    bw.Flush();
                    Log.Write("HotKvm v" + Protocol.AppVersion + " connected to " + _host + ":" + Protocol.Port + " as " + _name);
                    _shownConnected = false;
                    SetTrayText("HotKvm v" + Protocol.AppVersion + " · " + _name + " · 已连接");
                    byte[] incomingImage = null;
                    int incomingTotal = 0;
                    int incomingOffset = 0;
                    while (!_stop)
                    {
                        int type = ns.ReadByte();
                        if (type < 0) break;
                        if (type == Protocol.Move)
                        {
                            int dx = br.ReadInt32();
                            int dy = br.ReadInt32();
                            Injector.MouseMove(dx, dy);
                        }
                        else if (type == Protocol.Button)
                        {
                            byte button = br.ReadByte();
                            bool down = br.ReadByte() != 0;
                            if (down)
                            {
                                _heldButtons.Add(button);
                                if (!_shownConnected)
                                {
                                    _shownConnected = true;
                                    Log.Write("first button received; injection active");
                                }
                            }
                            else _heldButtons.Remove(button);
                            Injector.MouseButton(button, down);
                        }
                        else if (type == Protocol.Wheel)
                        {
                            int delta = br.ReadInt32();
                            bool horizontal = br.ReadByte() != 0;
                            Injector.Wheel(delta, horizontal);
                        }
                        else if (type == Protocol.Key)
                        {
                            int scan = br.ReadInt32();
                            int vk = br.ReadInt32();
                            bool down = br.ReadByte() != 0;
                            bool ext = br.ReadByte() != 0;
                            if (down)
                            {
                                KeyState ks;
                                ks.Scan = scan; ks.Vk = vk; ks.Extended = ext;
                                _heldKeys[vk] = ks;
                                if (!_shownConnected)
                                {
                                    _shownConnected = true;
                                    Log.Write("first key received; injection active");
                                }
                            }
                            else
                            {
                                KeyState old;
                                if (_heldKeys.TryGetValue(vk, out old))
                                {
                                    scan = old.Scan; ext = old.Extended;
                                    _heldKeys.Remove(vk);
                                }
                            }
                            Injector.Key(scan, vk, down, ext);
                        }
                        else if (type == Protocol.Activate)
                        {
                            ResetHeld();
                            int w = Native.GetSystemMetrics(0);
                            int h = Native.GetSystemMetrics(1);
                            bool ok = Native.SetCursorPos(w / 2, h / 2);
                            Log.Write("activated; cursor centered " + (w / 2) + "," + (h / 2) + " ok=" + ok);
                        }
                        else if (type == Protocol.ClipboardText)
                        {
                            int length = br.ReadInt32();
                            if (length <= 0 || length > Protocol.MaxClipboardBytes) throw new IOException("bad clipboard length " + length);
                            byte[] bytes = br.ReadBytes(length);
                            if (bytes.Length != length) throw new IOException("truncated clipboard frame");
                            ApplyClipboardText(Encoding.UTF8.GetString(bytes));
                        }
                        else if (type == Protocol.ImageChunkDown)
                        {
                            int total = br.ReadInt32();
                            int offset = br.ReadInt32();
                            int count = br.ReadInt32();
                            if (count <= 0 || count > Protocol.ImageChunkBytes) throw new IOException("bad image chunk length " + count);
                            byte[] chunk = br.ReadBytes(count);
                            if (chunk.Length != count) throw new IOException("truncated image chunk");
                            if (total <= 0 || total > Protocol.MaxImageBytes || offset < 0 || count > total || offset > total - count)
                            {
                                incomingImage = null;
                                continue;
                            }
                            if (incomingImage == null || incomingTotal != total || incomingOffset != offset)
                            {
                                if (offset != 0)
                                {
                                    incomingImage = null;
                                    continue;
                                }
                                incomingImage = new byte[total];
                                incomingTotal = total;
                                incomingOffset = 0;
                            }
                            Buffer.BlockCopy(chunk, 0, incomingImage, offset, count);
                            incomingOffset = offset + count;
                            if (incomingOffset == total)
                            {
                                byte[] png = incomingImage;
                                incomingImage = null;
                                incomingOffset = 0;
                                if (png.Length < 8 || png[0] != 0x89 || png[1] != 0x50 || png[2] != 0x4E || png[3] != 0x47) throw new IOException("invalid png from server");
                                ApplyClipboardImage(png);
                            }
                        }
                        else if (type == Protocol.Ping)
                        {
                            lock (_sendLock)
                            {
                                bw.Write((byte)Protocol.Pong);
                                bw.Flush();
                            }
                        }
                        else if (type == Protocol.ClipboardMode)
                        {
                            bool enabled = br.ReadByte() != 0;
                            ApplyClipboardMode(enabled);
                            if (!enabled)
                            {
                                incomingImage = null;
                                incomingOffset = 0;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (!_stop) Log.Write("connection error: " + ex.Message);
                }
                finally
                {
                    _clipboardOutEnabled = false;
                    try
                    {
                        if (_uiInvoker.IsHandleCreated)
                            _uiInvoker.BeginInvoke(new Action(DisableClipboardOut));
                    }
                    catch { }
                    ResetHeld();
                    lock (_sendLock) { _writer = null; _stream = null; }
                    lock (_tcpLock)
                    {
                        if (object.ReferenceEquals(_tcp, tcp)) _tcp = null;
                    }
                    try { if (tcp != null) tcp.Close(); } catch { }
                    if (!_stop)
                    {
                        SetTrayText("HotKvm v" + Protocol.AppVersion + " · " + _name + " · 重连中");
                        Thread.Sleep(1000);
                    }
                }
            }
        }
    }
}
