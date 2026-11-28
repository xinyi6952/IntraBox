using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using IntraBox.Core;

namespace IntraBox.Controls
{
    /// <summary>
    /// 可复用的加载遮罩：在目标元素上叠加半透明背景 + 旋转指示器 + 文本。
    /// 用 Adorner 实现，无需改动各模块 XAML 布局；Show/Hide 配对调用。
    /// 典型用法：后台任务开始时 LoadingOverlay.Show(this, "统计中…")，
    /// 完成/取消/出错时 LoadingOverlay.Hide(this)。
    /// </summary>
    public static class LoadingOverlay
    {
        private static readonly System.Collections.Generic.Dictionary<UIElement, LoadingAdorner> _map =
            new System.Collections.Generic.Dictionary<UIElement, LoadingAdorner>();
        // 每 target 一个世代号：Hide / 重新 Show 时单调递增，用于作废尚未布局完成时的延迟重试。
        // Hide 只 Bump、不 Remove：否则下一次 Show 又从 1 起算，旧回调会当成新任务合法。
        // 控件真正离开可视化树（Unloaded 且 PresentationSource 为空）时再从表里删，避免钉死已销毁控件。
        private static readonly System.Collections.Generic.Dictionary<UIElement, int> _gen =
            new System.Collections.Generic.Dictionary<UIElement, int>();
        private static readonly System.Collections.Generic.HashSet<UIElement> _unloadedHooked =
            new System.Collections.Generic.HashSet<UIElement>();

        /// <summary>任一目标上仍挂着遮罩时，托盘自动 Trim/卸载应让路。</summary>
        public static bool HasAny()
        {
            return _map.Count > 0;
        }

        /// <summary>指定目标上是否仍挂着加载遮罩（用于离开模块前的忙闲判断）。</summary>
        public static bool IsShowing(UIElement target)
        {
            if (target == null) return false;
            LoadingAdorner ad;
            return _map.TryGetValue(target, out ad) && ad != null;
        }

        /// <summary>世代单调 +1。缺省/负值按 0 再加。</summary>
        public static int NextGen(int current)
        {
            if (current < 0) current = 0;
            return current + 1;
        }

        /// <summary>延迟回调是否仍对应当前任务。表里没有条目或号对不上则作废。</summary>
        public static bool IsCallbackCurrent(bool hasEntry, int storedGen, int callbackGen)
        {
            return hasEntry && storedGen == callbackGen;
        }

        public static void Show(FrameworkElement target, string text = null)
        {
            Show(target, text, null, false);
        }

        /// <summary>带「取消」。点取消只调用 onCancel，由任务自己收尾并 Hide。</summary>
        public static void Show(FrameworkElement target, string text, Action onCancel)
        {
            Show(target, text, onCancel, true);
        }

        /// <summary>只改已显示遮罩的文案，不重新计数。</summary>
        public static void SetText(FrameworkElement target, string text)
        {
            if (target == null) return;
            LoadingAdorner ad;
            if (!_map.TryGetValue(target, out ad) || ad == null) return;
            ad.Text = text;
        }

        private static void Show(FrameworkElement target, string text, Action onCancel, bool setCancel)
        {
            if (target == null) return;
            UIElement key = target;
            EnsureUnloadedHook(target);
            int gen = BumpGen(key);
            LoadingAdorner ad;
            if (_map.TryGetValue(key, out ad) && ad != null)
            {
                ad.Text = text;
                if (setCancel) ad.SetCancel(onCancel);
                return;
            }
            var layer = AdornerLayer.GetAdornerLayer(target);
            if (layer == null)
            {
                // 尚未布局完成，等一次 Dispatcher 再试；带世代守卫，期间若 Hide/重新 Show 则作废
                target.Dispatcher.BeginInvoke(new Action(() =>
                {
                    int cur;
                    bool has = _gen.TryGetValue(key, out cur);
                    if (!IsCallbackCurrent(has, cur, gen)) return;
                    if (PresentationSource.FromVisual(target) == null) return;
                    Show(target, text, onCancel, setCancel);
                }), DispatcherPriority.Loaded);
                return;
            }
            ad = new LoadingAdorner(target) { Text = text };
            if (setCancel) ad.SetCancel(onCancel);
            layer.Add(ad);
            _map[key] = ad;
        }

