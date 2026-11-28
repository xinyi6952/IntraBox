using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using IntraBox.Controls;
using IntraBox.Core;
using WinForms = System.Windows.Forms;

namespace IntraBox.Modules.FastCopy
{
    public partial class FastCopyView : UserControl, IModuleView, IBusyTool
    {
        private readonly ObservableCollection<CopyItemRow> _items = new ObservableCollection<CopyItemRow>();
        private readonly ObservableCollection<RobocopyFailure> _fails = new ObservableCollection<RobocopyFailure>();
        private CancellationTokenSource _cts;
        private bool _busy;
        private bool _loadingSource;

        public FastCopyView()
        {
            InitializeComponent();
            ItemGrid.ItemsSource = _items;
            FailGrid.ItemsSource = _fails;
            FilterBar.Attach(ItemGrid);
            int mt = RobocopyHelper.SuggestMultiThreadCount();
            MtBox.Text = mt.ToString();
            MtBox.ToolTip = "本机逻辑处理器 " + Environment.ProcessorCount
                + "，默认 /MT:" + mt + "（限制在 2–32，可改）";
            UpdateSourceHeader();
        }

        public bool IsBusy { get { return _busy || _loadingSource; } }
        public string BusyMessage
        {
            get
            {
                return _busy
                    ? "文件快速拷贝仍在进行，离开将停止拷贝。确定离开？"
                    : "正在加载源目录，离开将中断枚举。确定离开？";
            }
        }

        public void OnActivated() { }

        public void OnDeactivated()
        {
            CancelWork();
            HideDrawer();
        }

        private void CancelWork()
        {
            if (_cts != null) _cts.Cancel();
        }

        private void BeginCopy()
        {
            _busy = true;
            if (_cts != null) _cts.Dispose();
            _cts = new CancellationTokenSource();
            StartBtn.IsEnabled = false;
            StopBtn.IsEnabled = true;
        }

        private void EndCopy()
        {
            _busy = false;
            StartBtn.IsEnabled = true;
            StopBtn.IsEnabled = false;
            LoadingOverlay.Hide(this);
        }

        private void SetMsg(string text, bool danger)
        {
            MsgText.Text = text ?? "";
            MsgText.Foreground = danger
                ? (System.Windows.Media.Brush)FindResource("DangerBrush")
                : (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
        }

        private void UpdateSourceHeader()
        {
            int n = _items.Count;
            int checkedCount = 0;
            foreach (var row in _items)
            {
                if (row.IsChecked) checkedCount++;
            }
            SourceHeader.Text = n == 0
                ? "源内容（选择源文件夹后加载）"
                : ("源内容（已加载 " + n + " 项，已勾选 " + checkedCount + "）");
        }

        private async void PickSource_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _loadingSource) return;
            using (var dlg = new WinForms.FolderBrowserDialog())
            {
                dlg.Description = "选择要拷贝的源文件夹（将列出其下一级全部文件与文件夹）";
                dlg.ShowNewFolderButton = false;
                if (!string.IsNullOrEmpty(SourceBox.Text) && Directory.Exists(SourceBox.Text))
                    dlg.SelectedPath = SourceBox.Text;
                if (dlg.ShowDialog() != WinForms.DialogResult.OK) return;
                await LoadSourceAsync(dlg.SelectedPath);
            }
        }

