using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using IntraBox.Controls;
using IntraBox.Core;

namespace IntraBox.Modules.Vault
{
    public partial class VaultEditorPanel : UserControl
    {
        private bool _loading;
        private bool _dirty;
        private bool _readOnly;
        private bool _masked;
        private bool _showSecret;
        private bool _revealed;
        private string _entryId;
        private string _account = "";
        private string _password = "";
        private string _accountEnc;
        private string _passwordEnc;
        private VaultItem _item;
        private VaultBody _body;
        private byte[] _key;
        private bool _osUnlocked;
        private DispatcherTimer _saveTimer;

        public event EventHandler Saved;
        public event EventHandler CloseRequested;
        /// <summary>需要 Windows 账户验证时由宿主处理；返回 true 表示已通过。</summary>
        public Func<bool> OsUnlockHandler { get; set; }

        public VaultEditorPanel()
        {
            _loading = true;
            InitializeComponent();
            _saveTimer = new DispatcherTimer();
            _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); Persist(false, false); };
            Unloaded += (s, e) =>
            {
                if (_saveTimer != null) _saveTimer.Stop();
            };
            try
            {
                AutoSaveCheck.IsChecked = ConfigManager.Instance.Settings.VaultAutoSave;
            }
            catch
            {
                AutoSaveCheck.IsChecked = false;
            }
            _loading = false;
        }

        public string CurrentUid
        {
            get { return _item != null ? _item.Uid : null; }
        }

        public string CurrentEntryId
        {
            get { return _entryId; }
        }

        public byte[] CurrentKey
        {
            get { return _key; }
        }

        public bool AutoSaveChecked
        {
            get { return AutoSaveCheck != null && AutoSaveCheck.IsChecked == true; }
        }

        public bool AutoSaveEnabled
        {
            get { return AutoSaveChecked && !IsReadOnly; }
        }

        public bool IsReadOnly
        {
            get { return _readOnly; }
        }

        public bool IsDirty()
        {
            return _dirty;
        }

        public bool FlushNow()
        {
            return Persist(true);
        }

        public void FlushSilent()
        {
            if (_saveTimer != null) _saveTimer.Stop();
            Persist(false, false);
        }

        public void ForgetSession()
        {
            _key = null;
            _osUnlocked = false;
            _revealed = false;
            _showSecret = false;
            if (_masked)
            {
                _account = "";
                _password = "";
            }
            PushBoxes();
        }

        public void MarkOsUnlocked()
        {
            _osUnlocked = true;
            _revealed = true;
            UpdatePwdUi();
        }

        public void LoadNew(VaultItem category, byte[] sessionKey)
        {
            _loading = true;
            _entryId = Guid.NewGuid().ToString("N");
            _item = category;
            _body = category != null ? VaultStore.LoadBody(category.Uid) : VaultStore.NewEmptyBody();
            if (_body.Entries == null) _body.Entries = new List<VaultEntry>();
            _account = "";
            _password = "";
            _accountEnc = null;
            _passwordEnc = null;
            _masked = false;
            _showSecret = false;
            _key = sessionKey;
            _revealed = sessionKey != null || _osUnlocked;
            TitleBox.Text = category != null ? (category.Title ?? "") : "";
            PlatformBox.Text = "";
            UrlBox.Text = "";
            RemarkBox.Text = _body.Remark ?? "";
            _dirty = false;
            _readOnly = category != null && category.ReadOnly;
            if (ReadOnlyCheck != null) ReadOnlyCheck.IsChecked = _readOnly;
            _loading = false;
            ApplyLock();
            PushBoxes();
            UpdatePwdUi();
            UpdateSaveHint();
        }

        public void LoadEntry(VaultItem category, string entryId, byte[] sessionKey)
        {
            _loading = true;
            _item = category;
            _body = category != null ? VaultStore.LoadBody(category.Uid) : VaultStore.NewEmptyBody();
            if (_body.Entries == null) _body.Entries = new List<VaultEntry>();
            VaultEntry found = FindEntry(_body, entryId);
            if (found == null)
            {
                _loading = false;
                LoadNew(category, sessionKey);
                return;
            }
            VaultText.NormalizeEntry(found);
            _entryId = found.Id;
            _masked = found.Masked;
            _accountEnc = found.AccountEnc;
            _passwordEnc = found.PasswordEnc;
            _account = found.Account ?? "";
            _password = found.Password ?? "";
            _showSecret = false;
            _key = sessionKey;
            _revealed = sessionKey != null || (_osUnlocked && !VaultText.UsesLegacyCipher(found));
            if (_masked && _revealed)
            {
                var copy = VaultText.CopyEntry(found);
                string err;
                if (VaultText.TryReveal(copy, sessionKey, out err))
                {
                    _account = copy.Account ?? "";
                    _password = copy.Password ?? "";
                }
            }
            TitleBox.Text = category != null ? (category.Title ?? "") : "";
            PlatformBox.Text = VaultText.FormatPlatforms(found.Platforms);
            UrlBox.Text = found.Url ?? "";
            RemarkBox.Text = _body.Remark ?? "";
            _dirty = false;
            _readOnly = category != null && category.ReadOnly;
            if (ReadOnlyCheck != null) ReadOnlyCheck.IsChecked = _readOnly;
            _loading = false;
            ApplyLock();
            PushBoxes();
            UpdatePwdUi();
            UpdateSaveHint();
        }

        private void SaveCommand_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            if (_readOnly) return;
            Persist(true);
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_readOnly) return;
            Persist(true);
        }

        private void SaveClose_Click(object sender, RoutedEventArgs e)
        {
            if (_readOnly)
            {
                if (CloseRequested != null) CloseRequested(this, EventArgs.Empty);
                return;
            }
            if (!Persist(true)) return;
            if (CloseRequested != null) CloseRequested(this, EventArgs.Empty);
        }

        private void Panel_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (!_readOnly) Persist(true);
                e.Handled = true;
            }
        }

        private void Field_Changed(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            MarkDirty();
        }

        private void Account_Changed(object sender, TextChangedEventArgs e)
        {
            if (_loading || AccountBox == null || AccountBox.IsReadOnly) return;
            _account = AccountBox.Text ?? "";
            MarkDirty();
        }

        private void Password_Changed(object sender, TextChangedEventArgs e)
        {
            if (_loading || PasswordBox == null || PasswordBox.IsReadOnly) return;
            _password = PasswordBox.Text ?? "";
            MarkDirty();
        }

        private void Show_Click(object sender, RoutedEventArgs e)
        {
            if (_showSecret)
            {
                _showSecret = false;
                PushBoxes();
                return;
            }
            if (_masked && !_revealed)
            {
                if (!EnsureVerified(false)) return;
            }
            _showSecret = true;
            PushBoxes();
        }

        private void Enc_Click(object sender, RoutedEventArgs e)
        {
            if (_loading || _readOnly) return;
            bool next = EncCheck != null && EncCheck.IsChecked == true;
            if (next)
            {
                if (!EnsureVerified(true))
                {
                    SetEncChecked(false);
                    return;
                }
                PullVisible();
                _masked = true;
                SealCurrent();
                _showSecret = false;
                PushBoxes();
                MarkDirty();
                SetHint("已加密。保存后落盘为密文。");
                return;
            }
            if (_masked && !_revealed)
            {
                if (!EnsureVerified(false))
                {
                    SetEncChecked(true);
                    return;
                }
            }
            _masked = false;
            _accountEnc = null;
            _passwordEnc = null;
            _showSecret = true;
            PushBoxes();
            MarkDirty();
            SetHint("已取消加密。保存后才会把明文写回磁盘。");
        }

        private void AutoSave_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            bool on = AutoSaveChecked;
            try
            {
                ConfigManager.Instance.Settings.VaultAutoSave = on;
                ConfigManager.Instance.Save();
            }
            catch { }
            if (on && !_readOnly)
                Persist(true);
            else if (_saveTimer != null)
                _saveTimer.Stop();
            UpdateSaveHint();
        }

        private void ReadOnly_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading || _item == null) return;
            bool next = ReadOnlyCheck != null && ReadOnlyCheck.IsChecked == true;
            if (next && !_readOnly)
                Persist(true);
            _readOnly = next;
            _item.ReadOnly = _readOnly;
            VaultStore.SetReadOnly(_item.Uid, _readOnly);
            ApplyLock();
            if (_readOnly)
            {
                if (_saveTimer != null) _saveTimer.Stop();
            }
            else if (AutoSaveChecked)
                Persist(true);
            UpdateSaveHint();
            if (Saved != null) Saved(this, EventArgs.Empty);
        }

        private bool Persist(bool showOk)
        {
            return Persist(showOk, true);
        }

        private bool Persist(bool showOk, bool alertOnError)
        {
            if (_readOnly) return true;
            if (_item == null && string.IsNullOrWhiteSpace(TitleBox.Text))
            {
                Fail("请填写分类", alertOnError);
                return false;
            }
            PullVisible();
            var entry = BuildEntry();
            string valid = VaultText.ValidateEntry(entry);
            if (valid != null)
            {
                Fail(valid, alertOnError);
                return false;
            }
            string title = (TitleBox.Text ?? "").Trim();
            if (title.Length == 0)
                title = VaultStore.UniqueTitle(_item != null ? _item.Uid : null);

            VaultItem other = FindOtherByTitle(title);
            if (other != null)
                return MoveTo(other, entry, showOk, alertOnError);

            if (_item == null)
            {
                _item = VaultItem.CreateNew(title);
                VaultStore.Add(_item);
                _body = VaultStore.LoadBody(_item.Uid);
                if (_body.Entries == null) _body.Entries = new List<VaultEntry>();
            }
            _item.Title = title;
            _loading = true;
            TitleBox.Text = title;
            _loading = false;
            if (_body == null) _body = VaultStore.NewEmptyBody();
            _body.Remark = RemarkBox.Text ?? "";
            string revErr;
            if (!RevealOthers(out revErr))
            {
                Fail(revErr ?? "解密失败", alertOnError);
                return false;
            }
            Upsert(_body, entry);
            string err = VaultStore.SaveBody(_item, _body, _key);
            if (err != null)
            {
                Fail(err, alertOnError);
                return false;
            }
            _entryId = entry.Id;
            _dirty = false;
            UpdateSaveHint();
            if (showOk) SetHint("已保存");
            if (Saved != null) Saved(this, EventArgs.Empty);
            return true;
        }

        private bool MoveTo(VaultItem target, VaultEntry entry, bool showOk, bool alertOnError)
        {
            if (target.ReadOnly)
            {
                Fail("目标分类已锁定", alertOnError);
                return false;
            }
            var targetBody = VaultStore.LoadBody(target.Uid);
            if (targetBody.Entries == null) targetBody.Entries = new List<VaultEntry>();
            if (entry.Masked)
            {
                if (!EnsureVerified(false)) return false;
                string revErr;
                if (!VaultText.TryReveal(entry, _key, out revErr))
                {
                    Fail(revErr ?? "解密失败", alertOnError);
                    return false;
                }
                try
                {
                    VaultText.PackForDisk(entry, null);
                }
                catch (Exception ex)
                {
                    Fail(ex.Message, alertOnError);
                    return false;
                }
            }
            else
            {
                entry.AccountEnc = null;
                entry.PasswordEnc = null;
                VaultText.NormalizeEntry(entry);
            }
            Upsert(targetBody, entry);
            targetBody.Remark = RemarkBox.Text ?? "";
            string err = VaultStore.SaveBody(target, targetBody, null);
            if (err != null)
            {
                Fail(err, alertOnError);
                return false;
            }
            if (_item != null && _item.Uid != target.Uid)
            {
                RemoveEntry(_body, entry.Id);
                VaultStore.SaveBody(_item, _body, null);
            }
            _item = target;
            _body = targetBody;
            _key = null;
            _revealed = _osUnlocked || !_masked;
            _loading = true;
            TitleBox.Text = target.Title ?? "";
            _loading = false;
            _dirty = false;
            UpdatePwdUi();
            UpdateSaveHint();
            if (showOk) SetHint("已保存到分类「" + target.Title + "」");
            if (Saved != null) Saved(this, EventArgs.Empty);
            return true;
        }

        private VaultEntry BuildEntry()
        {
            var e = new VaultEntry
            {
                Id = string.IsNullOrEmpty(_entryId) ? Guid.NewGuid().ToString("N") : _entryId,
                Platforms = VaultText.ParsePlatforms(PlatformBox != null ? PlatformBox.Text : ""),
                Url = UrlBox != null ? UrlBox.Text : "",
                Account = _account ?? "",
                Password = _password ?? "",
                Masked = _masked,
                AccountEnc = _accountEnc,
                PasswordEnc = _passwordEnc
            };
            _entryId = e.Id;
            return e;
        }

        /// <summary>保存时其它加密行先解开再按明文重封，避免空账号覆盖密文。</summary>
        private bool RevealOthers(out string error)
        {
            error = null;
            if (_body == null || _body.Entries == null) return true;
            for (int i = 0; i < _body.Entries.Count; i++)
            {
                var row = _body.Entries[i];
                if (row == null || row.Id == _entryId || !row.Masked) continue;
                if (!VaultText.TryReveal(row, _key, out error)) return false;
            }
            return true;
        }

        private void SealCurrent()
        {
            var e = BuildEntry();
            e.Masked = true;
            VaultText.SealFields(e, null);
            _accountEnc = e.AccountEnc;
            _passwordEnc = e.PasswordEnc;
        }

        private void PullVisible()
        {
            if (AccountBox != null && !AccountBox.IsReadOnly)
                _account = AccountBox.Text ?? "";
            if (PasswordBox != null && !PasswordBox.IsReadOnly)
                _password = PasswordBox.Text ?? "";
        }

        private void PushBoxes()
        {
            _loading = true;
            bool hideAccount = _masked && !_showSecret;
            if (AccountBox != null)
            {
                AccountBox.Text = hideAccount ? "••••••••" : (_account ?? "");
                AccountBox.IsReadOnly = _readOnly || hideAccount;
            }
            if (PasswordBox != null)
            {
                PasswordBox.Text = _showSecret ? (_password ?? "") : "••••••••";
                PasswordBox.IsReadOnly = _readOnly || !_showSecret;
            }
            if (ShowBtn != null) ShowBtn.Content = _showSecret ? "隐藏" : "显示";
            SetEncChecked(_masked);
            _loading = false;
        }

        private void SetEncChecked(bool on)
        {
            _loading = true;
            if (EncCheck != null) EncCheck.IsChecked = on;
            _loading = false;
        }

        private void ApplyLock()
        {
            bool edit = !_readOnly;
            if (TitleBox != null) TitleBox.IsReadOnly = _readOnly;
            if (PlatformBox != null) PlatformBox.IsReadOnly = _readOnly;
            if (UrlBox != null) UrlBox.IsReadOnly = _readOnly;
            if (RemarkBox != null) RemarkBox.IsReadOnly = _readOnly;
            if (EncCheck != null) EncCheck.IsEnabled = edit;
            if (SaveBtn != null) SaveBtn.IsEnabled = edit;
            if (SaveCloseBtn != null) SaveCloseBtn.IsEnabled = edit;
            PushBoxes();
        }

        private bool EnsureVerified(bool forEncrypt)
        {
            if (forEncrypt)
            {
                _revealed = true;
                return true;
            }
            if (_revealed && (_osUnlocked || _key != null)) return true;

            bool legacy = (!string.IsNullOrEmpty(_accountEnc) && !VaultCrypto.IsDpapiCipher(_accountEnc))
                || (!string.IsNullOrEmpty(_passwordEnc) && !VaultCrypto.IsDpapiCipher(_passwordEnc));
            if (legacy)
                return TryMigrateLegacy();

            if (_osUnlocked) 
            {
                _revealed = true;
                return true;
            }
            if (OsUnlockHandler != null)
            {
                if (!OsUnlockHandler()) return false;
            }
            else if (!WindowsAuthHelper.TryVerifyInteractive(OwnerWin(),
                "请输入当前 Windows 登录密码，以查看加密内容。"))
            {
                return false;
            }
            _osUnlocked = true;
            _revealed = true;
            if (_masked)
            {
                var probe = new VaultEntry
                {
                    Masked = true,
                    AccountEnc = _accountEnc,
                    PasswordEnc = _passwordEnc
                };
                string err;
                if (!VaultText.TryReveal(probe, null, out err))
                {
                    AppDialog.Warn(err ?? "解密失败", "IntraBox");
                    return false;
                }
                _account = probe.Account ?? "";
                _password = probe.Password ?? "";
            }
            UpdatePwdUi();
            SetHint("已验证 Windows 账户");
            return true;
        }

        private bool TryMigrateLegacy()
        {
            if (_body == null || !_body.HasPassword)
            {
                SetHint("旧加密数据缺少查看密码，无法解密");
                return false;
            }
            byte[] key;
            if (!VaultPasswordWindow.TryUnlock(OwnerWin(), _body.SaltBytes(), _body.Verifier, out key))
                return false;
            if (_body.Entries != null)
            {
                for (int i = 0; i < _body.Entries.Count; i++)
                {
                    string err;
                    if (!VaultText.TryReveal(_body.Entries[i], key, out err))
                    {
                        AppDialog.Warn(err ?? "解密失败", "IntraBox");
                        return false;
                    }
                    if (_body.Entries[i] != null && _body.Entries[i].Masked)
                        VaultText.SealFields(_body.Entries[i], null);
                }
            }
            if (_masked)
            {
                var probe = new VaultEntry
                {
                    Masked = true,
                    AccountEnc = _accountEnc,
                    PasswordEnc = _passwordEnc
                };
                string err2;
                if (VaultText.TryReveal(probe, key, out err2))
                {
                    _account = probe.Account ?? "";
                    _password = probe.Password ?? "";
                    SealCurrent();
                }
            }
            _body.Salt = null;
            _body.Verifier = null;
            _key = null;
            _osUnlocked = true;
            _revealed = true;
            UpdatePwdUi();
            MarkDirty();
            SetHint("已迁到 Windows 账户加密");
            return true;
        }

        private void MarkDirty()
        {
            if (_readOnly || _loading) return;
            _dirty = true;
            UpdateSaveHint();
            if (!AutoSaveEnabled) return;
            _saveTimer.Stop();
            _saveTimer.Interval = TimeSpan.FromMilliseconds(AppSettings.CurrentHistoryPersistDelayMs());
            _saveTimer.Start();
        }

        private void UpdatePwdUi()
        {
            if (LockHint == null) return;
            bool legacy = _body != null && _body.HasPassword;
            if (legacy && !_revealed)
                LockHint.Text = "本分类仍有旧查看密码加密的数据；首次显示时会解锁并迁到 Windows 账户加密。";
            else if (_masked && !_revealed)
                LockHint.Text = "已加密。显示或复制前需验证当前 Windows 登录密码。密文绑定本机用户，换账户无法解密。";
            else if (_masked && _revealed)
                LockHint.Text = "已验证。显示只在这次打开账号备忘期间有效。";
            else
                LockHint.Text = "未加密的账号明文保存。显示密码不会写盘。勾选加密后用本机 Windows 账户保护。";
        }

        private void UpdateSaveHint()
        {
            if (SaveHint == null) return;
            if (_readOnly) SaveHint.Text = "锁定";
            else SaveHint.Text = _dirty ? "未保存" : "已保存";
        }

        private void SetHint(string text)
        {
            if (LockHint != null && !string.IsNullOrEmpty(text))
                FormHint.Apply(LockHint, text);
        }

        private void Fail(string text, bool alert)
        {
            SetHint(text);
            if (alert)
                AppDialog.Warn(text, "IntraBox");
        }

        private VaultItem FindOtherByTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            var items = VaultStore.Snapshot();
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it == null) continue;
                if (_item != null && it.Uid == _item.Uid) continue;
                if (string.Equals((it.Title ?? "").Trim(), title.Trim(), StringComparison.CurrentCultureIgnoreCase))
                    return it;
            }
            return null;
        }

        private static VaultEntry FindEntry(VaultBody body, string id)
        {
            if (body == null || body.Entries == null || string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < body.Entries.Count; i++)
            {
                var e = body.Entries[i];
                if (e != null && e.Id == id) return e;
            }
            return null;
        }

        private static void Upsert(VaultBody body, VaultEntry entry)
        {
            if (body.Entries == null) body.Entries = new List<VaultEntry>();
            for (int i = 0; i < body.Entries.Count; i++)
            {
                if (body.Entries[i] != null && body.Entries[i].Id == entry.Id)
                {
                    body.Entries[i] = entry;
                    return;
                }
            }
            body.Entries.Add(entry);
        }

        private static void RemoveEntry(VaultBody body, string id)
        {
            if (body == null || body.Entries == null) return;
            for (int i = body.Entries.Count - 1; i >= 0; i--)
            {
                if (body.Entries[i] != null && body.Entries[i].Id == id)
                    body.Entries.RemoveAt(i);
            }
        }

        private Window OwnerWin()
        {
            return Window.GetWindow(this) ?? (Application.Current != null ? Application.Current.MainWindow : null);
        }
    }
}
