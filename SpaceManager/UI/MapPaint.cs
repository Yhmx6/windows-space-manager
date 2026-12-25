using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    internal static class MapPaint
    {
        internal static readonly Typeface Body = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI, Microsoft YaHei"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        internal static readonly Typeface Strong = new Typeface(Body.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        internal static readonly Typeface Symbols = new Typeface("Segoe MDL2 Assets");
        private static readonly Dictionary<string, SolidColorBrush> cache = new Dictionary<string, SolidColorBrush>(StringComparer.Ordinal);
        internal static SolidColorBrush Brush(string hex)
        {
            if (!cache.TryGetValue(hex, out var paint))
                cache.Add(hex, paint = Appearance.Raw(hex));
            return paint;
        }
        internal static SolidColorBrush Mix(Brush accent, double opacity, string paper = "#FFFFFF")
        {
            Color c = ((SolidColorBrush)accent).Color, b = Brush(paper).Color;
            byte Blend(byte x, byte y) => (byte)Math.Round(x * opacity + y * (1 - opacity));
            var p = new SolidColorBrush(Color.FromRgb(Blend(c.R, b.R), Blend(c.G, b.G), Blend(c.B, b.B)));
            p.Freeze();
            return p;
        }
        internal static LinearGradientBrush Fade(SolidColorBrush a, SolidColorBrush b, double angle = 90)
        {
            var value = new LinearGradientBrush(a.Color, b.Color, angle);
            value.Freeze();
            return value;
        }
        internal static Pen Outline(Brush color, double line = 1)
        {
            var p = new Pen(color, line) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            p.Freeze();
            return p;
        }
        private static readonly Dictionary<string, Geometry> vector = new Dictionary<string, Geometry>();
        internal static Geometry Shape(string spec)
        {
            if (!vector.TryGetValue(spec, out var shape))
            {
                shape = Geometry.Parse(spec);
                shape.Freeze();
                vector.Add(spec, shape);
            }
            return shape;
        }
        internal static void Icon(DrawingContext dc, string spec, double cx, double cy, double size, Brush color, double thickness = 1.65)
        {
            double s = size / 24;
            dc.PushTransform(new MatrixTransform(s, 0, 0, s, cx - size / 2, cy - size / 2));
            dc.DrawGeometry(null, Outline(color, thickness), Shape(spec));
            dc.Pop();
        }
        internal static string IconFor(string category) => category switch
        {
            "图像" => "M3,4 H21 V20 H3 Z M3,17 L9,11 L14,16 L17,13 L21,17 M16,8 A1.5,1.5 0 1 0 16.01,8 Z",
            "音频" => "M9,17 V6 L20,4 V15 M9,9 L20,7 M9,17 A3.6,2.8 0 1 1 8.99,17 Z M20,15 A3.6,2.8 0 1 1 19.99,15 Z",
            "文件夹" => "M2,5 H9 L12,8 H22 V20 H2 Z M2,11 H22",
            "链接或占位" => "M5,4 H20 V19 M20,4 L4,20",
            "压缩包" => "M3,4 H21 V9 H3 Z M5,9 V20 H19 V9 M9,13 H15",
            "工程源码" => IconFor(AppPurpose.Dev),
            "程序" => IconFor(AppPurpose.Support),
            "视频" => IconFor(AppPurpose.Media),
            "文档" or "其他文件" => IconFor(AppPurpose.Office),
            AppPurpose.Design => "M4,16 L15.7,4.3 Q17.5,2.5 19.4,4.5 Q21.5,6.6 19.7,8.3 L8,20 L3,21 Z M13.4,6.6 L17.4,10.6 M4,16 L8,20 M13,20 L21,20",
            AppPurpose.Dev => "M7,6 L1.8,12 L7,18 M17,6 L22.2,12 L17,18 M14,3 L10,21",
            AppPurpose.Games => "M8,6 L16,6 Q19.8,5.9 20.8,11 L22,17 C22.4,20.6 19.3,20.8 17.8,19 L15.2,16 L8.8,16 L6.2,19 C4.7,20.8 1.6,20.6 2,17 L3.2,11 Q4.2,5.9 8,6 Z M6.1,11.4 L10.1,11.4 M8.1,9.4 L8.1,13.4 M15,12.4 L15.1,12.4 M17.4,10 L17.5,10",
            AppPurpose.Office => "M5,3 L14,3 L19,8 L19,20 Q19,21 18,21 L6,21 Q5,21 5,20 Z M13.7,3 L13.7,8.2 L19,8.2 M8.5,12 L15.5,12 M8.5,16 L13.5,16",
            AppPurpose.Net => "M12,2.5 A9.5,9.5 0 0 1 12,21.5 A9.5,9.5 0 0 1 12,2.5 M2.5,12 L21.5,12 M12,2.5 C6,7 6,17 12,21.5 M12,2.5 C18,7 18,17 12,21.5",
            AppPurpose.Media => "M6,4 L18,4 Q21,4 21,7 L21,17 Q21,20 18,20 L6,20 Q3,20 3,17 L3,7 Q3,4 6,4 Z M10,8.5 L15.5,12 L10,15.5 Z",
            AppPurpose.Tools => "M3,6 L7,6 M11,6 L21,6 M3,12 L14,12 M18,12 L21,12 M3,18 L6,18 M10,18 L21,18 M7,6 A2,2 0 0 0 11,6 A2,2 0 0 0 7,6 M14,12 A2,2 0 0 0 18,12 A2,2 0 0 0 14,12 M6,18 A2,2 0 0 0 10,18 A2,2 0 0 0 6,18",
            AppPurpose.Support => "M5,5 H19 V19 H5 Z M9,9 H15 V15 H9 Z M9,2 V5 M15,2 V5 M9,19 V22 M15,19 V22 M2,9 H5 M2,15 H5 M19,9 H22 M19,15 H22",
            AppPurpose.Other => "M8.5,8 A3.6,3.6 0 1 1 14,11.1 Q12,12 12,14 M12,17.7 L12,18 M12,2 A10,10 0 1 1 11.9,2 Z",
            _ => "M12,2 L22,7 L12,12 L2,7 Z M2,12 L12,17 L22,12 M2,17 L12,22 L22,17"
        };
        internal static SolidColorBrush Tone(string category) => Brush(category switch
        {
            "图像" => "#178374",
            "视频" => "#7651AC",
            "音频" => "#A14676",
            "文档" => "#3873AF",
            "文件夹" => "#BA782B",
            "程序" => "#586D8F",
            "工程源码" => "#5563B4",
            "压缩包" => "#986030",
            AppPurpose.Design => "#CF5F68",
            AppPurpose.Dev => "#5964C6",
            AppPurpose.Games => "#6A75BE",
            AppPurpose.Office => "#3278C5",
            AppPurpose.Net => "#078991",
            AppPurpose.Media => "#CE8C32",
            AppPurpose.Tools => "#247E6E",
            AppPurpose.Support => "#506D8D",
            AppPurpose.Other => "#76868F",
            _ => "#32766F"
        });
        public static void Write(DrawingContext dc, string text, double x, double centerY, double width, double size,
            Brush paint, double ppd, Typeface face = null, TextAlignment align = TextAlignment.Left)
        {
            if (string.IsNullOrEmpty(text) || width < 3 || size < 2)
                return;
            var line = new FormattedText(text, Info.Display, FlowDirection.LeftToRight, face ?? Body, size, paint, ppd)
            {
                MaxTextWidth = Math.Max(1, width),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = align
            };
            dc.DrawText(line, new Point(x, Math.Round((centerY - line.Height / 2) * ppd) / ppd));
        }
    }

    // Native Button automation and keyboard handling, with a custom drawing
    // surface. Visual-only annotations cannot intercept the button's hit area.
    internal class MapButton : Button
    {
        private static readonly ControlTemplate surface = new ControlTemplate(typeof(Button))
        {
            VisualTree = new FrameworkElementFactory(typeof(Border))
        };
        public Action<DrawingContext, double, double, double> Draw;
        public MapButton()
        {
            Template = surface;
            Style = null;
            MinHeight = 0;
            MinWidth = 0;
            Cursor = Cursors.Hand;
            FocusVisualStyle = null;
            UseLayoutRounding = false;
            SnapsToDevicePixels = false;
            ToolTipService.SetInitialShowDelay(this, 320);
            ToolTipService.SetShowDuration(this, 30000);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }
        public void Describe(string name, string info)
        {
            AutomationProperties.SetName(this, name);
            AutomationProperties.SetHelpText(this, info);
            ToolTip = info;
        }
        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth < 1 || ActualHeight < 1)
                return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            Draw?.Invoke(dc, ActualWidth, ActualHeight, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }
        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); InvalidateVisual(); }
        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); InvalidateVisual(); }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); InvalidateVisual(); }
    }
}

