using NINA.Core.Utility;
using System;
using System.Security.Cryptography;
using System.Text;

namespace NINA.Plugin.ClearOMeter.Settings {

    public static class Secret {
        private static string undecryptable;

        public static string Protect(string plain) {
            if (string.IsNullOrEmpty(plain)) {
                return string.Empty;
            }
            var cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(cipher);
        }

        public static string Unprotect(string stored) {
            if (string.IsNullOrEmpty(stored)) {
                return string.Empty;
            }
            try {
                var plain = ProtectedData.Unprotect(Convert.FromBase64String(stored), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain);
            } catch (Exception ex) when (ex is CryptographicException || ex is FormatException) {
                if (stored != undecryptable) {
                    undecryptable = stored;
                    Logger.Warning($"Clear-O-Meter: a stored secret cannot be decrypted by this Windows user and is ignored ({ex.Message})");
                }
                return string.Empty;
            }
        }
    }
}
