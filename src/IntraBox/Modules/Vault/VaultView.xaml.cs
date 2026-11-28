using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using IntraBox.Controls;
using IntraBox.Core;
using Microsoft.Win32;

namespace IntraBox.Modules.Vault
{
    public partial class VaultView : UserControl, IModuleView, ILeaveGuard
    {
        public static string PendingOpenUid;
        public static string PendingOpenEntryId;

        private readonly List<VaultAccountRow> _rows = new List<VaultAccountRow>();
        private readonly List<VaultCategoryRow> _cats = new List<VaultCategoryRow>();
        private readonly Dictionary<string, byte[]> _keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        private bool _osUnlocked;
        private bool _loading;
        private string _filterUid = "";
        private string _keepEntryId;
        private bool _drawerMax;

        public VaultView()
        {
            InitializeComponent();
            DrawerEditor.Saved += (s, e) =>
            {
                RememberKey();
                RefreshAll();
            };
            DrawerEditor.CloseRequested += (s, e) =>
            {
                RememberKey();
                HideDrawer();
                RefreshAll();
            };
            DrawerEditor.OsUnlockHandler = EnsureOsUnlocked;
            CategoryEditor.Saved += (s, e) =>
            {
                RefreshAll();
            };
            CategoryEditor.CloseRequested += (s, e) =>
            {
                HideDrawer();
                RefreshAll();
            };
            UpdateMaxIcon();
        }

        public void OnActivated()
        {
            VaultStore.WriteRejected -= OnStoreWriteRejected;
            VaultStore.WriteRejected += OnStoreWriteRejected;
            RefreshAll();
            OpenPending();
            ShowStoreNotice();
        }

        public void OpenPending()
        {
            string uid = PendingOpenUid;
            string entryId = PendingOpenEntryId;
            PendingOpenUid = null;
            PendingOpenEntryId = null;
            if (string.IsNullOrEmpty(uid) && string.IsNullOrEmpty(entryId)) return;
            _filterUid = "";
            SelectCategory("");
            RefreshAccounts();
            if (!string.IsNullOrEmpty(entryId))
                SelectEntry(entryId);
            else if (!string.IsNullOrEmpty(uid))
            {
                _filterUid = uid;
                SelectCategory(uid);
                RefreshAccounts();
            }
        }

        public void OnDeactivated()
        {
            if (EditorOpen && DrawerEditor != null && DrawerEditor.AutoSaveEnabled)
                DrawerEditor.FlushSilent();
            VaultStore.Flush();
            _keys.Clear();
            _osUnlocked = false;
            if (DrawerEditor != null) DrawerEditor.ForgetSession();
            VaultStore.WriteRejected -= OnStoreWriteRejected;
        }

        public bool CanLeave()
        {
            if (!CloseEditor()) return false;
            if (!CloseCategoryEditor()) return false;
            return true;
        }

        public bool HasUnsavedChanges()
        {
            if (EditorOpen && DrawerEditor != null)
            {
                if (!DrawerEditor.AutoSaveEnabled && DrawerEditor.IsDirty()) return true;
            }
            if (CategoryEditorOpen && CategoryEditor != null && CategoryEditor.IsDirty()) return true;
            return false;
        }

        private bool EditorOpen
        {
            get { return DrawerHost != null && DrawerHost.Visibility == Visibility.Visible
                    && DrawerEditor != null && DrawerEditor.Visibility == Visibility.Visible; }
        }

        private bool CategoryEditorOpen
        {
            get { return DrawerHost != null && DrawerHost.Visibility == Visibility.Visible
                    && CategoryEditor != null && CategoryEditor.Visibility == Visibility.Visible; }
        }

        private void OnStoreWriteRejected(string msg)
        {
            if (string.IsNullOrEmpty(msg) || MsgText == null) return;
            FormHint.Apply(MsgText, msg, true);
        }

