using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.IO;

namespace SpaceManager
{
    internal static class Ui
    {
        public static Brush Color(string value)
        {
            if (!value.StartsWith("#", StringComparison.Ordinal))
                return (Brush)Application.Current.FindResource(value);
            return Appearance.Resolve(value);
        }
        public static Style Style(string name) => (Style)Application.Current.FindResource(name);
        public static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        public static T FindChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null)
                return default;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T ok)
                    return ok;
                if (FindChild<T>(child) is T next)
                    return next;
            }
            return default;
        }
        public static T Parent<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null)
            {
                if (node is T t)
                    return t;
                node = node is Visual || node is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            }
            return null;
        }
        public static T Gap<T>(this T element, double top = 8, double bottom = 0, double left = 0, double right = 0) where T : FrameworkElement
        {
            element.Margin = new Thickness(left, top, right, bottom);
            return element;
        }
        public static T AddTo<T>(this T element, Panel panel) where T : UIElement
        {
            panel.Children.Add(element);
            return element;
        }
        public static TextBlock Text(string text, string style = "Body", string color = null, double? size = null)
        {
            var t = new TextBlock { Text = text ?? "", Style = Style(style) };
            if (size.HasValue)
                t.FontSize = size.Value;
            if (color != null)
                t.Foreground = Color(color);
            return t;
        }
        internal static TextBlock Explanation(string text,string style="Hint",string color=null,double? size=null)
        {
            var t=Text(text,style,color,size);
            t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;
            return t;
        }
        public static TextBlock Glyph(string glyph, double size = 16, string color = null)
        {
            return Text(glyph, "Glyph", color, size);
        }
        public static TextBox Edit(string text = "", string accessible = null)
        {
            var box = new TextBox { Text = text ?? "", MaxLength = 300 };
            if (accessible != null)
                AutomationProperties.SetName(box, accessible);
            return box;
        }
        public static Button Btn(string label, Action action, string style = "Flat", string glyph = null)
        {
            var b = new Button { Style = Style(style) };
            if (glyph != null)
                b.Content = Row(Glyph(glyph, 15).Gap(0, 0, 0, 8), new TextBlock { Text = label });
            else
                b.Content = label;
            AutomationProperties.SetName(b, label);
            if (action != null)
                b.Click += (s, e) => { e.Handled = true; action(); };
            return b;
        }
        internal static Button PageButton(string direction,Action action,bool last=false)
        {
            bool next=direction.StartsWith("下一页",StringComparison.Ordinal);
            var b=Btn(next?"下一页 →":"← 上一页",action,"PageAction");
            b.Tag=next||last?"lead":"";
            b.ToolTip=direction;
            AutomationProperties.SetName(b,direction);
            return b;
        }
        public static Button Icon(string glyph, string tip, Action action)
        {
            var b = Btn(tip, action, "Quiet");
            b.Content = Glyph(glyph, 15);
            b.ToolTip = tip;
            return b;
        }
        public static StackPanel Row(params UIElement[] all)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var e in all)
                p.Children.Add(e);
            return p;
        }
        public static Grid Pair(UIElement left, UIElement right)
        {
            var p = new Grid();
            p.ColumnDefinitions.Add(new ColumnDefinition());
            p.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(right, 1);
            p.Children.Add(left);
            p.Children.Add(right);
            return p;
        }
        public static Border Card(UIElement inner, int padding = 16, string fill = null)
        {
            var b = new Border { Style = Style("Panel"), Child = inner, Padding = new Thickness(padding) };
            if (fill != null)
                b.Background = Color(fill);
            return b;
        }
        public static Border Badge(string text, string color = "Green", string fill = "Mint")
        {
            return new Border
            {
                Background = Color(fill),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 4, 8, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = Text(text, "Hint", color, 12)
            };
        }
        public static Border Line() => new Border { Style = Style("SeparatorLine") };
        public static TextBlock Section(string text) => Text(text, "SectionTitle").Gap(18, 7);
        public static TextBox PathText(string path)
        {
            var control = new TextBox
            {
                Text = path,
                FontSize = 13,
                Foreground = Color("Sub"),
                Background = Brushes.Transparent,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 0
            };
            AutomationProperties.SetName(control, "路径");
            return control;
        }
        public static Border Meter(double ratio, Brush color, double height = 6)
        {
            var rail = new Grid();
            var full = new Border { Background = Color("#E9EFF0"), CornerRadius = new CornerRadius(height / 2) };
            var used = new Border
            {
                Background = color,
                Height = height,
                CornerRadius = new CornerRadius(height / 2),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            double value = Math.Max(0, Math.Min(1, ratio));
            rail.SizeChanged += (s, e) => used.Width = rail.ActualWidth * value;
            rail.Children.Add(full);
            rail.Children.Add(used);
            return new Border { Height = height, Child = rail };
        }
        public static Brush DriveColor(string id)
        {
            int i = string.IsNullOrEmpty(id) ? 0 : Math.Abs(char.ToUpperInvariant(id[0]) - 'C') % 6;
            return Color(new[] { "#168774", "#5276B2", "#BF7B48", "#7869AA", "#28869B", "#A6667B" }[i]);
        }
        public static bool Confirm(Window owner, string title, string message, string accept = "确认", bool danger = false)
        {
            var p = new StackPanel();
            Text(title, "SectionTitle", "Ink", 20).Gap(0, 8).AddTo(p);
            Text(message).AddTo(p);
            var w = Dialog(owner, title, p, 496);
            var ok = Btn(accept, () => w.DialogResult = true, danger ? "WarnButton" : "Primary");
            var cancel = Btn("取消", () => w.DialogResult = false);
            cancel.IsCancel = true;
            var buttons = Row(cancel, ok.Gap(0, 0, 10));
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Gap(24).AddTo(p);
            w.ContentRendered += (s, e) => cancel.Focus();
            return w.ShowDialog() == true;
        }
        public static Window Dialog(Window owner, string title, FrameworkElement panel, double width = 480)
        {
            var dialog = new Window
            {
                Title = title,
                Owner = owner,
                Width = Math.Min(width, SystemParameters.WorkArea.Width - 32),
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Background = Color("Paper"),
                MaxHeight = Math.Max(390, SystemParameters.WorkArea.Height - 40)
            };
            if (owner is MainWindow { IsTest: true })
            {
                dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                dialog.ShowActivated = false;
                dialog.Top = owner.Top;
                dialog.Left = owner.Left;
            }
            panel.Margin = new Thickness(24);
            dialog.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            return dialog;
        }
        public static string AskText(Window owner, string title, string message, string current, string ok = "保存", bool blank = true)
        {
            var box = new StackPanel();
            Text(title, "SectionTitle").AddTo(box);
            Text(message).Gap(7, 14).AddTo(box);
            var w = Dialog(owner, title, box);
            var input = Edit(current, title).AddTo(box);
            var go = Btn(ok, () => { if (blank || !string.IsNullOrWhiteSpace(input.Text)) w.DialogResult = true; else input.Focus(); }, "Primary");
            go.IsDefault = true;
            var back = Btn("取消", () => w.DialogResult = false);
            back.IsCancel = true;
            var buttons = Row(back, go.Gap(0, 0, 10));
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Gap(18).AddTo(box);
            w.ContentRendered += (s, e) => { input.Focus(); input.SelectAll(); };
            return w.ShowDialog() == true ? input.Text.Trim() : null;
        }
    }

    internal interface ISpaceView
    {
        void Reload();
        void Tick();
        void FocusSearch();
    }
}
