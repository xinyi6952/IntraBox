using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Msagl.Core.Geometry;
using Microsoft.Msagl.Core.Geometry.Curves;
using Microsoft.Msagl.Core.Layout;
using Microsoft.Msagl.Layout.Layered;

namespace IntraBox.Core
{
    /// <summary>
    /// 把 Markdown 里的 mermaid flowchart/graph 画成内联 SVG。
    /// 位置用 MSAGL 的 Sugiyama 布局计算（与 Graphviz、旧版 mermaid 同一类），不跑 mermaid.js。
    /// IE 与 Edge 预览都能显示。sequence 等其它图不改，仍留原文。
    /// </summary>
    public static class MermaidFlowHelper
    {
        private static int _svgSeq;

        private static int NextSvgSeq()
        {
            _svgSeq++;
            if (_svgSeq < 1) _svgSeq = 1;
            return _svgSeq;
        }

        private static readonly Regex Fence = new Regex(
            "<pre><code class=\"(?<cls>[^\"]*language-(?:mermaid|flowchart)[^\"]*)\">(?<body>[\\s\\S]*?)</code></pre>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // UseAdvancedExtensions 会把 ```mermaid 收成 <div class="mermaid">，不是 pre/code。
        private static readonly Regex DiagramDiv = new Regex(
            "<div\\b[^>]*\\bclass=\"[^\"]*\\bmermaid\\b[^\"]*\"[^>]*>(?<body>[\\s\\S]*?)</div>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string ReplaceFenced(string html)
        {
            if (string.IsNullOrEmpty(html)) return html;
            html = DiagramDiv.Replace(html, ReplaceMatch);
            html = Fence.Replace(html, ReplaceMatch);
            return html;
        }

        private static string ReplaceMatch(Match m)
        {
            string raw = WebUtility.HtmlDecode(m.Groups["body"].Value ?? "");
            raw = raw.Replace("\r\n", "\n").Replace('\r', '\n');
            string svg;
            if (!TryToSvg(raw, out svg)) return m.Value;
            return svg;
        }

        public static bool TryToSvg(string source, out string svg)
        {
            svg = null;
            FlowGraph g;
            if (!TryParse(source, out g)) return false;
            svg = LayoutSvg(g);
            return !string.IsNullOrEmpty(svg);
        }

        private static bool TryParse(string source, out FlowGraph g)
        {
            g = null;
            if (string.IsNullOrWhiteSpace(source)) return false;
            string[] lines = source.Split('\n');
            string dir = null;
            var nodes = new Dictionary<string, FlowNode>(StringComparer.Ordinal);
            var edges = new List<FlowEdge>();
            var order = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = (lines[i] ?? "").Trim();
                if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal)) continue;
                if (IsSkipLine(line)) continue;
                string headDir;
                if (TryDirection(line, out headDir))
                {
                    if (dir == null) dir = headDir;
                    continue;
                }
                if (dir == null) return false;
                ParseStatement(line, nodes, order, edges);
            }
            if (dir == null || nodes.Count == 0 || edges.Count == 0) return false;
            g = new FlowGraph();
            g.Direction = dir;
            g.Nodes = nodes;
            g.Order = order;
            g.Edges = edges;
            return true;
        }

