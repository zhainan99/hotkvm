using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace HotKvm
{
    internal static class Protocol
    {
        public static int Port = 24810;
        public static IPAddress BindAddress = IPAddress.Any;
        public const string AppVersion = "0.5";
        public const byte WireVersion = 5;
        public static byte[] AuthKey;
        public const byte Hello = 1;      // client -> server: byte type, BinaryWriter string name
        public const byte Move = 2;       // i32 dx, i32 dy
        public const byte Button = 3;     // u8 button, u8 down
        public const byte Wheel = 4;      // i32 delta, u8 horizontal
        public const byte Key = 5;        // i32 scan, i32 vk, u8 down, u8 extended
        public const byte Activate = 6;   // no payload
        public const byte Ping = 7;       // server -> client keep-alive, no payload
        public const byte ClientInfo = 8; // client -> server: u8 wire version, u8 capability flags
        public const byte Pong = 9;       // client -> server keep-alive reply, no payload
        public const byte ClipboardText = 10; // server -> client: i32 utf8 length, utf8 bytes
        public const byte ClipboardMode = 11; // server -> client: u8 enabled (only active target, capable clients)
        public const byte ClipboardUp = 12;   // client -> server: i32 utf8 length, utf8 bytes
        public const byte ImageChunkDown = 13; // server -> client: i32 total, i32 offset, i32 len, png bytes
        public const byte ImageChunkUp = 14;   // client -> server: i32 total, i32 offset, i32 len, png bytes
        public const byte AuthChallenge = 15;  // server -> client: 32-byte nonce
        public const byte AuthResponse = 16;   // client -> server: 32-byte client nonce + 32-byte HMAC
        public const byte AuthOk = 17;         // server -> client: 32-byte server HMAC
        public const byte CapClipboardText = 0x01;
        public const byte CapClipboardUp = 0x02;
        public const byte CapClipboardImage = 0x04;
        public const byte CapClipboardImageUp = 0x08;
        public const int MaxClipboardBytes = 256 * 1024;
        public const int MaxImageBytes = 8 * 1024 * 1024;
        public const int ImageChunkBytes = 32 * 1024;
    }

    internal static class Buttons
    {
        public const byte Left = 0;
        public const byte Right = 1;
        public const byte Middle = 2;
        public const byte X1 = 3;
        public const byte X2 = 4;
    }

    internal sealed class Wire : IDisposable
    {
        private readonly TcpClient _tcp;
        private readonly NetworkStream _stream;
        private readonly BinaryWriter _writer;
        private readonly object _lock = new object();
        private readonly object _imageLock = new object();
        private int _closed;
        private int _imageGeneration;
        private int _version;
        private int _capabilities;
        private int _supportsHeartbeat;
        private long _lastPongTicks;

        public readonly string Name;

        public Wire(TcpClient tcp, string name)
        {
            _tcp = tcp;
            _tcp.NoDelay = true;
            _stream = tcp.GetStream();
            _writer = new BinaryWriter(_stream);
            Name = name;
        }

        public bool IsClosed { get { return Interlocked.CompareExchange(ref _closed, 0, 0) != 0; } }
        public int Version { get { return Interlocked.CompareExchange(ref _version, 0, 0); } }
        public bool SupportsHeartbeat { get { return Interlocked.CompareExchange(ref _supportsHeartbeat, 0, 0) != 0; } }
        public bool SupportsClipboardText { get { return (Interlocked.CompareExchange(ref _capabilities, 0, 0) & Protocol.CapClipboardText) != 0; } }
        public bool SupportsClipboardUp { get { return (Interlocked.CompareExchange(ref _capabilities, 0, 0) & Protocol.CapClipboardUp) != 0; } }
        public bool SupportsClipboardImage { get { return (Interlocked.CompareExchange(ref _capabilities, 0, 0) & Protocol.CapClipboardImage) != 0; } }
        public bool SupportsClipboardImageUp { get { return (Interlocked.CompareExchange(ref _capabilities, 0, 0) & Protocol.CapClipboardImageUp) != 0; } }
        public bool SupportsReverseClipboard { get { return (Interlocked.CompareExchange(ref _capabilities, 0, 0) & (Protocol.CapClipboardUp | Protocol.CapClipboardImageUp)) != 0; } }
        public long LastPongTicks { get { return Interlocked.Read(ref _lastPongTicks); } }

        public void OnClientInfo(byte version, byte capabilities)
        {
            Interlocked.Exchange(ref _version, version);
            Interlocked.Exchange(ref _capabilities, capabilities);
            Interlocked.Exchange(ref _lastPongTicks, Stopwatch.GetTimestamp());
            Interlocked.Exchange(ref _supportsHeartbeat, 1);
        }

        public void OnPong()
        {
            if (SupportsHeartbeat) Interlocked.Exchange(ref _lastPongTicks, Stopwatch.GetTimestamp());
        }

        private bool Send(byte type, Action<BinaryWriter> body)
        {
            if (IsClosed) return false;
            lock (_lock)
            {
                if (IsClosed) return false;
                try
                {
                    _writer.Write(type);
                    if (body != null) body(_writer);
                    _writer.Flush();
                    return true;
                }
                catch
                {
                    Close();
                    return false;
                }
            }
        }

        public bool SendMove(int dx, int dy)
        {
            return Send(Protocol.Move, delegate(BinaryWriter w) { w.Write(dx); w.Write(dy); });
        }

        public bool SendButton(byte button, bool down)
        {
            return Send(Protocol.Button, delegate(BinaryWriter w) { w.Write(button); w.Write((byte)(down ? 1 : 0)); });
        }

        public bool SendWheel(int delta, bool horizontal)
        {
            return Send(Protocol.Wheel, delegate(BinaryWriter w) { w.Write(delta); w.Write((byte)(horizontal ? 1 : 0)); });
        }

        public bool SendKey(int scan, int vk, bool down, bool extended)
        {
            return Send(Protocol.Key, delegate(BinaryWriter w)
            {
                w.Write(scan);
                w.Write(vk);
                w.Write((byte)(down ? 1 : 0));
                w.Write((byte)(extended ? 1 : 0));
            });
        }

        public bool SendActivate()
        {
            return Send(Protocol.Activate, null);
        }

        public bool SendPing()
        {
            return Send(Protocol.Ping, null);
        }

        public bool SendClipboardText(byte[] utf8)
        {
            if (utf8 == null || utf8.Length == 0 || utf8.Length > Protocol.MaxClipboardBytes) return false;
            return Send(Protocol.ClipboardText, delegate(BinaryWriter w)
            {
                w.Write(utf8.Length);
                w.Write(utf8);
            });
        }

        public bool SendClipboardMode(bool enabled)
        {
            return Send(Protocol.ClipboardMode, delegate(BinaryWriter w) { w.Write((byte)(enabled ? 1 : 0)); });
        }

        private bool SendImageChunk(int total, int offset, byte[] png, int count)
        {
            return Send(Protocol.ImageChunkDown, delegate(BinaryWriter w)
            {
                w.Write(total);
                w.Write(offset);
                w.Write(count);
                w.Write(png, offset, count);
            });
        }

        public bool SendClipboardImageAsync(byte[] png)
        {
            if (png == null || png.Length == 0 || png.Length > Protocol.MaxImageBytes || IsClosed) return false;
            int generation = Interlocked.Increment(ref _imageGeneration);
            ThreadPool.QueueUserWorkItem(delegate
            {
                lock (_imageLock)
                {
                    for (int offset = 0; offset < png.Length; )
                    {
                        if (IsClosed || Interlocked.CompareExchange(ref _imageGeneration, 0, 0) != generation) return;
                        int count = Math.Min(Protocol.ImageChunkBytes, png.Length - offset);
                        if (!SendImageChunk(png.Length, offset, png, count)) return;
                        offset += count;
                    }
                }
            });
            return true;
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
            {
                try { _tcp.Close(); } catch { }
            }
        }

        public void Dispose()
        {
            Close();
        }
    }
}
