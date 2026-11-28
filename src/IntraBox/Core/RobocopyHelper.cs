using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace IntraBox.Core
{
    /// <summary>
    /// 封装 robocopy 参数拼装、进程执行与失败行解析（纯 BCL，无 UI）。
    /// </summary>
    public static class RobocopyHelper
    {
        // ERROR 5 (0x00000005) Copying File C:\a\b.txt
        //                  Access is denied.
        private static readonly Regex ErrorHead = new Regex(
            @"^ERROR\s+(\d+)\s+\((0x[0-9A-Fa-f]+)\)\s+(.+)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static string QuoteArg(string path)
        {
            if (path == null) path = "";
            if (path.IndexOf('"') >= 0)
                path = path.Replace("\"", "\\\"");
            if (path.Length == 0 || path.IndexOf(' ') >= 0 || path.IndexOf('\t') >= 0)
                return "\"" + path + "\"";
            return path;
        }

        /// <summary>拼装 robocopy 参数（不含可执行文件名）。fileName 为空表示拷整目录。</summary>
        public static string BuildArguments(string source, string dest, string fileName, RobocopyOptions options, string unicodeLogPath)
        {
            if (options == null) options = RobocopyOptions.CreateDefault();
            var sb = new StringBuilder();
            sb.Append(QuoteArg(source ?? ""));
            sb.Append(' ');
            sb.Append(QuoteArg(dest ?? ""));
            if (!string.IsNullOrEmpty(fileName))
            {
                sb.Append(' ');
                sb.Append(QuoteArg(fileName));
            }

            // 目录项才加 /E 或 /S；单文件过滤器时不加
            if (string.IsNullOrEmpty(fileName))
            {
                if (options.Mirror)
                    sb.Append(" /MIR");
                else if (options.IncludeSubdirsEmpty)
                    sb.Append(" /E");
                else if (options.IncludeSubdirsNoEmpty)
                    sb.Append(" /S");
            }

            if (options.MultiThread)
            {
                int n = options.MultiThreadCount;
                if (n < 1) n = 1;
                if (n > 128) n = 128;
                sb.Append(" /MT:");
                sb.Append(n.ToString(CultureInfo.InvariantCulture));
            }

            int r = options.RetryCount;
            if (r < 0) r = 0;
            sb.Append(" /R:");
            sb.Append(r.ToString(CultureInfo.InvariantCulture));

            int w = options.RetryWaitSec;
            if (w < 0) w = 0;
            sb.Append(" /W:");
            sb.Append(w.ToString(CultureInfo.InvariantCulture));

            if (options.ExcludeOlder) sb.Append(" /XO");
            if (options.ExcludeNewer) sb.Append(" /XN");
            if (options.CopyAllInfo) sb.Append(" /COPYALL");
            if (options.FatFileTimes) sb.Append(" /FFT");
            if (options.NoProgress) sb.Append(" /NP");

            // 详细日志便于复盘；UNILOG 为 UTF-16，解析更稳
            sb.Append(" /V /FP");
            if (!string.IsNullOrEmpty(unicodeLogPath))
            {
                sb.Append(" /UNILOG:");
                sb.Append(QuoteArg(unicodeLogPath));
            }

            return sb.ToString();
        }

        public static string DescribeExitCode(int code)
        {
            // 位标志：0 无事；1 有拷贝；2 有多余；4 有不匹配；8 有失败；16 严重错误
            if (code < 0) return "进程异常退出（" + code + "）";
            if (code == 0) return "没有文件需要复制";
            var parts = new List<string>();
            if ((code & 1) != 0) parts.Add("有文件被复制");
            if ((code & 2) != 0) parts.Add("目标有多余文件/目录");
            if ((code & 4) != 0) parts.Add("有不匹配的文件/目录");
            if ((code & 8) != 0) parts.Add("有文件复制失败");
            if ((code & 16) != 0) parts.Add("严重错误（robocopy 未能完整运行）");
            if (parts.Count == 0) return "退出码 " + code;
            return string.Join("；", parts.ToArray()) + "（退出码 " + code + "）";
        }

        public static bool IsSuccessful(int code)
        {
            return code >= 0 && code < 8;
        }

        /// <summary>从 robocopy 日志文本提取失败项（ERROR 行 + 下一行说明）。</summary>
        public static List<RobocopyFailure> ParseFailures(string logText)
        {
            var list = new List<RobocopyFailure>();
            if (string.IsNullOrEmpty(logText)) return list;
            string[] lines = logText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = (lines[i] ?? "").TrimEnd();
                if (line.Length == 0) continue;
                var m = ErrorHead.Match(line.TrimStart());
                if (!m.Success) continue;
                string reason = m.Groups[3].Value.Trim();
                string path = "";
                if (reason.IndexOf(":\\", StringComparison.Ordinal) >= 0 || reason.IndexOf("\\\\", StringComparison.Ordinal) >= 0)
                {
                    // "Copying File C:\path" → 拆出路径
                    int idx = reason.IndexOf(":\\", StringComparison.Ordinal);
                    if (idx < 0) idx = reason.IndexOf("\\\\", StringComparison.Ordinal);
                    if (idx > 0)
                    {
                        int start = idx - 1;
                        while (start > 0 && !char.IsWhiteSpace(reason[start - 1])) start--;
                        path = reason.Substring(start).Trim();
                        reason = reason.Substring(0, start).Trim();
                    }
                }
                string detail = "";
                if (i + 1 < lines.Length)
                {
                    string next = (lines[i + 1] ?? "").Trim();
                    if (next.Length > 0 && !next.StartsWith("ERROR ", StringComparison.OrdinalIgnoreCase))
                    {
                        detail = next;
                        i++;
                    }
                }
                if (!string.IsNullOrEmpty(detail))
                    reason = string.IsNullOrEmpty(reason) ? detail : (reason + " — " + detail);
                list.Add(new RobocopyFailure
                {
                    ErrorCode = m.Groups[1].Value,
                    HexCode = m.Groups[2].Value,
                    Path = path,
                    Reason = reason,
                    RawLine = line
                });
            }
            return list;
        }

        public static RobocopyRunResult Run(
            string source,
            string dest,
            string fileName,
            RobocopyOptions options,
            string unicodeLogPath,
            CancellationToken token)
        {
            if (string.IsNullOrEmpty(source)) throw new ArgumentException("源路径为空", "source");
            if (string.IsNullOrEmpty(dest)) throw new ArgumentException("目标路径为空", "dest");
            token.ThrowIfCancellationRequested();

            if (!string.IsNullOrEmpty(unicodeLogPath))
            {
                string dir = Path.GetDirectoryName(unicodeLogPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                try { if (File.Exists(unicodeLogPath)) File.Delete(unicodeLogPath); }
                catch { /* 覆盖失败则 robocopy 追加/报错 */ }
            }

            string args = BuildArguments(source, dest, fileName, options, unicodeLogPath);
            var psi = new ProcessStartInfo
            {
                FileName = "robocopy.exe",
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Default,
                StandardErrorEncoding = Encoding.Default
            };

            var result = new RobocopyRunResult { Arguments = args, LogFilePath = unicodeLogPath };
            using (var p = Process.Start(psi))
            {
                if (p == null) throw new InvalidOperationException("无法启动 robocopy");
                using (token.Register(delegate { ProcessRunHelper.TryKill(p); }))
                {
                    // 读完输出再等退出，避免管道塞满；日志主体走 UNILOG
                    string stdout = "";
                    string stderr = "";
                    try
                    {
                        stdout = p.StandardOutput.ReadToEnd() ?? "";
                        stderr = p.StandardError.ReadToEnd() ?? "";
                    }
                    catch (Exception)
                    {
                        if (token.IsCancellationRequested)
                            throw new OperationCanceledException(token);
                        throw;
                    }
                    while (!p.HasExited)
                    {
                        token.ThrowIfCancellationRequested();
                        p.WaitForExit(200);
                    }
                    token.ThrowIfCancellationRequested();
                    result.ExitCode = p.ExitCode;
                    result.Stdout = stdout;
                    result.Stderr = stderr;
                }
            }

            string logText = "";
            if (!string.IsNullOrEmpty(unicodeLogPath) && File.Exists(unicodeLogPath))
            {
                try { logText = File.ReadAllText(unicodeLogPath, Encoding.Unicode); }
                catch
                {
                    try { logText = File.ReadAllText(unicodeLogPath, Encoding.Default); }
                    catch { logText = ""; }
                }
            }
            if (string.IsNullOrEmpty(logText))
                logText = (result.Stdout ?? "") + "\n" + (result.Stderr ?? "");
            result.LogText = logText;
            result.Failures = ParseFailures(logText);
            result.Summary = DescribeExitCode(result.ExitCode);
            result.Succeeded = IsSuccessful(result.ExitCode);
            return result;
        }

        /// <summary>规范化目录路径：GetFullPath + 去掉末尾分隔符，便于比较。</summary>
        public static string NormalizeDirPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string full = Path.GetFullPath(path.Trim());
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>
        /// 源与目标相同，或互为祖先（一方落在另一方目录树下）时禁止开拷，
        /// 避免拷进自身子树，尤其 /MIR 会把「多余」项删进源树。
        /// </summary>
        public static bool IsForbiddenSourceDest(string source, string dest)
        {
            string reason;
            return IsForbiddenSourceDest(source, dest, out reason);
        }

        public static bool IsForbiddenSourceDest(string source, string dest, out string reason)
        {
            reason = null;
            string src = NormalizeDirPath(source);
            string dst = NormalizeDirPath(dest);
            if (src.Length == 0 || dst.Length == 0) return false;

            if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
            {
                reason = "源与目标不能是同一文件夹";
                return true;
            }

            if (IsPathUnder(dst, src))
            {
                reason = "目标目录位于源目录之下，不能拷贝到源自身的子文件夹（/MIR 会破坏源树）";
                return true;
            }
            if (IsPathUnder(src, dst))
            {
                reason = "源目录位于目标目录之下，不能从目标自身的子文件夹向外拷贝（/MIR 风险大）";
                return true;
            }
            return false;
        }

        /// <summary>path 是否在 ancestor 目录树下（不含相等）。</summary>
        public static bool IsPathUnder(string path, string ancestor)
        {
            string p = NormalizeDirPath(path);
            string a = NormalizeDirPath(ancestor);
            if (p.Length == 0 || a.Length == 0) return false;
            if (string.Equals(p, a, StringComparison.OrdinalIgnoreCase)) return false;
            string prefix = a + Path.DirectorySeparatorChar;
            return p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>为勾选项生成一次 robocopy 任务：目录→整树；文件→带文件名过滤器。</summary>
        public static void ResolveItemPaths(
            string sourceRoot,
            string destRoot,
            string itemName,
            bool isDirectory,
            out string robocopySrc,
            out string robocopyDst,
            out string fileFilter)
        {
            if (string.IsNullOrEmpty(sourceRoot)) throw new ArgumentException("源根目录为空", "sourceRoot");
            if (string.IsNullOrEmpty(destRoot)) throw new ArgumentException("目标根目录为空", "destRoot");
            if (string.IsNullOrEmpty(itemName)) throw new ArgumentException("项名为空", "itemName");
            if (isDirectory)
            {
                robocopySrc = Path.Combine(sourceRoot, itemName);
                robocopyDst = Path.Combine(destRoot, itemName);
                fileFilter = null;
            }
            else
            {
                robocopySrc = sourceRoot;
                robocopyDst = destRoot;
                fileFilter = itemName;
            }
        }

        /// <summary>枚举源目录下一级文件/文件夹；单项访问失败则跳过。</summary>
        public static List<RobocopySourceItem> EnumerateTopLevel(string path, CancellationToken token, out int skipped)
        {
            skipped = 0;
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("路径为空", "path");
            var dirs = new List<RobocopySourceItem>();
            var files = new List<RobocopySourceItem>();
            var root = new DirectoryInfo(path);
            IEnumerable<FileSystemInfo> entries = null;
            try
            {
                entries = root.EnumerateFileSystemInfos("*", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                foreach (var d in Directory.GetDirectories(path))
                {
                    token.ThrowIfCancellationRequested();
                    dirs.Add(new RobocopySourceItem
                    {
                        Name = Path.GetFileName(d),
                        FullPath = d,
                        IsDirectory = true,
                        SizeBytes = -1
                    });
                }
                foreach (var f in Directory.GetFiles(path))
                {
                    token.ThrowIfCancellationRequested();
                    long len = 0;
                    try { len = new FileInfo(f).Length; } catch { }
                    files.Add(new RobocopySourceItem
                    {
                        Name = Path.GetFileName(f),
                        FullPath = f,
                        IsDirectory = false,
                        SizeBytes = len
                    });
                }
                SortByName(dirs);
                SortByName(files);
                var fb = new List<RobocopySourceItem>(dirs.Count + files.Count);
                fb.AddRange(dirs);
                fb.AddRange(files);
                return fb;
            }

            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var dir = entry as DirectoryInfo;
                    if (dir != null)
                    {
                        dirs.Add(new RobocopySourceItem
                        {
                            Name = dir.Name,
                            FullPath = dir.FullName,
                            IsDirectory = true,
                            SizeBytes = -1
                        });
                        continue;
                    }
                    var file = entry as FileInfo;
                    if (file != null)
                    {
                        long len = 0;
                        try { len = file.Length; } catch { }
                        files.Add(new RobocopySourceItem
                        {
                            Name = file.Name,
                            FullPath = file.FullName,
                            IsDirectory = false,
                            SizeBytes = len
                        });
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { skipped++; }
            }

            SortByName(dirs);
            SortByName(files);
            var list = new List<RobocopySourceItem>(dirs.Count + files.Count);
            list.AddRange(dirs);
            list.AddRange(files);
            return list;
        }

        private static void SortByName(List<RobocopySourceItem> list)
        {
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>按本机逻辑处理器数建议 /MT；夹在 2–32。</summary>
        public static int SuggestMultiThreadCount()
        {
            return SuggestMultiThreadCount(Environment.ProcessorCount);
        }

        /// <summary>按给定逻辑处理器数建议 /MT；夹在 2–32（过大对磁盘收益有限）。</summary>
        public static int SuggestMultiThreadCount(int processorCount)
        {
            int n = processorCount;
            if (n < 2) n = 2;
            if (n > 32) n = 32;
            return n;
        }
    }

    public sealed class RobocopySourceItem
    {
        public string Name { get; set; }
        public string FullPath { get; set; }
        public bool IsDirectory { get; set; }
        public long SizeBytes { get; set; }
    }

    public sealed class RobocopyOptions
    {
        /// <summary>/E 复制子目录（含空目录）</summary>
        public bool IncludeSubdirsEmpty { get; set; }
        /// <summary>/S 复制子目录（不含空目录）；与 /E、/MIR 互斥</summary>
        public bool IncludeSubdirsNoEmpty { get; set; }
        /// <summary>/MIR 镜像（会删除目标多余项，危险）</summary>
        public bool Mirror { get; set; }
        /// <summary>/MT</summary>
        public bool MultiThread { get; set; }
        public int MultiThreadCount { get; set; }
        /// <summary>/R 失败重试次数</summary>
        public int RetryCount { get; set; }
        /// <summary>/W 重试等待秒数</summary>
        public int RetryWaitSec { get; set; }
        /// <summary>/XO 排除较旧文件（源更旧则跳过）</summary>
        public bool ExcludeOlder { get; set; }
        /// <summary>/XN 排除较新文件</summary>
        public bool ExcludeNewer { get; set; }
        /// <summary>/COPYALL</summary>
        public bool CopyAllInfo { get; set; }
        /// <summary>/FFT 按 2 秒粒度比较时间（FAT 友好）</summary>
        public bool FatFileTimes { get; set; }
        /// <summary>/NP 不显示百分比</summary>
        public bool NoProgress { get; set; }

        public static RobocopyOptions CreateDefault()
        {
            return new RobocopyOptions
            {
                IncludeSubdirsEmpty = true,
                IncludeSubdirsNoEmpty = false,
                Mirror = false,
                MultiThread = true,
                MultiThreadCount = RobocopyHelper.SuggestMultiThreadCount(),
                RetryCount = 1,
                RetryWaitSec = 1,
                ExcludeOlder = false,
                ExcludeNewer = false,
                CopyAllInfo = false,
                FatFileTimes = false,
                NoProgress = true
            };
        }
    }

    public sealed class RobocopyFailure
    {
        public string ErrorCode { get; set; }
        public string HexCode { get; set; }
        public string Path { get; set; }
        public string Reason { get; set; }
        public string RawLine { get; set; }
    }

    public sealed class RobocopyRunResult
    {
        public int ExitCode { get; set; }
        public bool Succeeded { get; set; }
        public string Summary { get; set; }
        public string Arguments { get; set; }
        public string LogText { get; set; }
        public string LogFilePath { get; set; }
        public string Stdout { get; set; }
        public string Stderr { get; set; }
        public List<RobocopyFailure> Failures { get; set; }
    }
}
