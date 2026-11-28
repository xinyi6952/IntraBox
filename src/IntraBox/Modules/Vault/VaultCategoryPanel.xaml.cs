using System;
using System.Windows;
using System.Windows.Controls;
using IntraBox.Core;

namespace IntraBox.Modules.Vault
{
    public partial class VaultCategoryPanel : UserControl
    {
        private bool _loading;
        private bool _dirty;
        private bool _isNew;
        private VaultItem _item;

        public event EventHandler Saved;
        public event EventHandler CloseRequested;

        public VaultCategoryPanel()
        {
            InitializeComponent();
        }

        public string CurrentUid
        {
            get { return _item != null ? _item.Uid : null; }
        }

        public bool IsDirty()
        {
            return _dirty;
        }

        public void LoadNew()
        {
            _loading = true;
            _isNew = true;
            _item = null;
            TitleBox.Text = "";
            RemarkBox.Text = "";
            HintText.Text = "填写分类名称后保存。也可稍后在账号里改分类名。";
            _dirty = false;
            _loading = false;
            UpdateHint();
            TitleBox.Focus();
        }

        public void LoadItem(VaultItem item)
        {
            _loading = true;
            _isNew = false;
            _item = item;
            TitleBox.Text = item != null ? (item.Title ?? "") : "";
            var body = item != null ? VaultStore.LoadBody(item.Uid) : null;
            RemarkBox.Text = body != null ? (body.Remark ?? "") : "";
            if (VaultStore.IsSampleUid(item != null ? item.Uid : null))
            {
                HintText.Text = "示例分类不可修改，可以删除。";
                TitleBox.IsReadOnly = true;
                RemarkBox.IsReadOnly = true;
                SaveBtn.IsEnabled = false;
                SaveCloseBtn.IsEnabled = false;
            }
            else
            {
                HintText.Text = "";
                TitleBox.IsReadOnly = false;
                RemarkBox.IsReadOnly = false;
                SaveBtn.IsEnabled = true;
                SaveCloseBtn.IsEnabled = true;
            }
            _dirty = false;
            _loading = false;
            UpdateHint();
        }

        public bool FlushNow()
        {
            return Persist(true);
        }

        private void Field_Changed(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            _dirty = true;
            UpdateHint();
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            Persist(true);
        }

        private void SaveClose_Click(object sender, RoutedEventArgs e)
        {
            if (!Persist(true)) return;
            if (CloseRequested != null) CloseRequested(this, EventArgs.Empty);
        }

        private bool Persist(bool showOk)
        {
            if (_item != null && VaultStore.IsSampleUid(_item.Uid))
            {
                FormHint.Apply(HintText, "示例不可修改", true);
                return false;
            }
            string title = (TitleBox.Text ?? "").Trim();
            if (title.Length == 0)
            {
                FormHint.Apply(HintText, "请填写分类名称", true);
                return false;
            }
            if (_isNew || _item == null)
            {
                _item = VaultItem.CreateNew(VaultStore.UniqueTitleFrom(title, null));
                VaultStore.Add(_item);
                _isNew = false;
            }
            else
            {
                _item.Title = VaultStore.UniqueTitleFrom(title, _item.Uid);
                _loading = true;
                TitleBox.Text = _item.Title;
                _loading = false;
            }
            var body = VaultStore.LoadBody(_item.Uid);
            if (body == null) body = VaultStore.NewEmptyBody();
            body.Remark = RemarkBox.Text ?? "";
            string err = VaultStore.SaveBody(_item, body, null);
            if (err != null)
            {
                FormHint.Apply(HintText, err, true);
                return false;
            }
            VaultStore.UpsertMeta(_item);
            _dirty = false;
            UpdateHint();
            if (showOk) FormHint.Apply(HintText, "已保存");
            if (Saved != null) Saved(this, EventArgs.Empty);
            return true;
        }

        private void UpdateHint()
        {
            if (SaveHint == null) return;
            SaveHint.Text = _dirty ? "未保存" : "已保存";
        }
    }
}
