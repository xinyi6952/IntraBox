namespace IntraBox.Core
{
    /// <summary>
    /// 预览第一次准备引擎时显示遮罩，引擎就绪后的再次刷新不再遮罩。
    /// 遮罩留到这次文档导航结束；中途关掉预览则撤掉。
    /// </summary>
    public sealed class PreviewLoadSignal
    {
        public bool ShowOverlay { get; private set; }
        public bool WaitingDocument { get; private set; }

        /// <summary>引擎尚未就绪时打开遮罩。已就绪则保持原样。</summary>
        public void BeginIfCold(bool engineReady)
        {
            if (!engineReady) ShowOverlay = true;
        }

        /// <summary>只有遮罩还在时，才等这次导航结束再关掉。</summary>
        public void ArmDocument()
        {
            if (ShowOverlay) WaitingDocument = true;
        }

        /// <summary>等到的那次文档到达后关掉遮罩。不是这次等待则忽略。</summary>
        public void DocumentArrived()
        {
            if (!WaitingDocument) return;
            WaitingDocument = false;
            ShowOverlay = false;
        }

        /// <summary>关掉预览，或已经改用纯文本，立刻撤遮罩。</summary>
        public void Cancel()
        {
            WaitingDocument = false;
            ShowOverlay = false;
        }
    }
}
