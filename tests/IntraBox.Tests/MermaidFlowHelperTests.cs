using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using IntraBox.Core;

namespace IntraBox.Tests
{
    [TestClass]
    public class MermaidFlowHelperTests
    {
        [TestMethod]
        public void TryToSvg_flowchart含中文菱形与边文字()
        {
            string src =
                "flowchart TD\n" +
                "    A[开始] --> B{是否超时}\n" +
                "    B -->|是| C[查日志]\n" +
                "    B -->|否| D[结束]\n" +
                "    C --> D\n";
            string svg;
            Assert.IsTrue(MermaidFlowHelper.TryToSvg(src, out svg));
            StringAssert.Contains(svg, "<svg");
            StringAssert.Contains(svg, "padding-bottom:");
            Assert.IsFalse(svg.Contains("overflow:auto"));
            StringAssert.Contains(svg, "开始");
            StringAssert.Contains(svg, "是否超时");
            StringAssert.Contains(svg, "查日志");
            StringAssert.Contains(svg, ">是<");
        }

        [TestMethod]
        public void TryToSvg_graph_LR()
        {
            string svg;
            Assert.IsTrue(MermaidFlowHelper.TryToSvg("graph LR\nA[甲] --> B[乙]\n", out svg));
            StringAssert.Contains(svg, "甲");
            StringAssert.Contains(svg, "乙");
        }

        [TestMethod]
        public void TryToSvg_边上文字用双横线()
        {
            string svg;
            Assert.IsTrue(MermaidFlowHelper.TryToSvg("flowchart LR\nA -- 通过 --> B\n", out svg));
            StringAssert.Contains(svg, "通过");
        }

        [TestMethod]
        public void TryToSvg_回边不把层次撑开且走折线()
        {
            string src =
                "flowchart TD\n" +
                "S([收到支付回调]) --> A{签名是否通过}\n" +
                "A -->|否| R1[记安全日志]\n" +
                "R1 --> Z([结束])\n" +
                "A -->|是| B{订单是否存在}\n" +
                "B -->|否| R2[回查订单中心]\n" +
                "R2 --> B2([补查成功])\n" +
                "B2 -->|否| R3[进入人工队列]\n" +
                "R3 --> Z\n" +
                "B2 -->|是| C\n" +
                "B -->|是| C{金额是否一致}\n" +
                "C -->|否| R4[标记异常单]\n" +
                "R4 --> Z\n" +
                "C -->|是| D[更新订单为已支付]\n" +
                "D --> E{是否需要通知下游}\n" +
                "E -->|否| Z\n" +
                "E -->|是| F[投递回调消息]\n" +
                "F --> G{下游是否确认}\n" +
                "G -->|超时| H[按策略重试]\n" +
                "H --> G\n" +
                "G -->|失败| R5[写入失败清单]\n" +
                "R5 --> Z\n" +
                "G -->|成功| I((完成))\n" +
                "I --> Z\n";
            string svg;
            Assert.IsTrue(MermaidFlowHelper.TryToSvg(src, out svg));
            StringAssert.Contains(svg, "<path");
            StringAssert.Contains(svg, "收到支付回调");
            StringAssert.Contains(svg, ">是<");
            StringAssert.Contains(svg, ">否<");
            StringAssert.Contains(svg, "按策略重试");
            StringAssert.Contains(svg, "完成");
            int h = ViewBoxHeight(svg);
            Assert.IsTrue(h > 200 && h < 4000, "height=" + h);
            int ax, ay, bx, by;
            Assert.IsTrue(TryTextPos(svg, "收到支付回调", out ax, out ay));
            Assert.IsTrue(TryTextPos(svg, "结束", out bx, out by));
            Assert.IsTrue(ay < by, "startY=" + ay + " endY=" + by);
        }

        [TestMethod]
        public void TryToSvg_TD自上而下_LR从左到右()
        {
            string svg;
            int ax, ay, bx, by;
            Assert.IsTrue(MermaidFlowHelper.TryToSvg("flowchart TD\nA[上] --> B[下]\n", out svg));
            Assert.IsTrue(TryTextPos(svg, "上", out ax, out ay));
            Assert.IsTrue(TryTextPos(svg, "下", out bx, out by));
            Assert.IsTrue(ay < by, "ay=" + ay + " by=" + by);

            Assert.IsTrue(MermaidFlowHelper.TryToSvg("flowchart LR\nA[左] --> B[右]\n", out svg));
            Assert.IsTrue(TryTextPos(svg, "左", out ax, out ay));
            Assert.IsTrue(TryTextPos(svg, "右", out bx, out by));
            Assert.IsTrue(ax < bx, "ax=" + ax + " bx=" + bx);
        }

        private static bool TryTextPos(string svg, string label, out int x, out int y)
        {
            x = 0;
            y = 0;
            string token = ">" + label + "</text>";
            int i = svg.IndexOf(token, StringComparison.Ordinal);
            if (i < 0) return false;
            int text = svg.LastIndexOf("<text ", i, StringComparison.Ordinal);
            if (text < 0) return false;
            string tag = svg.Substring(text, i - text);
            return Attr(tag, "x", out x) && Attr(tag, "y", out y);
        }

        private static bool Attr(string tag, string name, out int value)
        {
            value = 0;
            string key = name + "=\"";
            int i = tag.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return false;
            i += key.Length;
            int end = tag.IndexOf('"', i);
            if (end < 0) return false;
            return int.TryParse(tag.Substring(i, end - i), out value);
        }

        private static int ViewBoxHeight(string svg)
        {
            const string mark = "viewBox=\"0 0 ";
            int i = svg.IndexOf(mark, StringComparison.Ordinal);
            if (i < 0) return -1;
            int start = i + mark.Length;
            int space = svg.IndexOf(' ', start);
            int end = svg.IndexOf('"', space + 1);
            if (space < 0 || end < 0) return -1;
            int h;
            if (!int.TryParse(svg.Substring(space + 1, end - space - 1), out h)) return -1;
            return h;
        }

        [TestMethod]
        public void TryToSvg_sequence仍拒绝()
        {
            string svg;
            Assert.IsFalse(MermaidFlowHelper.TryToSvg("sequenceDiagram\nAlice->>Bob: hi\n", out svg));
        }

        [TestMethod]
        public void ReplaceFenced_div点mermaid也能画图()
        {
            string html =
                "<div class=\"mermaid\">flowchart TD\n" +
                "S([收到支付回调]) --&gt; A{签名是否通过}\n" +
                "A --&gt;|否| R1[记安全日志]\n" +
                "R1 --&gt; Z([结束])\n" +
                "I((完成)) --&gt; Z\n" +
                "</div>";
            string done = MermaidFlowHelper.ReplaceFenced(html);
            StringAssert.Contains(done, "<svg");
            StringAssert.Contains(done, "收到支付回调");
            StringAssert.Contains(done, "签名是否通过");
            StringAssert.Contains(done, "完成");
            Assert.IsFalse(done.Contains("class=\"mermaid\""));
        }

        [TestMethod]
        public void ReplaceFenced_解码箭头并换成svg_其它代码不动()
        {
            string html =
                "<pre><code class=\"language-mermaid\">flowchart TD\nA--&gt;B</code></pre>" +
                "<pre><code class=\"language-mermaid\">sequenceDiagram\nA-&gt;&gt;B: x</code></pre>";
            string done = MermaidFlowHelper.ReplaceFenced(html);
            StringAssert.Contains(done, "<svg");
            StringAssert.Contains(done, "sequenceDiagram");
            Assert.IsFalse(done.Contains("A--&gt;B"));
        }
    }
}