        private void ShowStoreNotice()
        {
            string n = VaultStore.TakeCorruptNotice();
            if (string.IsNullOrEmpty(n)) n = VaultStore.WriteBlockedNotice;
            if (!string.IsNullOrEmpty(n)) FormHint.Apply(MsgText, n, true);
        }

        private void New_Click(object sender, RoutedEventArgs e)
        {
            if (!CloseEditor()) return;
            VaultItem cat = null;
            if (!string.IsNullOrEmpty(_filterUid))
            {
                cat = VaultStore.GetByUid(_filterUid);
                if (cat != null && cat.ReadOnly)
                {
                    SetMsg("该分类已锁定，不能新增");
                    return;
                }
            }
            ShowEditor();
            DrawerEditor.LoadNew(cat, cat != null ? KeyOf(cat.Uid) : null);
        }

        private void Search_Changed(object sender, TextChangedEventArgs e)
        {
            RefreshAccounts();
        }

        private void RefreshAll()
        {
            string keepCat = _filterUid;
            RefreshCategories();
            SelectCategory(keepCat);
            RefreshAccounts();
        }

        private void RefreshCategories()
        {
            _cats.Clear();
            _cats.Add(new VaultCategoryRow { Uid = "", Title = "全部", FullTitle = "全部" });
            var items = VaultStore.Snapshot();
            items.Sort(CompareCats);
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null) continue;
                string raw = string.IsNullOrWhiteSpace(it.Title) ? VaultText.DefaultTitle : it.Title;
                string title = it.Pinned ? ("★ " + raw) : raw;
                string shown = title + "  " + it.EntryCount;
                _cats.Add(new VaultCategoryRow
                {
                    Uid = it.Uid,
                    Title = shown,
                    FullTitle = shown,
                    Pinned = it.Pinned,
                    Locked = it.ReadOnly
                });
            }
            _loading = true;
            CategoryList.ItemsSource = null;
            CategoryList.ItemsSource = _cats;
            _loading = false;
        }

        private static int CompareCats(VaultItem a, VaultItem b)
        {
            if (a == null && b == null) return 0;
            if (a == null) return 1;
            if (b == null) return -1;
            int pin = b.Pinned.CompareTo(a.Pinned);
            if (pin != 0) return pin;
            return string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
        }

        private void RefreshAccounts()
        {
            var selected = AccountList.SelectedItem as VaultAccountRow;
            if (selected != null) _keepEntryId = selected.EntryId;
            _rows.Clear();
            string q = SearchBox != null ? (SearchBox.Text ?? "").Trim() : "";
            var items = VaultStore.Snapshot();
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null) continue;
                if (!string.IsNullOrEmpty(_filterUid) && it.Uid != _filterUid) continue;
                var body = VaultStore.LoadBody(it.Uid);
                if (body == null || body.Entries == null) continue;
                string remark = body.Remark;
                for (int n = 0; n < body.Entries.Count; n++)
                {
                    var e = body.Entries[n];
                    if (!VaultText.IsKept(e)) continue;
                    if (!VaultText.EntryMatches(it.Title, remark, e, q)) continue;
                    _rows.Add(VaultAccountRow.From(it, e));
                }
            }
            _rows.Sort(CompareRows);
            _loading = true;
            AccountList.ItemsSource = null;
            AccountList.ItemsSource = _rows;
            _loading = false;
            FitColumns();
            if (!string.IsNullOrEmpty(_keepEntryId))
                SelectEntry(_keepEntryId);
        }

        private static int CompareRows(VaultAccountRow a, VaultAccountRow b)
        {
            if (a == null && b == null) return 0;
            if (a == null) return 1;
            if (b == null) return -1;
            int pin = b.Pinned.CompareTo(a.Pinned);
            if (pin != 0) return pin;
            int c = string.Compare(a.CategoryTitle, b.CategoryTitle, StringComparison.CurrentCultureIgnoreCase);
            if (c != 0) return c;
            return string.Compare(a.PlatformsText, b.PlatformsText, StringComparison.CurrentCultureIgnoreCase);
        }

        private void SelectCategory(string uid)
        {
            _filterUid = uid ?? "";
            _loading = true;
            for (int i = 0; i < _cats.Count; i++)
            {
                if (_cats[i].Uid == _filterUid)
                {
                    CategoryList.SelectedItem = _cats[i];
                    _loading = false;
                    return;
                }
            }
            if (_cats.Count > 0) CategoryList.SelectedIndex = 0;
            _filterUid = "";
            _loading = false;
        }

        private void SelectEntry(string entryId)
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i].EntryId == entryId)
                {
                    _loading = true;
                    AccountList.SelectedItem = _rows[i];
                    AccountList.ScrollIntoView(_rows[i]);
                    _loading = false;
                    return;
                }
            }
        }

        private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            var row = CategoryList.SelectedItem as VaultCategoryRow;
            _filterUid = row != null ? row.Uid : "";
            RefreshAccounts();
        }

        private void AccountList_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            FitColumns();
        }

        private void FitColumns()
        {
            if (AccountList == null) return;
            var gv = AccountList.View as GridView;
            if (gv == null || gv.Columns.Count < 4) return;
            double w = AccountList.ActualWidth - SystemParameters.VerticalScrollBarWidth - 8;
            if (w < 200) return;
            double fixedW = 140 + 140 + 160;
            if (w <= fixedW + 120)
            {
                gv.Columns[0].Width = 120;
                gv.Columns[1].Width = 120;
                gv.Columns[2].Width = 100;
                gv.Columns[3].Width = 120;
                return;
            }
            gv.Columns[0].Width = 140;
            gv.Columns[1].Width = 160;
            gv.Columns[2].Width = 140;
            gv.Columns[3].Width = w - 140 - 160 - 140;
        }

        private void AccountList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (FindParent<ListViewItem>(e.OriginalSource as DependencyObject) == null) return;
            Edit_Click(sender, e);
        }

        private void AccountList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            CopyPwd_Click(sender, e);
            e.Handled = true;
        }

        private void Root_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            if (FindParent<TextBox>(e.OriginalSource as DependencyObject) != null) return;
            if (FindParent<ListViewItem>(e.OriginalSource as DependencyObject) == null) return;
            CopyPwd_Click(sender, e);
            e.Handled = true;
        }

        private void CopyAccount_Click(object sender, RoutedEventArgs e)
        {
            CopySelected(true, false, false);
        }

        private void CopyPwd_Click(object sender, RoutedEventArgs e)
        {
            CopySelected(false, true, false);
        }

        private void CopyBlock_Click(object sender, RoutedEventArgs e)
        {
            CopySelected(true, true, true);
        }

        private void CopySelected(bool account, bool password, bool block)
        {
            var row = AccountList.SelectedItem as VaultAccountRow;
            if (row == null)
            {
                SetMsg("请先选择一条账号");
                return;
            }
            VaultEntry plain;
            string err;
            if (!TryPlain(row, out plain, out err))
            {
                if (!string.IsNullOrEmpty(err)) SetMsg(err);
                return;
            }
            string text;
            if (block)
                text = VaultText.CopyRecord(plain.Platforms, plain.Url, plain.Account, plain.Password);
            else if (account)
                text = plain.Account ?? "";
            else
                text = plain.Password ?? "";
            if (!VaultClipboard.TryCopy(text, out err))
            {
                SetMsg(err ?? "复制失败");
                return;
            }
            if (block) SetMsg("已复制整段");
            else if (account) SetMsg("已复制账号");
            else SetMsg("已复制密码");
        }

        private bool TryPlain(VaultAccountRow row, out VaultEntry plain, out string error)
        {
            plain = null;
            error = null;
            var body = VaultStore.LoadBody(row.CategoryUid);
            VaultEntry found = null;
            if (body != null && body.Entries != null)
            {
                for (int i = 0; i < body.Entries.Count; i++)
                {
                    if (body.Entries[i] != null && body.Entries[i].Id == row.EntryId)
                    {
                        found = body.Entries[i];
                        break;
                    }
                }
            }
            if (found == null)
            {
                error = "这条账号已经不在了";
                return false;
            }
            byte[] key = KeyOf(row.CategoryUid);
            if (found.Masked)
            {
                if (!EnsureRevealAccess(row.CategoryUid, body, found, ref key, out error))
                    return false;
            }
            if (!VaultText.TryMaterialize(found, key, out plain, out error))
            {
                if (found.Masked) _keys.Remove(row.CategoryUid);
                return false;
            }
            return true;
        }

        private bool EnsureRevealAccess(string categoryUid, VaultBody body, VaultEntry found, ref byte[] key, out string error)
        {
            error = null;
            if (VaultText.UsesLegacyCipher(found))
            {
                if (key != null) return true;
                if (body == null || !body.HasPassword)
                {
                    error = "旧加密数据需要查看密码；解锁后会迁到 Windows 账户加密";
                    return false;
                }
                if (!VaultPasswordWindow.TryUnlock(OwnerWin(), body.SaltBytes(), body.Verifier, out key))
                    return false;
                if (!string.IsNullOrEmpty(categoryUid))
                    _keys[categoryUid] = key;
                return true;
            }
            return EnsureOsUnlocked();
        }

        public bool EnsureOsUnlocked()
        {
            if (_osUnlocked) return true;
            if (!WindowsAuthHelper.TryVerifyInteractive(OwnerWin(),
                "请输入当前 Windows 登录密码，以查看或复制加密的账号密码。"))
                return false;
            _osUnlocked = true;
            if (DrawerEditor != null) DrawerEditor.MarkOsUnlocked();
            return true;
        }

        private void OpenUrl_Click(object sender, RoutedEventArgs e)
        {
            var row = AccountList.SelectedItem as VaultAccountRow;
            if (row == null || string.IsNullOrWhiteSpace(row.Url))
            {
                SetMsg("这条没有网址");
                return;
            }
            Uri uri;
            if (!Uri.TryCreate(row.Url.Trim(), UriKind.Absolute, out uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                SetMsg("只能打开 http 或 https 网址");
                return;
            }

            // 加密行先验证再出明文；复制密码后先弹提示（浏览器一开主窗会失焦，状态栏看不见），再打开网址。
            VaultEntry plain;
            string err;
            if (!TryPlain(row, out plain, out err))
            {
                if (!string.IsNullOrEmpty(err)) SetMsg(err);
                return;
            }
            string pwd = plain != null ? (plain.Password ?? "") : "";
            if (!VaultClipboard.TryCopy(pwd, out err))
            {
                SetMsg(err ?? "复制密码失败");
                return;
            }
            SetMsg("密码已复制到剪贴板");
            AppDialog.Info("密码已复制到剪贴板。\n\n点「好」后打开网址，到登录页粘贴即可。", "打开网址");
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                SetMsg("已打开网址，密码在剪贴板");
            }
            catch (Exception ex)
            {
                SetMsg("密码已复制，但打开网址失败：" + ex.Message);
            }
        }

        private void Edit_Click(object sender, RoutedEventArgs e)
        {
            var row = AccountList.SelectedItem as VaultAccountRow;
            if (row == null) return;
            if (!CloseEditor()) return;
            var cat = VaultStore.GetByUid(row.CategoryUid);
            if (cat == null) return;
            ShowEditor();
            DrawerEditor.LoadEntry(cat, row.EntryId, KeyOf(row.CategoryUid));
        }

        private void DeleteEntry_Click(object sender, RoutedEventArgs e)
        {
            var row = AccountList.SelectedItem as VaultAccountRow;
            if (row == null) return;
            if (row.Locked)
            {
                SetMsg("已锁定，不能删除");
                return;
            }
            if (!ConfirmHelper.Action("删除这条账号？", "删除确认")) return;
            if (EditorOpen && DrawerEditor.CurrentEntryId == row.EntryId)
                HideEditor();
            var item = VaultStore.GetByUid(row.CategoryUid);
            var body = VaultStore.LoadBody(row.CategoryUid);
            if (item == null || body == null || body.Entries == null) return;
            for (int i = body.Entries.Count - 1; i >= 0; i--)
            {
                if (body.Entries[i] != null && body.Entries[i].Id == row.EntryId)
                    body.Entries.RemoveAt(i);
            }
            string err = VaultStore.SaveBody(item, body, null);
            if (err != null)
            {
                SetMsg(err);
                return;
            }
            SetMsg("已删除");
            RefreshAll();
        }

        private void CategoryList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = FindParent<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (item != null) item.IsSelected = true;
        }

        private void AccountList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = FindParent<ListViewItem>(e.OriginalSource as DependencyObject);
            if (item != null) item.IsSelected = true;
        }

        private void CategoryMenu_Opened(object sender, RoutedEventArgs e)
        {
            var row = CategoryList.SelectedItem as VaultCategoryRow;
            bool cat = row != null && !string.IsNullOrEmpty(row.Uid);
            if (CatPinItem != null)
                CatPinItem.Visibility = (cat && !row.Pinned) ? Visibility.Visible : Visibility.Collapsed;
            if (CatUnpinItem != null)
                CatUnpinItem.Visibility = (cat && row.Pinned) ? Visibility.Visible : Visibility.Collapsed;
            if (CatDupItem != null) CatDupItem.IsEnabled = cat;
            var menu = sender as ContextMenu;
            if (menu == null) return;
            for (int i = 0; i < menu.Items.Count; i++)
            {
                var mi = menu.Items[i] as MenuItem;
                if (mi == null || mi == CatPinItem || mi == CatUnpinItem) continue;
                if (mi.Header != null && mi.Header.ToString() == "新增分类")
                {
                    mi.IsEnabled = true;
                    continue;
                }
                mi.IsEnabled = cat;
            }
        }

        private void CatNew_Click(object sender, RoutedEventArgs e)
        {
            if (!CloseEditor()) return;
            if (!CloseCategoryEditor()) return;
            ShowCategoryEditor();
            CategoryEditor.LoadNew();
        }

        private void CatEdit_Click(object sender, RoutedEventArgs e)
        {
            var row = SelectedCategory();
            if (row == null) return;
            var item = VaultStore.GetByUid(row.Uid);
            if (item == null) return;
            if (!CloseEditor()) return;
            if (!CloseCategoryEditor()) return;
            ShowCategoryEditor();
            CategoryEditor.LoadItem(item);
        }

        private void CategoryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (FindParent<ListBoxItem>(e.OriginalSource as DependencyObject) == null) return;
            CatEdit_Click(sender, e);
        }

        private void CatDup_Click(object sender, RoutedEventArgs e)
        {
            var row = SelectedCategory();
            if (row == null) return;
            if (!CloseEditor()) return;
            string err;
            var copy = VaultStore.DuplicateCategory(row.Uid, out err);
            if (copy == null)
            {
                SetMsg(err ?? "复制失败");
                return;
            }
            _filterUid = copy.Uid;
            SetMsg("已复制新增分类「" + copy.Title + "」");
            RefreshAll();
            SelectCategory(copy.Uid);
        }

        private void DrawerClose_Click(object sender, RoutedEventArgs e)
        {
            if (CategoryEditorOpen) CloseCategoryEditor();
            else CloseEditor();
        }

        private void AccountMenu_Opened(object sender, RoutedEventArgs e)
        {
            var row = AccountList.SelectedItem as VaultAccountRow;
            bool on = row != null;
            if (MenuEditItem != null)
            {
                MenuEditItem.Header = (row != null && row.Locked) ? "查看" : "编辑";
                MenuEditItem.IsEnabled = on;
            }
            if (MenuDeleteItem != null)
                MenuDeleteItem.IsEnabled = on && row != null && !row.Locked;
        }

        private void CatPin_Click(object sender, RoutedEventArgs e)
        {
            SetPin(true);
        }

        private void CatUnpin_Click(object sender, RoutedEventArgs e)
        {
            SetPin(false);
        }

        private void SetPin(bool pinned)
        {
            var row = SelectedCategory();
            if (row == null) return;
            var item = VaultStore.GetByUid(row.Uid);
            if (item != null && item.ReadOnly)
            {
                SetMsg("已锁定，不能改置顶");
                return;
            }
            VaultStore.SetPinned(row.Uid, pinned);
            RefreshAll();
        }

        private void CatCopyAll_Click(object sender, RoutedEventArgs e)
        {
            string text;
            string err;
            if (!TryCategoryPlain(out text, out err))
            {
                if (!string.IsNullOrEmpty(err)) SetMsg(err);
                return;
            }
            if (!VaultClipboard.TryCopy(text, out err))
            {
                SetMsg(err ?? "复制失败");
                return;
            }
            SetMsg("已复制该分类的全部账号");
        }

        private void CatExport_Click(object sender, RoutedEventArgs e)
        {
            var row = SelectedCategory();
            string text, err;
            if (!TryCategoryPlain(out text, out err))
            {
                if (!string.IsNullOrEmpty(err)) SetMsg(err);
                return;
            }
            var item = row != null ? VaultStore.GetByUid(row.Uid) : null;
            var dlg = new SaveFileDialog
            {
                Filter = "文本|*.txt|所有文件|*.*",
                FileName = VaultText.SafeFileName(item != null ? item.Title : null) + ".txt"
            };
            if (dlg.ShowDialog(OwnerWin()) != true) return;
            try
            {
                File.WriteAllText(dlg.FileName, text, new UTF8Encoding(true));
                SetMsg("已导出");
            }
            catch (Exception ex)
            {
                SetMsg("导出失败：" + ex.Message);
            }
        }

        private void CatImport_Click(object sender, RoutedEventArgs e)
        {
            var row = SelectedCategory();
            if (row == null) return;
            var item = VaultStore.GetByUid(row.Uid);
            if (item == null) return;
            if (item.ReadOnly)
            {
                SetMsg("已锁定，不能导入");
                return;
            }
            if (!CloseEditor()) return;
            var dlg = new OpenFileDialog { Filter = "文本|*.txt|所有文件|*.*" };
            if (dlg.ShowDialog(OwnerWin()) != true) return;
            string check;
            if (!SizeLimits.TryCheckFile(dlg.FileName, out check))
            {
                SetMsg(check);
                return;
            }
            string text;
            try
            {
                text = File.ReadAllText(dlg.FileName, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                SetMsg("读取失败：" + ex.Message);
                return;
            }
            var parsed = VaultText.ParseExport(text);
            if (parsed.Count == 0)
            {
                SetMsg("没有可导入的账号密码");
                return;
            }
            var body = VaultStore.LoadBody(row.Uid);
            if (body.Entries == null) body.Entries = new List<VaultEntry>();
            for (int i = 0; i < parsed.Count; i++)
            {
                var en = parsed[i];
                if (en == null) continue;
                en.Masked = false;
                en.AccountEnc = null;
                en.PasswordEnc = null;
                if (string.IsNullOrEmpty(en.Id)) en.Id = Guid.NewGuid().ToString("N");
                body.Entries.Add(en);
            }
            string err = VaultStore.SaveBody(item, body, null);
            if (err != null)
            {
                SetMsg(err);
                return;
            }
            SetMsg("已导入 " + parsed.Count + " 条");
            RefreshAll();
        }

        private void CatDelete_Click(object sender, RoutedEventArgs e)
        {
            var row = SelectedCategory();
            if (row == null) return;
            var item = VaultStore.GetByUid(row.Uid);
            if (item != null && item.ReadOnly && !VaultStore.IsSampleUid(item.Uid))
            {
                SetMsg("已锁定，不能删除");
                return;
            }
            if (!ConfirmHelper.Action("删除分类「" + (item != null ? item.Title : "") + "」及其全部账号？", "删除确认"))
                return;
            if (EditorOpen && DrawerEditor.CurrentUid == row.Uid)
                HideEditor();
            VaultStore.Delete(row.Uid);
            _keys.Remove(row.Uid);
            if (_filterUid == row.Uid) _filterUid = "";
            SetMsg("已删除分类");
            RefreshAll();
        }

        private bool TryCategoryPlain(out string text, out string error)
        {
            text = null;
            error = null;
            var row = SelectedCategory();
            if (row == null)
            {
                error = "请先选择分类";
                return false;
            }
            var body = VaultStore.LoadBody(row.Uid);
            if (body == null || body.Entries == null)
            {
                error = "没有可复制的账号密码";
                return false;
            }
            byte[] key = KeyOf(row.Uid);
            if (VaultText.HasMasked(body.Entries))
            {
                bool needOs = false;
                bool needLegacy = false;
                for (int i = 0; i < body.Entries.Count; i++)
                {
                    var en = body.Entries[i];
                    if (en == null || !en.Masked) continue;
                    if (VaultText.UsesLegacyCipher(en)) needLegacy = true;
                    else needOs = true;
                }
                if (needLegacy && key == null)
                {
                    if (!body.HasPassword)
                    {
                        error = "旧加密数据需要查看密码";
                        return false;
                    }
                    if (!VaultPasswordWindow.TryUnlock(OwnerWin(), body.SaltBytes(), body.Verifier, out key))
                        return false;
                    _keys[row.Uid] = key;
                }
                if (needOs && !EnsureOsUnlocked())
                    return false;
            }
            var list = new List<VaultEntry>();
            for (int i = 0; i < body.Entries.Count; i++)
            {
                VaultEntry plain;
                if (!VaultText.TryMaterialize(body.Entries[i], key, out plain, out error))
                {
                    _keys.Remove(row.Uid);
                    return false;
                }
                if (plain != null) list.Add(plain);
            }
            text = VaultText.CopyAll(list);
            if (string.IsNullOrEmpty(text))
            {
                error = "没有可复制的账号密码";
                return false;
            }
            return true;
        }

        private VaultCategoryRow SelectedCategory()
        {
            var row = CategoryList.SelectedItem as VaultCategoryRow;
            if (row == null || string.IsNullOrEmpty(row.Uid)) return null;
            return row;
        }

        private void ShowEditor()
        {
            if (DrawerHost != null) DrawerHost.Visibility = Visibility.Visible;
            if (DrawerEditor != null) DrawerEditor.Visibility = Visibility.Visible;
            if (CategoryEditor != null) CategoryEditor.Visibility = Visibility.Collapsed;
            if (DrawerTitle != null) DrawerTitle.Text = "账号";
            SetDrawerWidth(false);
        }

        private void ShowCategoryEditor()
        {
            if (DrawerHost != null) DrawerHost.Visibility = Visibility.Visible;
            if (DrawerEditor != null) DrawerEditor.Visibility = Visibility.Collapsed;
            if (CategoryEditor != null) CategoryEditor.Visibility = Visibility.Visible;
            if (DrawerTitle != null) DrawerTitle.Text = "分类";
            SetDrawerWidth(false);
        }

        private void HideEditor()
        {
            HideDrawer();
        }

        private void HideDrawer()
        {
            if (DrawerHost != null) DrawerHost.Visibility = Visibility.Collapsed;
            _drawerMax = false;
            UpdateMaxIcon();
        }

        private bool CloseEditor()
        {
            if (!EditorOpen || DrawerEditor == null) return true;
            if (DrawerEditor.IsDirty() && !DrawerEditor.AutoSaveEnabled)
            {
                var r = ConfirmHelper.Unsaved("账号有未保存的修改，是否保存？", "未保存确认");
                if (r == MessageBoxResult.Cancel) return false;
                if (r == MessageBoxResult.Yes && !DrawerEditor.FlushNow()) return false;
            }
            RememberKey();
            HideDrawer();
            return true;
        }

        private bool CloseCategoryEditor()
        {
            if (!CategoryEditorOpen || CategoryEditor == null) return true;
            if (CategoryEditor.IsDirty())
            {
                var r = ConfirmHelper.Unsaved("分类有未保存的修改，是否保存？", "未保存确认");
                if (r == MessageBoxResult.Cancel) return false;
                if (r == MessageBoxResult.Yes && !CategoryEditor.FlushNow()) return false;
            }
            HideDrawer();
            return true;
        }

        private void DrawerMask_Click(object sender, MouseButtonEventArgs e)
        {
            if (CategoryEditorOpen) CloseCategoryEditor();
            else CloseEditor();
        }

        private void DrawerMax_Click(object sender, RoutedEventArgs e)
        {
            _drawerMax = !_drawerMax;
            SetDrawerWidth(_drawerMax);
            UpdateMaxIcon();
        }

        private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_drawerMax) SetDrawerWidth(true);
        }

        private void SetDrawerWidth(bool maximized)
        {
            if (DrawerPanel == null) return;
            double avail = RootGrid != null ? RootGrid.ActualWidth : 420;
            if (maximized)
            {
                if (avail > 120) DrawerPanel.Width = avail;
            }
            else
            {
                DrawerPanel.Width = Math.Min(420, avail > 120 ? avail : 420);
            }
        }

        private void UpdateMaxIcon()
        {
            if (IconExpand != null) IconExpand.Visibility = _drawerMax ? Visibility.Collapsed : Visibility.Visible;
            if (IconRestore != null) IconRestore.Visibility = _drawerMax ? Visibility.Visible : Visibility.Collapsed;
            if (DrawerMaxBtn != null) DrawerMaxBtn.ToolTip = _drawerMax ? "还原" : "最大化";
        }

        private void RememberKey()
        {
            if (DrawerEditor == null) return;
            string uid = DrawerEditor.CurrentUid;
            byte[] key = DrawerEditor.CurrentKey;
            if (!string.IsNullOrEmpty(uid) && key != null)
                _keys[uid] = key;
        }

        private byte[] KeyOf(string uid)
        {
            if (string.IsNullOrEmpty(uid)) return null;
            byte[] key;
            if (_keys.TryGetValue(uid, out key)) return key;
            return null;
        }

        private void SetMsg(string text)
        {
            if (MsgText == null) return;
            FormHint.Apply(MsgText, text);
        }

        private Window OwnerWin()
        {
            return Window.GetWindow(this) ?? (Application.Current != null ? Application.Current.MainWindow : null);
        }

        private static T FindParent<T>(DependencyObject src) where T : DependencyObject
        {
            while (src != null && !(src is T))
            {
                try { src = VisualTreeHelper.GetParent(src); }
                catch { break; }
            }
            return src as T;
        }
    }

    public sealed class VaultCategoryRow
    {
        public string Uid { get; set; }
        public string Title { get; set; }
        public string FullTitle { get; set; }
        public bool Pinned { get; set; }
        public bool Locked { get; set; }
    }

    public sealed class VaultAccountRow
    {
        public string CategoryUid { get; set; }
        public string EntryId { get; set; }
        public string CategoryTitle { get; set; }
        public string PlatformsText { get; set; }
        public string AccountText { get; set; }
        public string Url { get; set; }
        public bool Pinned { get; set; }
        public bool Locked { get; set; }

        public static VaultAccountRow From(VaultItem item, VaultEntry e)
        {
            return new VaultAccountRow
            {
                CategoryUid = item != null ? item.Uid : "",
                EntryId = e != null ? e.Id : "",
                CategoryTitle = item != null && !string.IsNullOrWhiteSpace(item.Title) ? item.Title : VaultText.DefaultTitle,
                PlatformsText = e != null ? VaultText.FormatPlatforms(e.Platforms) : "",
                AccountText = VaultText.AccountColumn(e),
                Url = e != null ? (e.Url ?? "") : "",
                Pinned = item != null && item.Pinned,
                Locked = item != null && item.ReadOnly
            };
        }
    }
}
