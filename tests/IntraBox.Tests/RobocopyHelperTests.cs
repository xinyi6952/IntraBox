using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using IntraBox.Core;

namespace IntraBox.Tests
{
    [TestClass]
    public class RobocopyHelperTests
    {
        [TestMethod]
        public void BuildArguments_默认目录拷贝含E与MT()
        {
            var opt = RobocopyOptions.CreateDefault();
            opt.MultiThreadCount = 16;
            string args = RobocopyHelper.BuildArguments(@"D:\src", @"E:\dst", null, opt, @"C:\log\a.log");
            StringAssert.Contains(args, @"D:\src");
            StringAssert.Contains(args, @"E:\dst");
            StringAssert.Contains(args, " /E");
            StringAssert.Contains(args, " /MT:16");
            StringAssert.Contains(args, " /R:1");
            StringAssert.Contains(args, " /W:1");
            StringAssert.Contains(args, " /NP");
            StringAssert.Contains(args, @" /UNILOG:C:\log\a.log");
        }

        [TestMethod]
        public void BuildArguments_单文件不加E()
        {
            var opt = RobocopyOptions.CreateDefault();
            string args = RobocopyHelper.BuildArguments(@"D:\src", @"E:\dst", "a.txt", opt, null);
            StringAssert.Contains(args, "a.txt");
            Assert.IsFalse(args.Contains(" /E"), args);
            Assert.IsFalse(args.Contains(" /MIR"), args);
        }

        [TestMethod]
        public void BuildArguments_镜像用MIR()
        {
            var opt = RobocopyOptions.CreateDefault();
            opt.Mirror = true;
            string args = RobocopyHelper.BuildArguments(@"D:\src", @"E:\dst", null, opt, null);
            StringAssert.Contains(args, " /MIR");
            Assert.IsFalse(args.Contains(" /E"), args);
        }

        [TestMethod]
        public void QuoteArg_含空格加引号()
        {
            Assert.AreEqual(@"""C:\Program Files""", RobocopyHelper.QuoteArg(@"C:\Program Files"));
            Assert.AreEqual(@"C:\tmp", RobocopyHelper.QuoteArg(@"C:\tmp"));
        }

        [TestMethod]
        public void DescribeExitCode_与IsSuccessful()
        {
            Assert.IsTrue(RobocopyHelper.IsSuccessful(0));
            Assert.IsTrue(RobocopyHelper.IsSuccessful(1));
            Assert.IsTrue(RobocopyHelper.IsSuccessful(3));
            Assert.IsFalse(RobocopyHelper.IsSuccessful(8));
            Assert.IsFalse(RobocopyHelper.IsSuccessful(16));
            StringAssert.Contains(RobocopyHelper.DescribeExitCode(1), "有文件被复制");
            StringAssert.Contains(RobocopyHelper.DescribeExitCode(8), "失败");
        }

        [TestMethod]
        public void ParseFailures_提取ERROR与下一行()
        {
            string log =
                "ERROR 5 (0x00000005) Copying File C:\\work\\a.txt\r\n" +
                "Access is denied.\r\n" +
                "其他行\r\n" +
                "ERROR 32 (0x00000020) Copying File D:\\b.bin\r\n" +
                "The process cannot access the file\r\n";
            List<RobocopyFailure> fails = RobocopyHelper.ParseFailures(log);
            Assert.AreEqual(2, fails.Count);
            Assert.AreEqual("5", fails[0].ErrorCode);
            StringAssert.Contains(fails[0].Path, "a.txt");
            StringAssert.Contains(fails[0].Reason, "Access is denied");
            Assert.AreEqual("32", fails[1].ErrorCode);
            StringAssert.Contains(fails[1].Path, "b.bin");
        }

        [TestMethod]
        public void IsForbiddenSourceDest_互为祖先或同路径禁止_兄弟允许()
        {
            string root = Path.Combine(Path.GetTempPath(), "IntraBoxRcPath_" + Guid.NewGuid().ToString("N"));
            string src = Path.Combine(root, "src");
            string child = Path.Combine(src, "child");
            string sibling = Path.Combine(root, "other");
            Directory.CreateDirectory(child);
            Directory.CreateDirectory(sibling);
            try
            {
                Assert.IsTrue(RobocopyHelper.IsForbiddenSourceDest(src, child));
                Assert.IsTrue(RobocopyHelper.IsForbiddenSourceDest(child, src));
                Assert.IsTrue(RobocopyHelper.IsForbiddenSourceDest(src, src));
                Assert.IsTrue(RobocopyHelper.IsForbiddenSourceDest(src + "\\", src));
                Assert.IsTrue(RobocopyHelper.IsForbiddenSourceDest(src.ToLowerInvariant(), src.ToUpperInvariant()));
                Assert.IsFalse(RobocopyHelper.IsForbiddenSourceDest(src, sibling));

                string reason;
                Assert.IsTrue(RobocopyHelper.IsForbiddenSourceDest(src, child, out reason));
                StringAssert.Contains(reason, "目标目录位于源目录之下");
                Assert.IsTrue(RobocopyHelper.IsForbiddenSourceDest(child, src, out reason));
                StringAssert.Contains(reason, "源目录位于目标目录之下");
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        [TestMethod]
        public void SuggestMultiThreadCount_按逻辑处理器夹在2到32()
        {
            Assert.AreEqual(2, RobocopyHelper.SuggestMultiThreadCount(0));
            Assert.AreEqual(2, RobocopyHelper.SuggestMultiThreadCount(1));
            Assert.AreEqual(8, RobocopyHelper.SuggestMultiThreadCount(8));
            Assert.AreEqual(16, RobocopyHelper.SuggestMultiThreadCount(16));
            Assert.AreEqual(32, RobocopyHelper.SuggestMultiThreadCount(64));
            int live = RobocopyHelper.SuggestMultiThreadCount();
            Assert.IsTrue(live >= 2 && live <= 32);
            Assert.AreEqual(live, RobocopyOptions.CreateDefault().MultiThreadCount);
        }

        [TestMethod]
        public void ResolveItemPaths_目录与文件()
        {
            string s, d, f;
            RobocopyHelper.ResolveItemPaths(@"D:\src", @"E:\dst", "docs", true, out s, out d, out f);
            Assert.AreEqual(@"D:\src\docs", s);
            Assert.AreEqual(@"E:\dst\docs", d);
            Assert.IsNull(f);

            RobocopyHelper.ResolveItemPaths(@"D:\src", @"E:\dst", "a.txt", false, out s, out d, out f);
            Assert.AreEqual(@"D:\src", s);
            Assert.AreEqual(@"E:\dst", d);
            Assert.AreEqual("a.txt", f);
        }
    }
}
