using System;
using System.IO;
using System.Text;

namespace HotKvm
{
    internal static class Log
    {
        private static readonly object LockObj = new object();
        private static string _path;

        public static void Init(string role)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HotKvm", "logs");
            Directory.CreateDirectory(dir);
            _path = Path.Combine(dir, role + ".log");
            try
            {
                if (File.Exists(_path) && new FileInfo(_path).Length > 2 * 1024 * 1024)
                {
                    string old = _path + ".1";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(_path, old);
                }
            }
            catch { }
        }

        public static string PathName { get { return _path; } }

        public static void Write(string message)
        {
            if (_path == null) return;
            lock (LockObj)
            {
                try
                {
                    File.AppendAllText(_path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + "\r\n", Encoding.UTF8);
                }
                catch { }
            }
        }
    }
}