        private async void RefreshSource_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _loadingSource) return;
            string path = (SourceBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(path))
            {
                SetMsg("请先选择源文件夹", true);
                return;
            }
            await LoadSourceAsync(path);
        }

        private void PickDest_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _loadingSource) return;
            using (var dlg = new WinForms.FolderBrowserDialog())
            {
                dlg.Description = "选择拷贝目标文件夹";
                dlg.ShowNewFolderButton = true;
                if (!string.IsNullOrEmpty(DestBox.Text) && Directory.Exists(DestBox.Text))
                    dlg.SelectedPath = DestBox.Text;
                if (dlg.ShowDialog() != WinForms.DialogResult.OK) return;
                DestBox.Text = dlg.SelectedPath;
            }
        }

        private async Task LoadSourceAsync(string path)
        {
            _fails.Clear();
            FailHint.Text = "";
            SourceBox.Text = path ?? "";
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            {
                _items.Clear();
                UpdateSourceHeader();
                SetMsg("源目录无效", true);
                return;
            }

            _loadingSource = true;
            if (_cts != null) _cts.Dispose();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            LoadingOverlay.Show(this, "正在加载源目录…", CancelWork);
            List<CopyItemRow> built = null;
            string err = null;
            bool cancelled = false;
            int skipped = 0;
            try
            {
                var result = await Task.Run(() =>
                {
                    int skip;
                    var list = RobocopyHelper.EnumerateTopLevel(path, token, out skip);
                    return new Tuple<List<RobocopySourceItem>, int>(list, skip);
                }, token);
                skipped = result.Item2;
                built = new List<CopyItemRow>();
                if (result.Item1 != null)
                {
                    foreach (var it in result.Item1)
                    {
                        built.Add(new CopyItemRow
                        {
                            Name = it.Name,
                            FullPath = it.FullPath,
                            IsDirectory = it.IsDirectory,
                            IsChecked = true,
                            SizeBytes = it.SizeBytes
                        });
                    }
                }
            }
            catch (OperationCanceledException) { cancelled = true; }
            catch (Exception ex) { err = ex.RootMessage(); }
            finally
            {
                _loadingSource = false;
                LoadingOverlay.Hide(this);
            }

            if (!IsLoaded) return;

            _items.Clear();
            if (built != null)
            {
                foreach (var row in built)
                    _items.Add(row);
            }
            // 重新挂接，避免筛选视图卡在空状态
            ItemGrid.ItemsSource = null;
            ItemGrid.ItemsSource = _items;
            FilterBar.Attach(ItemGrid);
            SourceExpander.IsExpanded = true;
            UpdateSourceHeader();

            if (cancelled) SetMsg("已取消加载", false);
            else if (err != null) SetMsg("枚举失败：" + err, true);
            else if (_items.Count == 0) SetMsg("源目录为空（无下一级文件/文件夹）", true);
            else
            {
                string extra = skipped > 0 ? ("，跳过无法访问 " + skipped + " 项") : "";
                SetMsg("已加载 " + _items.Count + " 项，默认全选" + extra, false);
            }
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var row in _items) row.IsChecked = true;
            UpdateSourceHeader();
        }

        private void SelectNone_Click(object sender, RoutedEventArgs e)
        {
            foreach (var row in _items) row.IsChecked = false;
            UpdateSourceHeader();
        }

        private void Stop_Click(object sender, RoutedEventArgs e)
        {
            CancelWork();
            SetMsg("正在停止…", false);
        }

        private RobocopyOptions ReadOptions()
        {
            var opt = RobocopyOptions.CreateDefault();
            opt.Mirror = ModeMir.IsChecked == true;
            opt.IncludeSubdirsEmpty = ModeE.IsChecked == true;
            opt.IncludeSubdirsNoEmpty = ModeS.IsChecked == true;
            if (opt.Mirror)
            {
                opt.IncludeSubdirsEmpty = false;
                opt.IncludeSubdirsNoEmpty = false;
            }
            opt.MultiThread = OptMt.IsChecked == true;
            int mt;
            if (!int.TryParse((MtBox.Text ?? "").Trim(), out mt))
                mt = RobocopyHelper.SuggestMultiThreadCount();
            opt.MultiThreadCount = mt;
            int r;
            if (!int.TryParse((RetryBox.Text ?? "").Trim(), out r)) r = 1;
            opt.RetryCount = r;
            int w;
            if (!int.TryParse((WaitBox.Text ?? "").Trim(), out w)) w = 1;
            opt.RetryWaitSec = w;
            opt.ExcludeOlder = AgeXo.IsChecked == true;
            opt.ExcludeNewer = AgeXn.IsChecked == true;
            opt.CopyAllInfo = OptCopyAll.IsChecked == true;
            opt.FatFileTimes = OptFft.IsChecked == true;
            opt.NoProgress = OptNp.IsChecked == true;
            return opt;
        }

        private string DescribeTreeMode()
        {
            if (ModeMir.IsChecked == true) return "/MIR 镜像";
            if (ModeS.IsChecked == true) return "/S 含子目录（不含空）";
            if (ModeNone.IsChecked == true) return "无子目录";
            return "/E 含子目录（含空）";
        }

        private async void Start_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _loadingSource) return;
            string src = (SourceBox.Text ?? "").Trim();
            string dst = (DestBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(src) || !Directory.Exists(src))
            {
                SetMsg("请先选择有效的源文件夹", true);
                return;
            }
            if (_items.Count == 0)
            {
                SetMsg("源内容为空，请重新选择或刷新源文件夹", true);
                return;
            }
            if (string.IsNullOrEmpty(dst))
            {
                SetMsg("请先选择目标文件夹", true);
                return;
            }
            string forbiddenReason;
            if (RobocopyHelper.IsForbiddenSourceDest(src, dst, out forbiddenReason))
            {
                SetMsg(forbiddenReason ?? "源与目标路径不合法", true);
                return;
            }
            string srcFull = RobocopyHelper.NormalizeDirPath(src);
            string dstFull = RobocopyHelper.NormalizeDirPath(dst);
            var selected = new List<CopyItemRow>();
            foreach (var row in _items)
            {
                if (row.IsChecked) selected.Add(row);
            }
            if (selected.Count == 0)
            {
                SetMsg("请至少勾选一项", true);
                return;
            }

            var opt = ReadOptions();
            string confirm =
                "即将开始快速拷贝：\n\n" +
                "源目录：\n" + srcFull + "\n\n" +
                "目标目录：\n" + dstFull + "\n\n" +
                "勾选 " + selected.Count + " / " + _items.Count + " 项\n" +
                "子目录模式：" + DescribeTreeMode() + "\n\n" +
                "确定开始？";
            if (!ConfirmHelper.Action(confirm, "确认拷贝"))
                return;

            if (opt.Mirror)
            {
                if (!ConfirmHelper.Warn(
                    "已选择 /MIR 镜像：目标中源没有的文件/文件夹会被删除，且不可轻易恢复。\n\n确定继续？",
                    "镜像拷贝确认"))
                    return;
            }

            try
            {
                if (!Directory.Exists(dst))
                    Directory.CreateDirectory(dst);
            }
            catch (Exception ex)
            {
                SetMsg("无法创建目标目录：" + ex.RootMessage(), true);
                return;
            }

            _fails.Clear();
            FailHint.Text = "";
            BeginCopy();
            var token = _cts.Token;
            int total = selected.Count;
            LoadingOverlay.Show(this, "正在拷贝 0/" + total, CancelWork);
            bool notify = NotifyCheck.IsChecked == true;
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string sessionLog = Path.Combine(AppLog.LogsDir, "fastcopy-" + stamp + ".log");

            int okItems = 0;
            int failItems = 0;
            var allFails = new List<RobocopyFailure>();
            var summaryLines = new StringBuilder();
            summaryLines.AppendLine("源: " + src);
            summaryLines.AppendLine("目标: " + dst);
            summaryLines.AppendLine("开始: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            summaryLines.AppendLine();

            string err = null;
            bool cancelled = false;
            try
            {
                await Task.Run(() =>
                {
                    for (int i = 0; i < selected.Count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var row = selected[i];
                        string robSrc, robDst, filter;
                        RobocopyHelper.ResolveItemPaths(src, dst, row.Name, row.IsDirectory, out robSrc, out robDst, out filter);
                        string itemLog = Path.Combine(AppLog.LogsDir, "fastcopy-" + stamp + "-" + (i + 1).ToString("000") + ".log");
                        Dispatcher.BeginInvoke(new Action(() =>
                            LoadingOverlay.SetText(this, "正在拷贝 " + (i + 1) + "/" + total + "：" + row.Name)));

                        summaryLines.AppendLine("--- " + row.Name + (row.IsDirectory ? "（文件夹）" : "（文件）") + " ---");
                        RobocopyRunResult result;
                        try
                        {
                            result = RobocopyHelper.Run(robSrc, robDst, filter, opt, itemLog, token);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex)
                        {
                            failItems++;
                            allFails.Add(new RobocopyFailure
                            {
                                ErrorCode = "-",
                                Path = row.FullPath,
                                Reason = ex.RootMessage(),
                                RawLine = ex.ToString()
                            });
                            summaryLines.AppendLine("异常: " + ex.RootMessage());
                            summaryLines.AppendLine();
                            continue;
                        }

                        summaryLines.AppendLine("命令: robocopy " + result.Arguments);
                        summaryLines.AppendLine(result.Summary);
                        if (!string.IsNullOrEmpty(result.LogFilePath))
                            summaryLines.AppendLine("明细日志: " + result.LogFilePath);
                        summaryLines.AppendLine();

                        if (result.Failures != null && result.Failures.Count > 0)
                            allFails.AddRange(result.Failures);

                        if (result.Succeeded) okItems++;
                        else failItems++;
                    }
                }, token);
            }
            catch (OperationCanceledException) { cancelled = true; }
            catch (Exception ex) { err = ex.RootMessage(); }
            finally { EndCopy(); }

            if (!IsLoaded) return;

            foreach (var f in allFails) _fails.Add(f);
            FailHint.Text = _fails.Count > 0 ? ("共 " + _fails.Count + " 条") : "无失败";
            if (_fails.Count > 0) FailExpander.IsExpanded = true;

            summaryLines.AppendLine("结束: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            summaryLines.AppendLine("成功项 " + okItems + " / 失败项 " + failItems + (cancelled ? "（已取消）" : ""));
            try
            {
                if (!Directory.Exists(AppLog.LogsDir)) Directory.CreateDirectory(AppLog.LogsDir);
                File.WriteAllText(sessionLog, summaryLines.ToString(), Encoding.UTF8);
            }
            catch { }

            string msg;
            bool danger = false;
            if (cancelled) msg = "已取消。完成 " + okItems + " 项，失败 " + failItems + " 项";
            else if (err != null) { msg = err; danger = true; }
            else if (failItems > 0) { msg = "完成：成功 " + okItems + "，失败 " + failItems + "（见失败记录与日志）"; danger = true; }
            else msg = "全部完成：成功 " + okItems + " 项";
            SetMsg(msg, danger);

            if (notify && !cancelled)
            {
                string tip = failItems > 0
                    ? ("成功 " + okItems + "，失败 " + failItems)
                    : ("成功拷贝 " + okItems + " 项");
                App.ShowTrayBalloon("文件快速拷贝", tip,
                    failItems > 0 ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);
            }
        }

        private void OpenHelp_Click(object sender, RoutedEventArgs e)
        {
            DrawerHost.Visibility = Visibility.Visible;
        }

        private void AdminBadge_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            DrawerHost.Visibility = Visibility.Visible;
        }

        private void DrawerClose_Click(object sender, RoutedEventArgs e)
        {
            HideDrawer();
        }

        private void DrawerMask_Click(object sender, MouseButtonEventArgs e)
        {
            HideDrawer();
        }

        private void HideDrawer()
        {
            if (DrawerHost != null) DrawerHost.Visibility = Visibility.Collapsed;
        }

        private void OpenLogDir_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!Directory.Exists(AppLog.LogsDir)) Directory.CreateDirectory(AppLog.LogsDir);
                Process.Start("explorer.exe", AppLog.LogsDir);
            }
            catch (Exception ex)
            {
                SetMsg("无法打开日志目录：" + ex.RootMessage(), true);
            }
        }

        private void ExportFail_Click(object sender, RoutedEventArgs e)
        {
            if (_fails.Count == 0)
            {
                SetMsg("没有可导出的失败记录", true);
                return;
            }
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出失败列表",
                Filter = "文本文件|*.txt|所有文件|*.*",
                FileName = "fastcopy-fails-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt"
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                var sb = new StringBuilder();
                foreach (var f in _fails)
                {
                    sb.Append(f.ErrorCode ?? "");
                    sb.Append('\t');
                    sb.Append(f.Path ?? "");
                    sb.Append('\t');
                    sb.AppendLine(f.Reason ?? "");
                }
                File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
                SetMsg("已导出：" + dlg.FileName, false);
            }
            catch (Exception ex)
            {
                SetMsg("导出失败：" + ex.RootMessage(), true);
            }
        }

        internal sealed class CopyItemRow : INotifyPropertyChanged
        {
            private bool _checked = true;
            public string Name { get; set; }
            public string FullPath { get; set; }
            public bool IsDirectory { get; set; }
            public long SizeBytes { get; set; }

            public string KindText { get { return IsDirectory ? "文件夹" : "文件"; } }
            public string SizeText
            {
                get
                {
                    if (IsDirectory) return "—";
                    if (SizeBytes < 0) return "";
                    if (SizeBytes < 1024) return SizeBytes + " B";
                    if (SizeBytes < 1024 * 1024) return (SizeBytes / 1024.0).ToString("0.#") + " KB";
                    if (SizeBytes < 1024L * 1024 * 1024) return (SizeBytes / (1024.0 * 1024)).ToString("0.##") + " MB";
                    return (SizeBytes / (1024.0 * 1024 * 1024)).ToString("0.##") + " GB";
                }
            }

            public bool IsChecked
            {
                get { return _checked; }
                set
                {
                    if (_checked == value) return;
                    _checked = value;
                    var h = PropertyChanged;
                    if (h != null) h(this, new PropertyChangedEventArgs("IsChecked"));
                }
            }

            public event PropertyChangedEventHandler PropertyChanged;
        }
    }
}
