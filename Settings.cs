using System;
using System.IO;
using System.Text;

namespace HotKvm
{
    internal static class Settings
    {
        public static string FilePath
        {
            get
            {
                string overridden = Environment.GetEnvironmentVariable("HOTKVM_SETTINGS_FILE");
                if (!string.IsNullOrEmpty(overridden)) return overridden;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HotKvm", "settings.ini");
            }
        }

        public static bool LoadClipboardSync()
        {
            try
            {
                if (!File.Exists(FilePath)) return false;
                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int split = line.IndexOf('=');
                    if (split <= 0) continue;
                    string key = line.Substring(0, split).Trim();
                    string value = line.Substring(split + 1).Trim();
                    if (string.Equals(key, "clipboard_sync", StringComparison.OrdinalIgnoreCase))
                        return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex)
            {
                Log.Write("settings read failed: " + ex.GetType().Name);
            }
            return false;
        }

        public static void SaveClipboardSync(bool enabled)
        {
            try
            {
                string path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp = path + ".tmp";
                File.WriteAllText(temp, "# HotKvm personal settings\nclipboard_sync=" + (enabled ? "1" : "0") + "\n", new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
            }
            catch (Exception ex)
            {
                Log.Write("settings write failed: " + ex.GetType().Name);
            }
        }
    }
}