        public static void Hide(FrameworkElement target)
        {
            if (target == null) return;
            BumpGen(target); // 作废尚未触发的延迟重试（回调里 stored != callbackGen）
            RemoveAdorner(target);
            // 不 _gen.Remove：世代须单调递增，直到控件离开可视化树
        }

        private static int BumpGen(UIElement key)
        {
            int g;
            _gen.TryGetValue(key, out g);
            g = NextGen(g);
            _gen[key] = g;
            return g;
        }

        private static void EnsureUnloadedHook(FrameworkElement target)
        {
            UIElement key = target;
            if (_unloadedHooked.Contains(key)) return;
            _unloadedHooked.Add(key);
            target.Unloaded += OnTargetUnloaded;
        }

        private static void OnTargetUnloaded(object sender, RoutedEventArgs e)
        {
            var target = sender as FrameworkElement;
            if (target == null) return;
            // 换父节点也会 Unloaded；仍在树里则只是重挂，不要清世代
            try
            {
                if (PresentationSource.FromVisual(target) != null) return;
            }
            catch { }
            Detach(target);
        }

        private static void Detach(FrameworkElement target)
        {
            UIElement key = target;
            BumpGen(key);
            RemoveAdorner(target);
            _gen.Remove(key);
            if (_unloadedHooked.Contains(key))
            {
                target.Unloaded -= OnTargetUnloaded;
                _unloadedHooked.Remove(key);
            }
        }

        private static void RemoveAdorner(FrameworkElement target)
        {
            UIElement key = target;
            LoadingAdorner ad;
            if (!_map.TryGetValue(key, out ad) || ad == null) return;
            var layer = AdornerLayer.GetAdornerLayer(target);
            try { if (layer != null) layer.Remove(ad); } catch { }
            ad.Stop();
            _map.Remove(key);
        }
    }

    internal sealed class LoadingAdorner : Adorner
    {
        private const double Radius = 14.0;
        private const double Stroke = 3.0;
        private const double SpinStep = 8.0; // 度/帧
        private const double IntervalMs = 16.0;

        private readonly DispatcherTimer _timer;
        private readonly StreamGeometry _arc;
        private readonly EllipseGeometry _ring;
        private readonly Pen _arcPen;
        private readonly Pen _ringPen;
        private readonly Brush _overlay;
        private readonly Brush _textBrush;
        private readonly Brush _accentBrush;
        private double _angle;
        private string _text;
        private Action _onCancel;
        private Rect _cancelBounds;

        public string Text
        {
            get { return _text; }
            set
            {
                _text = value;
                InvalidateVisual();
            }
        }

        public void SetCancel(Action onCancel)
        {
            _onCancel = onCancel;
            InvalidateVisual();
        }