        private static bool IsSkipLine(string line)
        {
            if (line.StartsWith("subgraph", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(line, "end", StringComparison.OrdinalIgnoreCase)) return true;
            if (line.StartsWith("classDef", StringComparison.OrdinalIgnoreCase)) return true;
            if (line.StartsWith("class ", StringComparison.OrdinalIgnoreCase)) return true;
            if (line.StartsWith("style ", StringComparison.OrdinalIgnoreCase)) return true;
            if (line.StartsWith("click ", StringComparison.OrdinalIgnoreCase)) return true;
            if (line.StartsWith("linkStyle", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool TryDirection(string line, out string dir)
        {
            dir = null;
            string[] p = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 2) return false;
            string kind = p[0].ToLowerInvariant();
            if (kind != "flowchart" && kind != "graph") return false;
            string d = p[1].ToUpperInvariant();
            if (d != "TD" && d != "TB" && d != "BT" && d != "LR" && d != "RL") return false;
            dir = d;
            return true;
        }

        private static void ParseStatement(
            string line,
            Dictionary<string, FlowNode> nodes,
            List<string> order,
            List<FlowEdge> edges)
        {
            int arrowAt;
            string arrow;
            string label;
            bool hasArrow;
            if (!FindArrow(line, out arrowAt, out arrow, out label, out hasArrow))
            {
                FlowNode only;
                int used;
                if (TryReadNode(line, 0, nodes, order, out only, out used))
                    return;
                return;
            }
            string left = line.Substring(0, arrowAt).Trim();
            string right = line.Substring(arrowAt + arrow.Length).Trim();
            if (label == null && right.StartsWith("|", StringComparison.Ordinal))
            {
                int end = right.IndexOf('|', 1);
                if (end > 1)
                {
                    label = right.Substring(1, end - 1).Trim();
                    right = right.Substring(end + 1).Trim();
                }
            }
            FlowNode a;
            int ua;
            FlowNode b;
            int ub;
            if (!TryReadNode(left, 0, nodes, order, out a, out ua)) return;
            if (!TryReadNode(right, 0, nodes, order, out b, out ub)) return;
            edges.Add(new FlowEdge { From = a.Id, To = b.Id, Label = label ?? "", Arrow = hasArrow });
        }

        /// <summary>找第一条边。优先带文字的 -- text --&gt; / --&gt;|text|。</summary>
        private static bool FindArrow(string line, out int at, out string token, out string label, out bool hasArrow)
        {
            at = -1;
            token = null;
            label = null;
            hasArrow = true;
            int best = int.MaxValue;
            string bestToken = null;
            string bestLabel = null;
            bool bestArrow = true;

            Consider(line, "-->", true, ref best, ref bestToken, ref bestLabel, ref bestArrow);
            Consider(line, "-.->", true, ref best, ref bestToken, ref bestLabel, ref bestArrow);
            Consider(line, "==>", true, ref best, ref bestToken, ref bestLabel, ref bestArrow);
            Consider(line, "---", false, ref best, ref bestToken, ref bestLabel, ref bestArrow);

            // A -- 文字 --> B
            int dash = line.IndexOf("--", StringComparison.Ordinal);
            if (dash >= 0)
            {
                int arrow = line.IndexOf("-->", dash + 2, StringComparison.Ordinal);
                int plain = line.IndexOf("---", dash + 2, StringComparison.Ordinal);
                int mark = -1;
                bool arr = true;
                if (arrow >= 0 && (plain < 0 || arrow <= plain)) { mark = arrow; arr = true; }
                else if (plain >= 0) { mark = plain; arr = false; }
                if (mark > dash + 2 && dash < best)
                {
                    string mid = line.Substring(dash + 2, mark - (dash + 2)).Trim();
                    if (mid.Length > 0 && mid.IndexOf('[') < 0 && mid.IndexOf('{') < 0)
                    {
                        best = dash;
                        bestToken = line.Substring(dash, mark + 3 - dash);
                        bestLabel = mid;
                        bestArrow = arr;
                    }
                }
            }

            if (best == int.MaxValue) return false;
            at = best;
            token = bestToken;
            label = bestLabel;
            hasArrow = bestArrow;
            return true;
        }

        private static void Consider(string line, string tok, bool arrow, ref int best, ref string bestToken, ref string bestLabel, ref bool bestArrow)
        {
            int i = line.IndexOf(tok, StringComparison.Ordinal);
            if (i < 0 || i >= best) return;
            best = i;
            bestToken = tok;
            bestLabel = null;
            bestArrow = arrow;
        }

        private static bool TryReadNode(
            string text,
            int start,
            Dictionary<string, FlowNode> nodes,
            List<string> order,
            out FlowNode node,
            out int used)
        {
            node = null;
            used = 0;
            if (text == null) return false;
            int i = start;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) return false;
            int idStart = i;
            while (i < text.Length && IsIdChar(text[i])) i++;
            if (i == idStart) return false;
            string id = text.Substring(idStart, i - idStart);
            string label = id;
            string shape = "rect";
            if (i < text.Length)
            {
                string shaped;
                string sh;
                int after;
                if (TryShape(text, i, out shaped, out sh, out after))
                {
                    label = shaped;
                    shape = sh;
                    i = after;
                }
            }
            FlowNode exist;
            if (!nodes.TryGetValue(id, out exist))
            {
                exist = new FlowNode { Id = id, Label = label, Shape = shape };
                nodes[id] = exist;
                order.Add(id);
            }
            else if (label != id)
            {
                exist.Label = label;
                exist.Shape = shape;
            }
            node = exist;
            used = i - start;
            return true;
        }

        private static bool IsIdChar(char c)
        {
            if (c == '_' || c == '-' || c == '.') return true;
            if (c >= '0' && c <= '9') return true;
            if (c >= 'A' && c <= 'Z') return true;
            if (c >= 'a' && c <= 'z') return true;
            if (c > 127) return true;
            return false;
        }

        private static bool TryShape(string text, int i, out string label, out string shape, out int after)
        {
            label = null;
            shape = "rect";
            after = i;
            if (i >= text.Length) return false;
            if (i + 1 < text.Length && text[i] == '[' && text[i + 1] == '[')
                return TakeWrap(text, i + 2, "]]", "sub", out label, out shape, out after);
            if (i + 1 < text.Length && text[i] == '(' && text[i + 1] == '(')
                return TakeWrap(text, i + 2, "))", "circle", out label, out shape, out after);
            if (i + 1 < text.Length && text[i] == '[' && text[i + 1] == '(')
                return TakeWrap(text, i + 2, ")]", "round", out label, out shape, out after);
            if (text[i] == '[')
                return TakeWrap(text, i + 1, "]", "rect", out label, out shape, out after);
            if (text[i] == '(')
            {
                if (i + 1 < text.Length && text[i + 1] == '[')
                    return TakeWrap(text, i + 2, "])", "round", out label, out shape, out after);
                return TakeWrap(text, i + 1, ")", "round", out label, out shape, out after);
            }
            if (text[i] == '{')
                return TakeWrap(text, i + 1, "}", "diamond", out label, out shape, out after);
            return false;
        }

        private static bool TakeWrap(string text, int from, string end, string shapeName, out string label, out string shape, out int after)
        {
            label = null;
            shape = shapeName;
            after = from;
            int j = text.IndexOf(end, from, StringComparison.Ordinal);
            if (j < 0) return false;
            label = text.Substring(from, j - from).Trim();
            if (label.Length == 0) label = " ";
            after = j + end.Length;
            return true;
        }

        private static void Measure(FlowNode n)
        {
            int w = TextWidth(n.Label) + 28;
            if (w < 96) w = 96;
            if (w > 280) w = 280;
            n.W = w;
            n.H = n.Shape == "diamond" ? 64 : 40;
        }

        private static string LayoutSvg(FlowGraph g)
        {
            var msagl = new GeometryGraph();
            var map = new Dictionary<string, Node>(StringComparer.Ordinal);
            var drawn = new List<DrawnEdge>();
            for (int i = 0; i < g.Order.Count; i++)
            {
                FlowNode n = g.Nodes[g.Order[i]];
                Measure(n);
                var node = new Node(Boundary(n), n);
                msagl.Nodes.Add(node);
                map[n.Id] = node;
            }
            for (int i = 0; i < g.Edges.Count; i++)
            {
                FlowEdge e = g.Edges[i];
                Node a;
                Node b;
                if (!map.TryGetValue(e.From, out a) || !map.TryGetValue(e.To, out b)) continue;
                var edge = new Edge(a, b);
                if (!string.IsNullOrEmpty(e.Label))
                {
                    int tw = TextWidth(e.Label);
                    edge.Label = new Label(tw + 12, 18, edge);
                }
                msagl.Edges.Add(edge);
                drawn.Add(new DrawnEdge { Source = e, Geom = edge });
            }

            var settings = new SugiyamaLayoutSettings();
            settings.LayerSeparation = 48;
            settings.NodeSeparation = 24;
            if (g.Direction == "LR")
                settings.Transformation = PlaneTransformation.Rotation(Math.PI / 2);
            else if (g.Direction == "RL")
                settings.Transformation = PlaneTransformation.Rotation(-Math.PI / 2);
            else if (g.Direction == "BT")
                settings.Transformation = PlaneTransformation.Rotation(Math.PI);
            try
            {
                new LayeredLayout(msagl, settings).Run();
            }
            catch (Exception)
            {
                return null;
            }

            Rectangle box = msagl.BoundingBox;
            if (box.Width < 1 || box.Height < 1) return null;
            double pad = 16;
            int width = (int)Math.Ceiling(box.Width + pad * 2);
            int height = (int)Math.Ceiling(box.Height + pad * 2);
            double left = box.Left;
            double top = box.Top;

            foreach (Node node in msagl.Nodes)
            {
                var n = node.UserData as FlowNode;
                if (n == null) continue;
                Rectangle bb = node.BoundingBox;
                n.X = (int)Math.Round(bb.Left - left + pad);
                n.Y = (int)Math.Round(top - bb.Top + pad);
                n.W = Math.Max(8, (int)Math.Round(bb.Width));
                n.H = Math.Max(8, (int)Math.Round(bb.Height));
            }

            int seq = NextSvgSeq();
            string markerId = "mdflow-arrow-" + seq.ToString(CultureInfo.InvariantCulture);
            string ratio = width > 0
                ? (height * 100.0 / width).ToString("0.####", CultureInfo.InvariantCulture)
                : "0";
            var sb = new StringBuilder();
            sb.Append("<div class=\"md-flow\" style=\"margin:12px 0;max-width:");
            sb.Append(width.ToString(CultureInfo.InvariantCulture));
            sb.Append("px\"><div style=\"position:relative;width:100%;height:0;padding-bottom:");
            sb.Append(ratio);
            sb.Append("%;overflow:hidden\"><svg xmlns=\"http://www.w3.org/2000/svg\" preserveAspectRatio=\"xMinYMin meet\" style=\"position:absolute;left:0;top:0;width:100%;height:100%\" viewBox=\"0 0 ");
            sb.Append(width.ToString(CultureInfo.InvariantCulture));
            sb.Append(' ');
            sb.Append(height.ToString(CultureInfo.InvariantCulture));
            sb.Append("\">");
            sb.Append("<defs><marker id=\"");
            sb.Append(markerId);
            sb.Append("\" markerWidth=\"8\" markerHeight=\"8\" refX=\"7\" refY=\"4\" orient=\"auto\"><path d=\"M0,0 L8,4 L0,8 Z\" fill=\"#8ab4f8\"/></marker></defs>");

            for (int i = 0; i < drawn.Count; i++)
            {
                DrawnEdge de = drawn[i];
                ICurve curve = de.Geom.Curve;
                if (curve != null)
                    AppendCurve(sb, curve, left, top, pad, markerId, de.Source.Arrow);
                if (de.Geom.Label != null && !string.IsNullOrEmpty(de.Source.Label))
                {
                    Point c = de.Geom.Label.Center;
                    int lx = (int)Math.Round(c.X - left + pad);
                    int ly = (int)Math.Round(top - c.Y + pad) + 4;
                    AppendLabel(sb, de.Source.Label, lx, ly);
                }
            }

            for (int i = 0; i < g.Order.Count; i++)
                AppendNode(sb, g.Nodes[g.Order[i]]);
            sb.Append("</svg></div></div>");
            return sb.ToString();
        }

        private static ICurve Boundary(FlowNode n)
        {
            var center = new Point(0, 0);
            if (n.Shape == "diamond")
                return CurveFactory.CreateInteriorDiamond(n.W, n.H, center);
            if (n.Shape == "circle")
                return CurveFactory.CreateEllipse(n.W / 2.0, n.H / 2.0, center);
            if (n.Shape == "round" || n.Shape == "sub")
                return CurveFactory.CreateRectangleWithRoundedCorners(n.W, n.H, 12, 12, center);
            return CurveFactory.CreateRectangle(n.W, n.H, center);
        }

        private static void AppendCurve(StringBuilder sb, ICurve curve, double left, double top, double pad, string markerId, bool arrow)
        {
            double t0 = curve.ParStart;
            double t1 = curve.ParEnd;
            if (t1 <= t0) return;
            int n = 12;
            double len = curve.Length;
            if (len > 40) n = (int)Math.Min(64, Math.Max(12, len / 8));
            sb.Append("<path d=\"");
            for (int i = 0; i <= n; i++)
            {
                Point p;
                if (i == 0) p = curve.Start;
                else if (i == n) p = curve.End;
                else p = curve[t0 + (t1 - t0) * i / n];
                if (i > 0) sb.Append(' ');
                sb.Append(i == 0 ? 'M' : 'L');
                sb.Append((p.X - left + pad).ToString("0.##", CultureInfo.InvariantCulture));
                sb.Append(' ');
                sb.Append((top - p.Y + pad).ToString("0.##", CultureInfo.InvariantCulture));
            }
            sb.Append("\" fill=\"none\" stroke=\"#8ab4f8\" stroke-width=\"1.5\" stroke-linejoin=\"round\" stroke-linecap=\"round\"");
            if (arrow) sb.Append(" marker-end=\"url(#" + markerId + ")\"");
            sb.Append("/>");
        }

        private static void AppendLabel(StringBuilder sb, string label, int x, int y)
        {
            int tw = TextWidth(label);
            int w = tw + 8;
            sb.Append("<rect x=\"");
            sb.Append((x - w / 2).ToString(CultureInfo.InvariantCulture));
            sb.Append("\" y=\"");
            sb.Append((y - 12).ToString(CultureInfo.InvariantCulture));
            sb.Append("\" width=\"");
            sb.Append(w.ToString(CultureInfo.InvariantCulture));
            sb.Append("\" height=\"16\" rx=\"3\" fill=\"#1e1e1e\"/>");
            sb.Append("<text x=\"");
            sb.Append(x.ToString(CultureInfo.InvariantCulture));
            sb.Append("\" y=\"");
            sb.Append(y.ToString(CultureInfo.InvariantCulture));
            sb.Append("\" fill=\"#bbb\" font-size=\"12\" text-anchor=\"middle\" font-family=\"Microsoft YaHei,Segoe UI,sans-serif\">");
            sb.Append(Xml(label));
            sb.Append("</text>");
        }

        private static int TextWidth(string label)
        {
            int tw = 0;
            if (label == null) return 0;
            for (int i = 0; i < label.Length; i++)
                tw += label[i] > 127 ? 14 : 8;
            return tw;
        }

        private static void AppendNode(StringBuilder sb, FlowNode n)
        {
            string fill = "#2c2c2c";
            string stroke = "#8ab4f8";
            if (n.Shape == "diamond")
            {
                int cx = n.X + n.W / 2;
                int cy = n.Y + n.H / 2;
                sb.Append("<polygon points=\"");
                sb.Append(cx);
                sb.Append(',');
                sb.Append(n.Y);
                sb.Append(' ');
                sb.Append(n.X + n.W);
                sb.Append(',');
                sb.Append(cy);
                sb.Append(' ');
                sb.Append(cx);
                sb.Append(',');
                sb.Append(n.Y + n.H);
                sb.Append(' ');
                sb.Append(n.X);
                sb.Append(',');
                sb.Append(cy);
                sb.Append("\" fill=\"");
                sb.Append(fill);
                sb.Append("\" stroke=\"");
                sb.Append(stroke);
                sb.Append("\"/>");
            }
            else if (n.Shape == "circle")
            {
                sb.Append("<ellipse cx=\"");
                sb.Append(n.X + n.W / 2);
                sb.Append("\" cy=\"");
                sb.Append(n.Y + n.H / 2);
                sb.Append("\" rx=\"");
                sb.Append(n.W / 2);
                sb.Append("\" ry=\"");
                sb.Append(n.H / 2);
                sb.Append("\" fill=\"");
                sb.Append(fill);
                sb.Append("\" stroke=\"");
                sb.Append(stroke);
                sb.Append("\"/>");
            }
            else
            {
                int rx = n.Shape == "round" || n.Shape == "sub" ? 12 : 6;
                sb.Append("<rect x=\"");
                sb.Append(n.X);
                sb.Append("\" y=\"");
                sb.Append(n.Y);
                sb.Append("\" width=\"");
                sb.Append(n.W);
                sb.Append("\" height=\"");
                sb.Append(n.H);
                sb.Append("\" rx=\"");
                sb.Append(rx);
                sb.Append("\" fill=\"");
                sb.Append(fill);
                sb.Append("\" stroke=\"");
                sb.Append(stroke);
                sb.Append("\"/>");
            }
            sb.Append("<text x=\"");
            sb.Append(n.X + n.W / 2);
            sb.Append("\" y=\"");
            sb.Append(n.Y + n.H / 2 + 5);
            sb.Append("\" fill=\"#eee\" font-size=\"13\" text-anchor=\"middle\" font-family=\"Microsoft YaHei,Segoe UI,sans-serif\">");
            sb.Append(Xml(TrimLabel(n.Label, n.W)));
            sb.Append("</text>");
        }

        private static string TrimLabel(string label, int width)
        {
            if (string.IsNullOrEmpty(label)) return "";
            int budget = width - 16;
            if (budget < 24) budget = 24;
            int used = 0;
            var sb = new StringBuilder();
            for (int i = 0; i < label.Length; i++)
            {
                int w = label[i] > 127 ? 14 : 8;
                if (used + w > budget)
                {
                    sb.Append('…');
                    break;
                }
                sb.Append(label[i]);
                used += w;
            }
            return sb.ToString();
        }

        private static string Xml(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        }

        private sealed class FlowGraph
        {
            public string Direction;
            public Dictionary<string, FlowNode> Nodes;
            public List<string> Order;
            public List<FlowEdge> Edges;
        }

        private sealed class FlowNode
        {
            public string Id;
            public string Label;
            public string Shape;
            public int X;
            public int Y;
            public int W;
            public int H;
        }

        private sealed class FlowEdge
        {
            public string From;
            public string To;
            public string Label;
            public bool Arrow;
        }

        private sealed class DrawnEdge
        {
            public FlowEdge Source;
            public Edge Geom;
        }
    }
}
