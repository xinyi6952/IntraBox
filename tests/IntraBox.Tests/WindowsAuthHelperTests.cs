using System;
using IntraBox.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace IntraBox.Tests
{
    [TestClass]
    public class WindowsAuthHelperTests
    {
        [TestMethod]
        public void DomainsToTry_本机账户含点号()
        {
            string[] domains = WindowsAuthHelper.DomainsToTry();
            Assert.IsTrue(domains.Length >= 1);
            string machine = Environment.MachineName ?? "";
            string userDomain = Environment.UserDomainName ?? "";
            bool isDomain = !string.IsNullOrEmpty(userDomain)
                && !string.Equals(userDomain, machine, StringComparison.OrdinalIgnoreCase);
            if (!isDomain)
            {
                Assert.AreEqual(".", domains[0]);
            }
            else
            {
                Assert.AreEqual(userDomain, domains[0]);
            }
        }

        [TestMethod]
        public void CurrentAccountDisplay_非空()
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(WindowsAuthHelper.CurrentAccountDisplay()));
        }

        [TestMethod]
        public void IsPasswordUnset_可调用不抛()
        {
            // 结果依赖本机账户，只保证探测逻辑可跑通。
            WindowsAuthHelper.IsPasswordUnset();
        }

        [TestMethod]
        public void CollectLogonIdentities_至少含本机用户()
        {
            var users = new System.Collections.Generic.List<string>();
            var domains = new System.Collections.Generic.List<string>();
            WindowsAuthHelper.CollectLogonIdentities(users, domains);
            Assert.IsTrue(users.Count >= 1);
            Assert.AreEqual(users.Count, domains.Count);
            Assert.AreEqual(Environment.UserName, users[0]);
        }

        [TestMethod]
        public void IsCloudApSession_可调用不抛()
        {
            // 结果依赖本机登录方式，只保证可探测。
            WindowsAuthHelper.IsCloudApSession();
        }

    }
}
