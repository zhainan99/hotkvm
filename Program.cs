using System;
using System.Net;
using System.Windows.Forms;

namespace HotKvm
{
    internal static class Program
    {
        private static bool LoadAuthKey()
        {
            try
            {
                Protocol.AuthKey = Auth.LoadKey();
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("auth key load failed: " + ex.Message + " path=" + Auth.KeyPath);
                MessageBox.Show("HotKvm 需要 32 字节认证密钥：" + Auth.KeyPath + "\n" + ex.Message, "HotKvm");
                return false;
            }
        }

        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            try
            {
                if (mode == "server")
                {
                    Log.Init("server");
                    if (args.Length > 1)
                    {
                        int port;
                        if (!int.TryParse(args[1], out port) || port < 1 || port > 65535)
                        {
                            Log.Write("invalid port: " + args[1]);
                            return;
                        }
                        Protocol.Port = port;
                    }
                    if (args.Length > 2)
                    {
                        IPAddress bind;
                        if (!IPAddress.TryParse(args[2], out bind))
                        {
                            Log.Write("invalid bind address: " + args[2]);
                            return;
                        }
                        Protocol.BindAddress = bind;
                    }
                    if (!LoadAuthKey()) return;
                    Application.Run(new ServerForm());
                }
                else if (mode == "client")
                {
                    string name = args.Length > 1 ? args[1].ToLowerInvariant() : "laptop";
                    string host = args.Length > 2 ? args[2] : "127.0.0.1";
                    if (args.Length > 3)
                    {
                        int port;
                        if (!int.TryParse(args[3], out port) || port < 1 || port > 65535)
                        {
                            Log.Init("client-" + name);
                            Log.Write("invalid port: " + args[3]);
                            return;
                        }
                        Protocol.Port = port;
                    }
                    Log.Init("client-" + name);
                    if (!LoadAuthKey()) return;
                    Application.Run(new ClientContext(name, host));
                }
                else if (mode == "selftest")
                {
                    // Injects a few harmless movements into this session for local verification.
                    Log.Init("selftest");
                    Log.Write("selftest begin");
                    Native.POINT before;
                    Native.GetCursorPos(out before);
                    Injector.MouseMove(25, 0);
                    System.Threading.Thread.Sleep(120);
                    Native.POINT after;
                    Native.GetCursorPos(out after);
                    Log.Write("selftest cursor " + before.X + "," + before.Y + " -> " + after.X + "," + after.Y);
                }
            }
            catch (Exception ex)
            {
                Log.Write("FATAL " + ex.ToString());
                MessageBox.Show("HotKvm 启动失败：" + ex.Message + "\n日志：" + (Log.PathName ?? ""), "HotKvm");
            }
        }
    }
}
