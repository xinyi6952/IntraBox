using IntraBox.Modules.Launcher;
using IntraBox.Modules.Vault;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace IntraBox.Tests
{
    [TestClass]
    public class LauncherVaultCatalogTests
    {
        [TestMethod]
        public void IncludeVaultEntry_Masked不进目录_明文可进()
        {
            var plain = new VaultEntry
            {
                Account = "alice",
                Password = "pw",
                Masked = false
            };
            var masked = new VaultEntry
            {
                Account = "hidden",
                Password = "pw",
                Masked = true,
                AccountEnc = "x",
                PasswordEnc = "y"
            };
            Assert.IsTrue(LauncherCatalog.IncludeVaultEntry(plain));
            Assert.IsFalse(LauncherCatalog.IncludeVaultEntry(masked));
            Assert.IsFalse(LauncherCatalog.IncludeVaultEntry(null));
        }
    }
}
