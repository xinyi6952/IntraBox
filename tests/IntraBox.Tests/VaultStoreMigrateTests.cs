using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IntraBox.Core;
using IntraBox.Modules.Vault;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace IntraBox.Tests
{
    [TestClass]
    public class VaultStoreMigrateTests
    {
        [TestMethod]
        public void Load_Version1索引_保留用户分类并升到当前Version()
        {
            string prevRoot = DataPaths.Root;
            string temp = Path.Combine(Path.GetTempPath(), "IntraBoxVaultMigrate_" + Guid.NewGuid().ToString("N"));
            string userUid = Guid.NewGuid().ToString("N");
            try
            {
                Directory.CreateDirectory(temp);
                DataPaths.SetRootInMemoryOnly(temp);

                string vaultDir = Path.Combine(temp, "vault");
                Directory.CreateDirectory(vaultDir);
                string userDir = Path.Combine(vaultDir, userUid);
                Directory.CreateDirectory(userDir);

                var body = new VaultBody
                {
                    Version = 1,
                    Remark = "用户分类",
                    Entries = new List<VaultEntry>
                    {
                        new VaultEntry
                        {
                            Id = Guid.NewGuid().ToString("N"),
                            Platforms = new List<string> { "GitLab" },
                            Account = "alice",
                            Password = "secret",
                            Masked = false
                        }
                    }
                };
                File.WriteAllText(
                    Path.Combine(userDir, "body.json"),
                    JsonConvert.SerializeObject(body, Formatting.Indented),
                    System.Text.Encoding.UTF8);

                var index = new VaultIndexFile
                {
                    Version = 1,
                    SampleSeeded = true,
                    Items = new List<VaultItem>
                    {
                        new VaultItem
                        {
                            Uid = userUid,
                            Title = "我的工作账号",
                            CreatedAt = DateTime.Now.AddDays(-10),
                            UpdatedAt = DateTime.Now.AddDays(-1),
                            EntryCount = 1
                        }
                    }
                };
                File.WriteAllText(
                    Path.Combine(vaultDir, "index.json"),
                    JsonConvert.SerializeObject(index, Formatting.Indented),
                    System.Text.Encoding.UTF8);

                VaultStore.Reload();

                var snap = VaultStore.Snapshot();
                Assert.IsTrue(snap.Any(x => x != null && x.Uid == userUid), "用户分类必须保留");
                Assert.IsTrue(Directory.Exists(userDir), "用户分类目录不得删除");
                Assert.IsTrue(File.Exists(Path.Combine(userDir, "body.json")), "body.json 须仍在");

                string indexJson = File.ReadAllText(Path.Combine(vaultDir, "index.json"), System.Text.Encoding.UTF8);
                var rewritten = JsonConvert.DeserializeObject<VaultIndexFile>(indexJson);
                Assert.IsNotNull(rewritten);
                Assert.AreEqual(VaultStore.IndexVersion, rewritten.Version);
                Assert.IsTrue(rewritten.Items != null && rewritten.Items.Any(x => x != null && x.Uid == userUid));

                var loadedBody = VaultStore.LoadBody(userUid);
                Assert.IsNotNull(loadedBody);
                Assert.IsNotNull(loadedBody.Entries);
                Assert.AreEqual(1, loadedBody.Entries.Count);
                Assert.AreEqual("alice", loadedBody.Entries[0].Account);
            }
            finally
            {
                try { DataPaths.SetRootInMemoryOnly(prevRoot); }
                catch { }
                try { VaultStore.Reload(); }
                catch { }
                try
                {
                    if (Directory.Exists(temp))
                        Directory.Delete(temp, true);
                }
                catch { }
            }
        }

        [TestMethod]
        public void Delete_删除示例分类后_Reload不再重播()
        {
            string prevRoot = DataPaths.Root;
            string temp = Path.Combine(Path.GetTempPath(), "IntraBoxVaultSampleDel_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(temp);
                DataPaths.SetRootInMemoryOnly(temp);

                VaultStore.Reload();  // 首次加载，播种两个示例
                var snap = VaultStore.Snapshot();
                var sample = snap.FirstOrDefault(x => x != null && VaultStore.IsSampleUid(x.Uid));
                Assert.IsNotNull(sample, "首次应播种示例");

                string sampleUid = sample.Uid;
                VaultStore.Delete(sampleUid);  // 用户删除示例分类
                VaultStore.Flush();            // 强制落盘

                VaultStore.Reload();           // 模拟重启
                var after = VaultStore.Snapshot();
                Assert.IsFalse(after.Any(x => x != null && x.Uid == sampleUid),
                    "删除示例后重启不应重新播回");
            }
            finally
            {
                try { DataPaths.SetRootInMemoryOnly(prevRoot); } catch { }
                try { VaultStore.Reload(); } catch { }
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        }
    }
}
