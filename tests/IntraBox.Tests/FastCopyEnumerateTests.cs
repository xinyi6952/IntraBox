using System;
using System.IO;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using IntraBox.Core;

namespace IntraBox.Tests
{
    [TestClass]
    public class FastCopyEnumerateTests
    {
        [TestMethod]
        public void EnumerateTopLevel_含子目录与文件()
        {
            string root = Path.Combine(Path.GetTempPath(), "IntraBoxFastCopy_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "sub"));
                File.WriteAllText(Path.Combine(root, "a.txt"), "hi");
                int skipped;
                var list = RobocopyHelper.EnumerateTopLevel(root, CancellationToken.None, out skipped);
                Assert.AreEqual(0, skipped);
                Assert.AreEqual(2, list.Count);
                Assert.IsTrue(list[0].IsDirectory);
                Assert.AreEqual("sub", list[0].Name);
                Assert.IsFalse(list[1].IsDirectory);
                Assert.AreEqual("a.txt", list[1].Name);
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }
    }
}
