using Microsoft.VisualStudio.TestTools.UnitTesting;
using IntraBox.Core;

namespace IntraBox.Tests
{
    [TestClass]
    public class PreviewLoadSignalTests
    {
        [TestMethod]
        public void 引擎未就绪_要遮罩_就绪后的刷新不遮罩()
        {
            var cold = new PreviewLoadSignal();
            cold.BeginIfCold(false);
            Assert.IsTrue(cold.ShowOverlay);

            var warm = new PreviewLoadSignal();
            warm.BeginIfCold(true);
            Assert.IsFalse(warm.ShowOverlay);
        }

        [TestMethod]
        public void 文档到达才关掉_无关的导航不关()
        {
            var s = new PreviewLoadSignal();
            s.BeginIfCold(false);
            s.DocumentArrived();
            Assert.IsTrue(s.ShowOverlay);

            s.ArmDocument();
            s.DocumentArrived();
            Assert.IsFalse(s.ShowOverlay);
            Assert.IsFalse(s.WaitingDocument);
        }

        [TestMethod]
        public void 引擎已就绪时不把后续导航当成等待()
        {
            var s = new PreviewLoadSignal();
            s.BeginIfCold(true);
            s.ArmDocument();
            s.DocumentArrived();
            Assert.IsFalse(s.ShowOverlay);
            Assert.IsFalse(s.WaitingDocument);
        }

        [TestMethod]
        public void 中途取消_遮罩撤掉且迟到的文档不再打开()
        {
            var s = new PreviewLoadSignal();
            s.BeginIfCold(false);
            s.ArmDocument();
            s.Cancel();
            Assert.IsFalse(s.ShowOverlay);
            s.DocumentArrived();
            Assert.IsFalse(s.ShowOverlay);
        }

        [TestMethod]
        public void 等待过程中再次冷启动_遮罩保持到新文档()
        {
            var s = new PreviewLoadSignal();
            s.BeginIfCold(false);
            s.ArmDocument();
            s.BeginIfCold(false);
            Assert.IsTrue(s.ShowOverlay);
            s.DocumentArrived();
            Assert.IsFalse(s.ShowOverlay);
        }
    }
}
