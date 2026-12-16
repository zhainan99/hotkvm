using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace HotKvm
{
    internal static class Auth
    {
        public const int NonceSize = 32;
        private const string Context = "HotKvm-Auth-v1";

        public static string KeyPath
        {
            get
            {
                string overridden = Environment.GetEnvironmentVariable("HOTKVM_KEY_FILE");
                if (!string.IsNullOrEmpty(overridden)) return overridden;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HotKvm", "secret.key");
            }
        }

        public static byte[] LoadKey()
        {
            byte[] key = File.ReadAllBytes(KeyPath);
            if (key.Length != NonceSize) throw new InvalidDataException("auth key must be exactly 32 bytes");
            return key;
        }

        public static byte[] RandomNonce()
        {
            byte[] nonce = new byte[NonceSize];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(nonce);
            return nonce;
        }

        private static byte[] Proof(byte[] key, string role, string name, byte[] serverNonce, byte[] clientNonce)
        {
            byte[] label = Encoding.ASCII.GetBytes(Context + "|" + role + "|" + name + "|");
            byte[] message = new byte[label.Length + NonceSize * 2];
            Buffer.BlockCopy(label, 0, message, 0, label.Length);
            Buffer.BlockCopy(serverNonce, 0, message, label.Length, NonceSize);
            Buffer.BlockCopy(clientNonce, 0, message, label.Length + NonceSize, NonceSize);
            using (HMACSHA256 hmac = new HMACSHA256(key)) return hmac.ComputeHash(message);
        }

        public static byte[] ClientProof(byte[] key, string name, byte[] serverNonce, byte[] clientNonce)
        {
            return Proof(key, "client", name, serverNonce, clientNonce);
        }

        public static byte[] ServerProof(byte[] key, string name, byte[] serverNonce, byte[] clientNonce)
        {
            return Proof(key, "server", name, serverNonce, clientNonce);
        }

        public static bool FixedEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        public static void WriteFrame(Stream stream, byte type, byte[] payload)
        {
            stream.WriteByte(type);
            if (payload != null && payload.Length > 0) stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }

        public static byte[] ReadExact(Stream stream, int count)
        {
            byte[] buffer = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int n = stream.Read(buffer, offset, count - offset);
                if (n <= 0) throw new EndOfStreamException("connection closed during authentication");
                offset += n;
            }
            return buffer;
        }
    }
}
