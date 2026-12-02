using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;

namespace StockWidget;

internal class WidgetPopup : Window
{
    private readonly DockPanel layout = new();

    protected internal WidgetPopup(string title, double width, double height, Brush background)
    {
        Title = title;
        Width = width;
        Height = height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        FontFamily = new System.Windows.Media.FontFamily("Malgun Gothic");
        SetResourceReference(ForegroundProperty, "PrimaryText");

        var frame = new Border
        {
            Background = background,
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14),
            Child = layout
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "OutlineBrush");
        Content = frame;

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
        var close = new Button { Content = "×", Width = 36, Height = 32, Padding = new Thickness(0), Margin = new Thickness(0) };
        System.Windows.Automation.AutomationProperties.SetName(close, "닫기");
        System.Windows.Automation.AutomationProperties.SetAutomationId(close, "PopupClose");
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var caption = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center, FontSize = 19, FontWeight = FontWeights.Bold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        caption.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Title)) { Source = this });
        System.Windows.Automation.AutomationProperties.SetAutomationId(caption, "DragTitleText");
        var grip = new Border
        {
            Child = caption, HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 8, 0), ToolTip = "끌어서 창 이동"
        };
        grip.SetResourceReference(StyleProperty, "DragTitleFrame");
        grip.MouseLeftButtonDown += (_, args) => { args.Handled = true; DragMove(); };
        header.Children.Add(grip);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var line = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 11) };
        line.SetResourceReference(Border.BackgroundProperty, "OutlineBrush");
        DockPanel.SetDock(line, Dock.Top);
        layout.Children.Add(line);

        KeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            Close();
        };
    }

    protected internal void SetBody(UIElement body) => layout.Children.Add(body);

    public void ShowFrom(Window owner, FrameworkElement returnFocus, bool preferAbove, Window? anchor = null)
    {
        Owner = owner;
        Topmost = owner.Topmost;
        anchor ??= owner;
        var area = WorkAreaFor(anchor);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        var origin = anchor.PointToScreen(new System.Windows.Point(0, 0));
        var matrix = PresentationSource.FromVisual(anchor)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var parent = matrix.Transform(origin);
        const double gap = 8;
        double above = parent.Y - Height - gap;
        double below = parent.Y + anchor.ActualHeight + gap;
        bool fitsAbove = above >= area.Top;
        bool fitsBelow = below + Height <= area.Bottom;
        double bestY = preferAbove
            ? fitsAbove ? above : fitsBelow ? below : above
            : fitsBelow ? below : fitsAbove ? above : parent.Y + (anchor.ActualHeight - Height) / 2;
        Left = Math.Clamp(parent.X + anchor.ActualWidth - Width, area.Left, area.Right - Width);
        Top = Math.Clamp(bestY, area.Top, area.Bottom - Height);
        Closed += (_, _) => owner.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (GetWindow(returnFocus) is { IsActive: true } && returnFocus.IsVisible) returnFocus.Focus();
        });
        Show();
    }

    private static Rect WorkAreaFor(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(handle, 2), ref info)) return SystemParameters.WorkArea;
        var matrix = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        return new Rect(matrix.Transform(new System.Windows.Point(info.Work.Left, info.Work.Top)),
            matrix.Transform(new System.Windows.Point(info.Work.Right, info.Work.Bottom)));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