        public LoadingAdorner(FrameworkElement adornedElement)
            : base(adornedElement)
        {
            IsHitTestVisible = true; // 遮罩拦截鼠标，避免加载中误操作
            var accent = TryBrush("AccentBrush") ?? Brushes.Orange;
            _accentBrush = accent;
            var dim = TryBrush("WindowBgBrush") ?? new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1E));
            _overlay = MakeSemi(dim, 0.42);
            _textBrush = TryBrush("TextPrimaryBrush") ?? Brushes.White;
            _arcPen = new Pen(accent, Stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            _ringPen = new Pen(MakeSemi(accent, 0.25), Stroke);
            _arc = BuildArc(Radius, 270.0);
            _ring = new EllipseGeometry(new Point(0, 0), Radius, Radius);
            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(IntervalMs) };
            _timer.Tick += (s, e) => { _angle = (_angle + SpinStep) % 360.0; InvalidateVisual(); };
            _timer.Start();
        }

        public void Stop()
        {
            _timer.Stop();
        }

        protected override void OnRender(DrawingContext dc)
        {
            var size = RenderSize;
            dc.DrawRectangle(_overlay, null, new Rect(0, 0, size.Width, size.Height));

            double cx = size.Width / 2.0;
            double cy = size.Height / 2.0 - 10;
            double ppd = WinCompatHelper.PixelsPerDip(this);

            double textH = 0;
            FormattedText ft = null;
            if (!string.IsNullOrEmpty(_text))
            {
                ft = new FormattedText(
                    _text,
                    System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"),
                    14,
                    _textBrush,
                    ppd);
                textH = ft.Height + 12;
            }
            double cancelH = _onCancel != null ? 36 : 0;
            double cardW = Math.Max(148, (ft != null ? ft.Width : 0) + 48);
            double cardH = 28 + Radius * 2 + textH + cancelH + 20;
            var cardRect = new Rect(cx - cardW / 2, cy - Radius - 24, cardW, cardH);
            var cardBrush = TryBrush("PanelBgBrush") ?? Brushes.White;
            dc.DrawRoundedRectangle(cardBrush, null, cardRect, 16, 16);

            // 圆环 + 弧都以原点为中心，用变换平移/旋转，避免每帧克隆几何
            dc.PushTransform(new TranslateTransform(cx, cy));
            dc.DrawGeometry(null, _ringPen, _ring);
            dc.PushTransform(new RotateTransform(_angle));
            dc.DrawGeometry(null, _arcPen, _arc);
            dc.Pop();
            dc.Pop();

            double textBottom = cy + Radius + 14;
            if (ft != null)
            {
                dc.DrawText(ft, new Point(cx - ft.Width / 2, textBottom));
                textBottom += ft.Height + 12;
            }
            if (_onCancel != null)
            {
                var cancel = new FormattedText(
                    "取消",
                    System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                    15,
                    _accentBrush,
                    ppd);
                double x = cx - cancel.Width / 2;
                _cancelBounds = new Rect(x - 16, textBottom - 6, cancel.Width + 32, cancel.Height + 14);
                dc.DrawText(cancel, new Point(x, textBottom));
            }
            else
            {
                _cancelBounds = Rect.Empty;
            }
        }

        protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
        {
            if (_onCancel != null && _cancelBounds.Contains(e.GetPosition(this)))
            {
                e.Handled = true;
                Action cb = _onCancel;
                _onCancel = null;
                InvalidateVisual();
                if (cb != null) cb();
                return;
            }
            base.OnMouseLeftButtonUp(e);
        }

        // 遮罩拦截输入：覆盖整个区域都视为命中本 adorner
        protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters)
        {
            var p = hitTestParameters.HitPoint;
            if (p.X >= 0 && p.X <= RenderSize.Width && p.Y >= 0 && p.Y <= RenderSize.Height)
                return new PointHitTestResult(this, p);
            return null;
        }

        private static StreamGeometry BuildArc(double r, double sweepDeg)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                double a0 = 0;
                var p0 = new Point(r * Math.Cos(a0), r * Math.Sin(a0));
                ctx.BeginFigure(p0, false, false);
                double a1 = sweepDeg * Math.PI / 180.0;
                var p1 = new Point(r * Math.Cos(a1), r * Math.Sin(a1));
                ctx.ArcTo(p1, new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            return g;
        }

        private static Brush MakeSemi(Brush b, double opacity)
        {
            if (b is SolidColorBrush sc)
            {
                var c = sc.Color;
                return new SolidColorBrush(Color.FromArgb((byte)(opacity * 255), c.R, c.G, c.B));
            }
            return b;
        }

        private static Brush TryBrush(string key)
        {
            return Application.Current != null
                ? Application.Current.TryFindResource(key) as Brush
                : null;
        }
    }
}
