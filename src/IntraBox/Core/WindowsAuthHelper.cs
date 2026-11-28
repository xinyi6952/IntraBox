using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace IntraBox.Core
{
    /// <summary>
    /// 查看加密内容前确认是当前 Windows 用户本人。
    /// 与 Chrome 同类：先调系统「Windows 安全」凭据框（PIN / Hello / 密码），
    /// 再用返回的凭据包做 LsaLogonUser / LogonUser，并核对 SID。
    /// 系统框不可用时回退到自绘密码窗。未设本地密码则直接放行。
    /// </summary>
    public static class WindowsAuthHelper
    {
        private const int Logon32LogonInteractive = 2;
        private const int Logon32LogonNetwork = 3;
        private const int Logon32LogonNetworkCleartext = 8;
        private const int Logon32ProviderDefault = 0;
        private const int SecurityInteractiveLogonType = 2;

        private const int ErrorLogonFailure = 1326;
        private const int ErrorAccountRestriction = 1327;
        private const int ErrorCancelled = 1223;
        private const int CredUiWinEnumerateCurrentUser = 0x200;
        private const int CredUiMaxUserNameLength = 513;
        private const int CredUiMaxPasswordLength = 256;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CredUiInfo
        {
            public int cbSize;
            public IntPtr hwndParent;
            public string pszMessageText;
            public string pszCaptionText;
            public IntPtr hbmBanner;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LsaString
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct TokenSource
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
            public byte[] SourceName;
            public Luid SourceIdentifier;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct QuotaLimits
        {
            public UIntPtr PagedPoolLimit;
            public UIntPtr NonPagedPoolLimit;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public UIntPtr PagefileLimit;
            public long TimeLimit;
        }

        [DllImport("credui.dll", CharSet = CharSet.Unicode)]
        private static extern int CredUIPromptForWindowsCredentials(
            ref CredUiInfo pUiInfo,
            int dwAuthError,
            ref uint pulAuthPackage,
            IntPtr pvInAuthBuffer,
            uint ulInAuthBufferSize,
            out IntPtr ppvOutAuthBuffer,
            out uint pulOutAuthBufferSize,
            IntPtr pfSave,
            int dwFlags);

        [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredUnPackAuthenticationBuffer(
            int dwFlags,
            IntPtr pAuthBuffer,
            uint cbAuthBuffer,
            StringBuilder pszUserName,
            ref int pcchMaxUserName,
            StringBuilder pszDomainName,
            ref int pcchMaxDomainName,
            StringBuilder pszPassword,
            ref int pcchMaxPassword);

        [DllImport("ole32.dll")]
        private static extern void CoTaskMemFree(IntPtr ptr);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LogonUser(
            string lpszUsername,
            string lpszDomain,
            string lpszPassword,
            int dwLogonType,
            int dwLogonProvider,
            out IntPtr phToken);

        [DllImport("secur32.dll")]
        private static extern int LsaConnectUntrusted(out IntPtr lsaHandle);

        [DllImport("secur32.dll")]
        private static extern int LsaDeregisterLogonProcess(IntPtr lsaHandle);

        [DllImport("secur32.dll")]
        private static extern int LsaFreeReturnBuffer(IntPtr buffer);

        [DllImport("secur32.dll")]
        private static extern int LsaNtStatusToWinError(int status);

        [DllImport("secur32.dll")]
        private static extern int LsaLogonUser(
            IntPtr lsaHandle,
            ref LsaString originName,
            int logonType,
            uint authenticationPackage,
            IntPtr authenticationInformation,
            uint authenticationInformationLength,
            IntPtr localGroups,
            ref TokenSource sourceContext,
            out IntPtr profileBuffer,
            out uint profileBufferLength,
            out Luid logonId,
            out IntPtr token,
            out QuotaLimits quotas,
            out int subStatus);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        // 注意：在 advapi32，不在 kernel32（导错会 EntryPointNotFound，指纹/PIN 过了仍验失败）。
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AllocateLocallyUniqueId(out Luid luid);

        public static string CurrentAccountDisplay()
        {
            string user = Environment.UserName ?? "";
            string domain = Environment.UserDomainName ?? "";
            if (string.IsNullOrEmpty(domain)
                || string.Equals(domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                return user;
            return domain + "\\" + user;
        }

        public static bool IsCloudApSession()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                if (id == null) return false;
                string t = id.AuthenticationType ?? "";
                return string.Equals(t, "CloudAP", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static string[] DomainsToTry()
        {
            var list = new List<string>();
            string machine = Environment.MachineName ?? "";
            string domain = Environment.UserDomainName ?? "";
            bool isDomain = !string.IsNullOrEmpty(domain)
                && !string.Equals(domain, machine, StringComparison.OrdinalIgnoreCase);
            if (isDomain)
            {
                AddUnique(list, domain);
                int dot = domain.IndexOf('.');
                if (dot > 0) AddUnique(list, domain.Substring(0, dot));
            }
            else
            {
                AddUnique(list, ".");
                AddUnique(list, machine);
            }
            return list.ToArray();
        }

        public static void CollectLogonIdentities(List<string> users, List<string> domains)
        {
            if (users == null || domains == null) return;
            string sam = Environment.UserName ?? "";
            string[] localDomains = DomainsToTry();
            for (int i = 0; i < localDomains.Length; i++)
            {
                users.Add(sam);
                domains.Add(localDomains[i]);
            }
        }

        private static void AddUnique(List<string> list, string value)
        {
            if (value == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
                    return;
            }
            list.Add(value);
        }

        public static bool IsPasswordUnset()
        {
            if (IsCloudApSession())
                return false;

            var users = new List<string>();
            var domains = new List<string>();
            CollectLogonIdentities(users, domains);
            AppLog.Info("WindowsAuth: 探测是否未设密码 display=" + CurrentAccountDisplay()
                + " identities=" + users.Count);

            bool sawBlankRestricted = false;
            for (int i = 0; i < users.Count; i++)
            {
                int err;
                if (TryLogon(users[i], domains[i], "", Logon32LogonInteractive, Logon32ProviderDefault, out err))
                {
                    AppLog.Info("WindowsAuth: 空密码登录成功 → 未设密码");
                    return true;
                }
                AppLog.Info("WindowsAuth: 空密码失败 user=" + users[i]
                    + " domain=" + DomainLabel(domains[i])
                    + " win32=" + err + " (" + Win32Name(err) + ")");
                if (err == ErrorAccountRestriction)
                    sawBlankRestricted = true;
            }

            // 产品取舍：1327（ACCOUNT_RESTRICTION）常见于「禁止空密码网络登录」策略，
            // 交互登录仍可能无密码。此处视为未设密码并跳过弹窗，避免无密码用户永远过不了。
            // 误判边界：极少数账户「有密码但空登录被策略拦」时也会被跳过；CloudAP 已提前返回 false。
            if (sawBlankRestricted)
            {
                AppLog.Info("WindowsAuth: 空密码被策略限制(1327) → 视为未设密码");
                return true;
            }

            AppLog.Info("WindowsAuth: 空密码均失败 → 需要验证");
            return false;
        }

        public static bool TryVerifyInteractive(Window owner, string message)
        {
            AppLog.Info("WindowsAuth: TryVerifyInteractive 开始 display=" + CurrentAccountDisplay()
                + " cloudAp=" + IsCloudApSession()
                + " authType=" + SafeAuthType());
            try
            {
                if (IsPasswordUnset())
                {
                    AppLog.Info("WindowsAuth: 未设密码，跳过验证");
                    return true;
                }

                // 与 Chrome 相同：系统 Windows 安全框（可 PIN / Hello / 密码）。
                int? credUiResult = TryVerifyWithCredUi(owner, message);
                if (credUiResult.HasValue)
                {
                    AppLog.Info("WindowsAuth: CredUI 结果 " + (credUiResult.Value == 0 ? "通过" : "失败/取消 code=" + credUiResult.Value));
                    return credUiResult.Value == 0;
                }

                AppLog.Warn("WindowsAuth: CredUI 不可用，回退自绘密码窗");
                string pwd;
                if (!WindowsAuthWindow.TryAsk(owner, message, out pwd))
                {
                    AppLog.Info("WindowsAuth: 用户取消自绘验证窗");
                    return false;
                }
                AppLog.Info("WindowsAuth: 自绘密码窗已通过");
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Error("WindowsAuth: TryVerifyInteractive 异常", ex);
                return false;
            }
        }

        /// <summary>
        /// 返回 0=通过，非 0=失败/取消；null=系统框调不起来，应回退。
        /// </summary>
        private static int? TryVerifyWithCredUi(Window owner, string message)
        {
            IntPtr hwnd = IntPtr.Zero;
            try
            {
                if (owner != null)
                    hwnd = new WindowInteropHelper(owner).Handle;
            }
            catch
            {
                hwnd = IntPtr.Zero;
            }

            string caption = "IntraBox";
            string prompt = string.IsNullOrWhiteSpace(message)
                ? "请验证 Windows 账户，以查看或复制加密的账号密码。"
                : message.Trim();

            var info = new CredUiInfo();
            info.cbSize = Marshal.SizeOf(typeof(CredUiInfo));
            info.hwndParent = hwnd;
            info.pszMessageText = prompt;
            info.pszCaptionText = caption;
            info.hbmBanner = IntPtr.Zero;

            uint authPackage = 0;
            int authError = 0;
            const int maxTries = 3;

            for (int tryIndex = 0; tryIndex < maxTries; tryIndex++)
            {
                IntPtr outCred = IntPtr.Zero;
                uint outCredSize = 0;
                int err;
                try
                {
                    err = CredUIPromptForWindowsCredentials(
                        ref info,
                        authError,
                        ref authPackage,
                        IntPtr.Zero,
                        0,
                        out outCred,
                        out outCredSize,
                        IntPtr.Zero,
                        CredUiWinEnumerateCurrentUser);
                }
                catch (Exception ex)
                {
                    AppLog.Error("WindowsAuth: CredUIPrompt 异常", ex);
                    return null;
                }

                if (err == ErrorCancelled)
                {
                    AppLog.Info("WindowsAuth: CredUI 用户取消");
                    return ErrorCancelled;
                }

                // 部分环境无法弹出系统框。
                if (err != 0 && outCred == IntPtr.Zero)
                {
                    AppLog.Warn("WindowsAuth: CredUI 返回 win32=" + err + " 且无凭据缓冲");
                    if (tryIndex == 0 && (err == 87 || err == 1004 || err == 1168 || err == 1355))
                        return null;
                    return err;
                }

                if (err != 0 || outCred == IntPtr.Zero || outCredSize == 0)
                {
                    AppLog.Warn("WindowsAuth: CredUI 异常返回 win32=" + err);
                    return err != 0 ? err : ErrorLogonFailure;
                }

                try
                {
                    int validate = ValidateCredBuffer(authPackage, outCred, outCredSize);
                    if (validate == 0)
                    {
                        AppLog.Info("WindowsAuth: CredUI+校验通过 package=" + authPackage);
                        return 0;
                    }
                    AppLog.Info("WindowsAuth: CredUI 凭据无效 win32=" + validate + "，可重试");
                    authError = validate;
                }
                finally
                {
                    if (outCred != IntPtr.Zero)
                    {
                        ZeroMemory(outCred, (int)outCredSize);
                        CoTaskMemFree(outCred);
                    }
                }
            }

            return ErrorLogonFailure;
        }

        private static int ValidateCredBuffer(uint authPackage, IntPtr credBuffer, uint credSize)
        {
            // 优先 LsaLogonUser（Chrome 同路径，支持 PIN / Hello 打包凭据）。
            int lsaErr = ValidateWithLsa(authPackage, credBuffer, credSize);
            if (lsaErr == 0) return 0;
            AppLog.Info("WindowsAuth: LsaLogonUser 未通过 win32=" + lsaErr + "，尝试 unpack+LogonUser");

            string user, domain, password;
            if (!UnpackCredBuffer(credBuffer, credSize, out user, out domain, out password))
                return lsaErr != 0 ? lsaErr : ErrorLogonFailure;

            try
            {
                if (VerifyPasswordUnpacked(user, domain, password))
                    return 0;
                return ErrorLogonFailure;
            }
            finally
            {
                password = null;
            }
        }

        private static int ValidateWithLsa(uint authPackage, IntPtr credBuffer, uint credSize)
        {
            IntPtr lsa = IntPtr.Zero;
            IntPtr profile = IntPtr.Zero;
            IntPtr token = IntPtr.Zero;
            IntPtr originBuf = IntPtr.Zero;
            try
            {
                int sts = LsaConnectUntrusted(out lsa);
                if (sts != 0)
                    return LsaNtStatusToWinError(sts);

                byte[] nameBytes = Encoding.ASCII.GetBytes("IntraBox\0");
                originBuf = Marshal.AllocHGlobal(nameBytes.Length);
                Marshal.Copy(nameBytes, 0, originBuf, nameBytes.Length);
                var origin = new LsaString();
                origin.Length = (ushort)(nameBytes.Length - 1);
                origin.MaximumLength = (ushort)nameBytes.Length;
                origin.Buffer = originBuf;

                var source = new TokenSource();
                source.SourceName = new byte[8];
                byte[] src = Encoding.ASCII.GetBytes("IntraBox");
                Array.Copy(src, source.SourceName, Math.Min(src.Length, 8));
                if (!AllocateLocallyUniqueId(out source.SourceIdentifier))
                {
                    int allocErr = Marshal.GetLastWin32Error();
                    AppLog.Warn("WindowsAuth: AllocateLocallyUniqueId 失败 win32=" + allocErr);
                    return allocErr != 0 ? allocErr : ErrorLogonFailure;
                }

                uint profileLen;
                Luid logonId;
                QuotaLimits quotas;
                int subStatus;
                sts = LsaLogonUser(
                    lsa,
                    ref origin,
                    SecurityInteractiveLogonType,
                    authPackage,
                    credBuffer,
                    credSize,
                    IntPtr.Zero,
                    ref source,
                    out profile,
                    out profileLen,
                    out logonId,
                    out token,
                    out quotas,
                    out subStatus);

                if (sts != 0)
                    return LsaNtStatusToWinError(sts);

                if (!TokenMatchesCurrentUser(token))
                    return ErrorLogonFailure;
                return 0;
            }
            catch (Exception ex)
            {
                AppLog.Error("WindowsAuth: LsaLogonUser 异常", ex);
                return -1;
            }
            finally
            {
                if (profile != IntPtr.Zero) LsaFreeReturnBuffer(profile);
                if (token != IntPtr.Zero) CloseHandle(token);
                if (lsa != IntPtr.Zero) LsaDeregisterLogonProcess(lsa);
                if (originBuf != IntPtr.Zero) Marshal.FreeHGlobal(originBuf);
            }
        }

        private static bool UnpackCredBuffer(
            IntPtr credBuffer, uint credSize,
            out string user, out string domain, out string password)
        {
            user = null;
            domain = null;
            password = null;

            int userLen = CredUiMaxUserNameLength;
            int domainLen = CredUiMaxUserNameLength;
            int passLen = CredUiMaxPasswordLength;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var userSb = new StringBuilder(userLen);
                var domainSb = new StringBuilder(domainLen);
                var passSb = new StringBuilder(passLen);
                int u = userLen, d = domainLen, p = passLen;
                if (CredUnPackAuthenticationBuffer(
                    0, credBuffer, credSize,
                    userSb, ref u,
                    domainSb, ref d,
                    passSb, ref p))
                {
                    user = userSb.ToString();
                    domain = domainSb.ToString();
                    password = passSb.ToString();
                    return !string.IsNullOrEmpty(user);
                }

                int win = Marshal.GetLastWin32Error();
                // 122 = ERROR_INSUFFICIENT_BUFFER：按返回长度放大再试。
                if (win == 122 && attempt == 0)
                {
                    userLen = Math.Max(u + 8, userLen * 2);
                    domainLen = Math.Max(d + 8, domainLen * 2);
                    passLen = Math.Max(p + 8, passLen * 2);
                    continue;
                }
                AppLog.Info("WindowsAuth: CredUnPack 失败 win32=" + win);
                return false;
            }
            return false;
        }

        private static bool VerifyPasswordUnpacked(string user, string domain, string password)
        {
            // user 可能是 DOMAIN\user 或 user@upn。
            string u = user;
            string d = domain;
            if (!string.IsNullOrEmpty(u))
            {
                int slash = u.IndexOf('\\');
                if (slash > 0)
                {
                    d = u.Substring(0, slash);
                    u = u.Substring(slash + 1);
                }
            }

            int[] types = { Logon32LogonInteractive, Logon32LogonNetworkCleartext, Logon32LogonNetwork };
            for (int t = 0; t < types.Length; t++)
            {
                int err;
                if (TryLogon(u, d ?? "", password ?? "", types[t], Logon32ProviderDefault, out err))
                {
                    AppLog.Info("WindowsAuth: unpack+LogonUser 成功 type=" + LogonTypeName(types[t]));
                    return true;
                }
            }

            // 再试本机身份组合（忽略 unpack 域名）。
            return VerifyPassword(password ?? "");
        }

        public static bool VerifyPassword(string password)
        {
            if (password == null) password = "";
            var users = new List<string>();
            var domains = new List<string>();
            CollectLogonIdentities(users, domains);
            AppLog.Info("WindowsAuth: VerifyPassword 开始 pwdLen=" + password.Length
                + " identities=" + users.Count);

            int[] types = { Logon32LogonInteractive, Logon32LogonNetworkCleartext, Logon32LogonNetwork };
            for (int i = 0; i < users.Count; i++)
            {
                for (int t = 0; t < types.Length; t++)
                {
                    int err;
                    if (TryLogon(users[i], domains[i], password, types[t], Logon32ProviderDefault, out err))
                    {
                        AppLog.Info("WindowsAuth: VerifyPassword 成功 user=" + users[i]
                            + " domain=" + DomainLabel(domains[i])
                            + " type=" + LogonTypeName(types[t]));
                        return true;
                    }
                    AppLog.Info("WindowsAuth: VerifyPassword 失败 user=" + users[i]
                        + " domain=" + DomainLabel(domains[i])
                        + " type=" + LogonTypeName(types[t])
                        + " win32=" + err + " (" + Win32Name(err) + ")");
                }
            }

            AppLog.Warn("WindowsAuth: VerifyPassword 全部尝试失败");
            return false;
        }

        private static bool TokenMatchesCurrentUser(IntPtr token)
        {
            if (token == IntPtr.Zero) return false;
            try
            {
                using (var logged = new WindowsIdentity(token))
                using (WindowsIdentity cur = WindowsIdentity.GetCurrent())
                {
                    if (logged == null || cur == null || logged.User == null || cur.User == null)
                        return false;
                    bool ok = string.Equals(logged.User.Value, cur.User.Value, StringComparison.OrdinalIgnoreCase);
                    AppLog.Info("WindowsAuth: SID 比对 " + (ok ? "一致" : "不一致"));
                    return ok;
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("WindowsAuth: SID 比对异常", ex);
                return false;
            }
        }

        private static void ZeroMemory(IntPtr ptr, int size)
        {
            if (ptr == IntPtr.Zero || size <= 0) return;
            byte[] zeros = new byte[Math.Min(size, 4096)];
            int left = size;
            int offset = 0;
            while (left > 0)
            {
                int n = Math.Min(left, zeros.Length);
                Marshal.Copy(zeros, 0, IntPtr.Add(ptr, offset), n);
                offset += n;
                left -= n;
            }
        }

        private static string SafeAuthType()
        {
            try
            {
                WindowsIdentity id = WindowsIdentity.GetCurrent();
                return id != null ? (id.AuthenticationType ?? "(null)") : "(null)";
            }
            catch
            {
                return "(err)";
            }
        }

        private static bool TryLogon(
            string user, string domain, string password, int logonType, int provider, out int win32Error)
        {
            win32Error = 0;
            if (string.IsNullOrEmpty(user))
            {
                win32Error = ErrorLogonFailure;
                return false;
            }
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!LogonUser(user, domain ?? "", password, logonType, provider, out token))
                {
                    win32Error = Marshal.GetLastWin32Error();
                    return false;
                }
                if (token == IntPtr.Zero) return false;
                return TokenMatchesCurrentUser(token);
            }
            catch (Exception ex)
            {
                win32Error = -1;
                AppLog.Error("WindowsAuth: LogonUser 异常 user=" + user
                    + " domain=" + DomainLabel(domain), ex);
                return false;
            }
            finally
            {
                if (token != IntPtr.Zero)
                    CloseHandle(token);
            }
        }

        private static string DomainLabel(string domain)
        {
            return string.IsNullOrEmpty(domain) ? "(empty)" : domain;
        }

        private static string LogonTypeName(int type)
        {
            if (type == Logon32LogonInteractive) return "Interactive";
            if (type == Logon32LogonNetwork) return "Network";
            if (type == Logon32LogonNetworkCleartext) return "NetworkCleartext";
            return type.ToString();
        }

        private static string Win32Name(int err)
        {
            if (err == ErrorLogonFailure) return "LOGON_FAILURE";
            if (err == ErrorAccountRestriction) return "ACCOUNT_RESTRICTION";
            if (err == ErrorCancelled) return "CANCELLED";
            if (err == 0) return "OK";
            if (err == -1) return "EXCEPTION";
            return "OTHER";
        }
    }
}
