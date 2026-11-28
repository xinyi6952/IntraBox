using System;
using System.Security.Cryptography;
using System.Text;

namespace IntraBox.Core
{
    /// <summary>
    /// 账号备忘字段加密。新数据用当前 Windows 用户 DPAPI（前缀 D1:）；
    /// 旧数据仍可用分类查看密码派生的 AES-256（PBKDF2）解密，解锁后应迁到 DPAPI。
    /// </summary>
    public static class VaultCrypto
    {
        public const int Iterations = 80000;
        public const int SaltSize = 16;
        public const int KeySize = 32;
        public const string VerifierPlain = "IntraBox.Vault.v1";
        public const string DpapiPrefix = "D1:";
        private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("IntraBox.Vault.Dpapi.v1");

        public static byte[] NewSalt()
        {
            var salt = new byte[SaltSize];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(salt);
            return salt;
        }

        public static byte[] DeriveKey(string password, byte[] salt)
        {
            if (string.IsNullOrEmpty(password))
                throw new InvalidOperationException("请填写查看密码");
            if (salt == null || salt.Length != SaltSize)
                throw new InvalidOperationException("盐值无效");
            using (var kdf = new Rfc2898DeriveBytes(password, salt, Iterations))
                return kdf.GetBytes(KeySize);
        }

        public static string MakeVerifier(byte[] key)
        {
            return EncryptString(key, VerifierPlain);
        }

        public static bool CheckVerifier(byte[] key, string verifier)
        {
            if (key == null || string.IsNullOrEmpty(verifier)) return false;
            try
            {
                string plain = DecryptString(key, verifier);
                return string.Equals(plain, VerifierPlain, StringComparison.Ordinal);
            }
            catch
            {
                return false;
            }
        }

        public static string EncryptString(byte[] key, string plain)
        {
            if (key == null || key.Length != KeySize)
                throw new InvalidOperationException("密钥无效");
            byte[] data = Encoding.UTF8.GetBytes(plain ?? "");
            byte[] packed = CryptoHelper.SymmetricEncrypt(false, key, data);
            return Convert.ToBase64String(packed);
        }

        public static string DecryptString(byte[] key, string cipher)
        {
            if (key == null || key.Length != KeySize)
                throw new InvalidOperationException("密钥无效");
            if (string.IsNullOrEmpty(cipher))
                return "";
            byte[] packed = Convert.FromBase64String(cipher);
            byte[] data = CryptoHelper.SymmetricDecrypt(false, key, packed);
            return Encoding.UTF8.GetString(data);
        }

        public static bool IsDpapiCipher(string cipher)
        {
            return !string.IsNullOrEmpty(cipher)
                && cipher.StartsWith(DpapiPrefix, StringComparison.Ordinal);
        }

        public static string ProtectUser(string plain)
        {
            byte[] data = Encoding.UTF8.GetBytes(plain ?? "");
            byte[] blob = ProtectedData.Protect(data, DpapiEntropy, DataProtectionScope.CurrentUser);
            return DpapiPrefix + Convert.ToBase64String(blob);
        }

        public static string UnprotectUser(string cipher)
        {
            if (string.IsNullOrEmpty(cipher)) return "";
            if (!IsDpapiCipher(cipher))
                throw new InvalidOperationException("不是本机用户加密的数据");
            string b64 = cipher.Substring(DpapiPrefix.Length);
            byte[] blob = Convert.FromBase64String(b64);
            byte[] data = ProtectedData.Unprotect(blob, DpapiEntropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
    }
}
