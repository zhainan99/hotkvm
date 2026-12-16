using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

internal static class Probe
{
    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    private static void Key(byte vk, bool up, bool ext = false)
    {
        byte scan = (byte)(MapVirtualKey(vk, 0) & 0xFF);
        uint flags = up ? 2u : 0u;
        if (ext) flags |= 1u;
        keybd_event(vk, scan, flags, UIntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT p);

    private struct POINT { public int X; public int Y; }

    private static string Dir
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HotKvm"); }
    }

    private static void Log(string s)
    {
        Directory.CreateDirectory(Path.Combine(Dir, "logs"));
        File.AppendAllText(Path.Combine(Dir, "logs", "probe.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + s + "\r\n");
    }

    private static int Main(string[] args)
    {
        try
        {
            string file = Path.Combine(Dir, "probe.txt");
            string cmd = File.Exists(file) ? File.ReadAllText(file).Trim() : "";
            string[] p = cmd.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0) { Log("empty probe command"); return 1; }
            if (p[0] == "type")
            {
                string text = cmd.Substring(cmd.IndexOf(' ') + 1);
                foreach (char c in text)
                {
                    byte vk;
                    if (c >= 'a' && c <= 'z') vk = (byte)(0x41 + (c - 'a'));
                    else if (c >= 'A' && c <= 'Z') vk = (byte)c;
                    else if (c >= '0' && c <= '9') vk = (byte)c;
                    else if (c == ' ') vk = 0x20;
                    else continue;
                    Key(vk, false);
                    Thread.Sleep(18);
                    Key(vk, true);
                    Thread.Sleep(28);
                }
                Log("type " + text.Length);
            }
            else if (p[0] == "key")
            {
                byte vk = Convert.ToByte(p[1], 16);
                bool up = p[2] == "up";
                bool ext = p.Length > 3 && p[3] == "ext";
                Key(vk, up, ext);
                Log("key " + p[1] + " " + p[2] + (ext ? " ext" : ""));
            }
            else if (p[0] == "hotkey")
            {
                int n = int.Parse(p[1]);
                byte digit = (byte)("1234".Substring(n - 1, 1)[0]);
                Key(0xA2, false); // left control
                Key(0xA4, false); // left alt
                Thread.Sleep(90);
                Key(digit, false);
                Thread.Sleep(70);
                Key(digit, true);
                Key(0xA4, true);
                Key(0xA2, true);
                Log("hotkey " + n);
            }
            else if (p[0] == "move")
            {
                int dx = int.Parse(p[1]);
                int dy = int.Parse(p[2]);
                int steps = p.Length > 3 ? int.Parse(p[3]) : 1;
                int delay = p.Length > 4 ? int.Parse(p[4]) : 10;
                for (int i = 0; i < steps; i++)
                {
                    mouse_event(0x0001, dx, dy, 0, UIntPtr.Zero);
                    Thread.Sleep(delay);
                }
                Log("move " + dx + "," + dy + " x" + steps);
            }
            else if (p[0] == "click")
            {
                bool down = p[1] == "down";
                uint flag = down ? 0x0002u : 0x0004u;
                mouse_event(flag, 0, 0, 0, UIntPtr.Zero);
                Log("click " + p[1]);
            }
            else if (p[0] == "wheel")
            {
                mouse_event(0x0800, 0, 0, unchecked((uint)int.Parse(p[1])), UIntPtr.Zero);
                Log("wheel " + p[1]);
            }
            else if (p[0] == "pos")
            {
                POINT pt;
                GetCursorPos(out pt);
                Log("pos " + pt.X + "," + pt.Y);
            }
            else if (p[0] == "sleep")
            {
                Thread.Sleep(int.Parse(p[1]));
            }
            else { Log("unknown " + cmd); return 1; }
            return 0;
        }
        catch (Exception ex)
        {
            Log("ERROR " + ex.Message);
            return 2;
        }
    }
}
