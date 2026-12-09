using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace MapView.Controls
{
    public class BrushTool : MouseTool
    {
        private static readonly int[] Diameters = { 8, 16, 32, 64, 96, 128 };
        private readonly Dictionary<Tuple<int, double, double>, Cursor> cursors =
            new Dictionary<Tuple<int, double, double>, Cursor>();
        private readonly QueryCursorEventHandler queryCursor;
        private HwndSource source;
        private Point? previous;
        private object strokeImage;
        private int wheelDelta;

        public MapView Target
        {
            get => (MapView)GetValue(TargetProperty);
            set => SetValue(TargetProperty, value);
        }
        public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(
            nameof(Target), typeof(MapView), typeof(BrushTool), new PropertyMetadata(OnTargetChanged));

        public int SizeIndex
        {
            get => (int)GetValue(SizeIndexProperty);
            set => SetValue(SizeIndexProperty, value);
        }
        public static readonly DependencyProperty SizeIndexProperty = DependencyProperty.Register(
            nameof(SizeIndex), typeof(int), typeof(BrushTool),
            new FrameworkPropertyMetadata(2, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((BrushTool)d).RefreshCursor()), value => (int)value >= 0 && (int)value < Diameters.Length);

        public int Diameter => Diameters[SizeIndex];

        public ICommand OnStroke
        {
            get => (ICommand)GetValue(OnStrokeProperty);
            set => SetValue(OnStrokeProperty, value);
        }
        public static readonly DependencyProperty OnStrokeProperty = DependencyProperty.Register(
            nameof(OnStroke), typeof(ICommand), typeof(BrushTool));

        public BrushTool()
        {
            queryCursor = HandleQueryCursor;
            OnMouseWheel = new ToolCommand<MouseWheelEventArgs>(Scroll);
            OnMouseLeftDown = new ToolCommand<MouseToolEventArgs>(e =>
            {
                previous = e.Position;
                strokeImage = Target?.MapImageSource;
                Paint(e.Position);
            });
            OnMouseLeftDrag = new ToolCommand<MouseToolEventArgs>(e => Paint(e.Position));
            OnMouseLeftUp = new ToolCommand<MouseToolEventArgs>(e =>
            {
                try { Paint(e.Position); }
                finally { EndStroke(); }
            });
        }

        private static void OnTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var tool = (BrushTool)d;
            if(e.OldValue is MapView oldTarget)
            {
                oldTarget.Loaded -= tool.TargetLoaded;
                oldTarget.Unloaded -= tool.TargetUnloaded;
                tool.Detach(oldTarget);
            }
            if(e.NewValue is MapView newTarget)
            {
                newTarget.Loaded += tool.TargetLoaded;
                newTarget.Unloaded += tool.TargetUnloaded;
                if(newTarget.IsLoaded) tool.Attach(newTarget);
            }
        }

        private void TargetLoaded(object sender, RoutedEventArgs e) => Attach((MapView)sender);
        private void TargetUnloaded(object sender, RoutedEventArgs e) => Detach((MapView)sender);

        private void Attach(MapView target)
        {
            target.RemoveHandler(Mouse.QueryCursorEvent, queryCursor);
            target.AddHandler(Mouse.QueryCursorEvent, queryCursor, true);
            target.LostMouseCapture -= LostCapture;
            target.LostMouseCapture += LostCapture;
            if(source != null) source.RemoveHook(WindowMessage);
            source = PresentationSource.FromVisual(target) as HwndSource;
            source?.AddHook(WindowMessage);
            RefreshCursor();
        }

        private void Detach(MapView target)
        {
            target.RemoveHandler(Mouse.QueryCursorEvent, queryCursor);
            target.LostMouseCapture -= LostCapture;
            if(source != null) source.RemoveHook(WindowMessage);
            source = null;
            EndStroke();
            wheelDelta = 0;
            // Remove WPF references and deselect the native cursor before disposing owned handles.
            if(cursors.ContainsValue(target.Cursor)) target.Cursor = Cursors.Arrow;
            DefaultCursor = Cursors.Arrow;
            Mouse.UpdateCursor();
            foreach(var cursor in cursors.Values) cursor.Dispose();
            cursors.Clear();
        }

        private void LostCapture(object sender, MouseEventArgs e) => EndStroke();
        private void EndStroke() { previous = null; strokeImage = null; }

        private void HandleQueryCursor(object sender, QueryCursorEventArgs e)
        {
            if(Target?.ActiveTool != this) return;
            e.Cursor = GetBrushCursor();
            e.Handled = true;
        }

        private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if(message == 0x02E0) // WM_DPICHANGED: wait until WPF has updated the visual DPI.
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(RefreshCursor));
            return IntPtr.Zero;
        }

        private void RefreshCursor()
        {
            if(Target?.IsLoaded != true) return;
            DefaultCursor = GetBrushCursor();
            if(Target.ActiveTool == this) Mouse.UpdateCursor();
        }

        private Cursor GetBrushCursor()
        {
            var dpi = VisualTreeHelper.GetDpi(Target);
            var key = Tuple.Create(Diameter, dpi.DpiScaleX, dpi.DpiScaleY);
            if(!cursors.TryGetValue(key, out var cursor))
            {
                cursor = CreateCursor(Diameter, dpi);
                cursors.Add(key, cursor);
            }
            return cursor;
        }

        private void Scroll(MouseWheelEventArgs e)
        {
            e.Handled = true;
            wheelDelta += e.Delta;
            int steps = wheelDelta / Mouse.MouseWheelDeltaForOneLine;
            wheelDelta %= Mouse.MouseWheelDeltaForOneLine;
            if(steps != 0) SetCurrentValue(SizeIndexProperty, Math.Max(0, Math.Min(Diameters.Length - 1, SizeIndex + steps)));
        }

        private void Paint(Point position)
        {
            var target = Target;
            if(previous == null || target?.ActiveTool != this || strokeImage == null ||
                !ReferenceEquals(strokeImage, target.MapImageSource)) { EndStroke(); return; }
            var stroke = new BrushStrokeEventArgs
            {
                Start = previous.Value, End = position,
                Radius = Diameter / (2.0 * target.ImageScaleFactor)
            };
            if(OnStroke?.CanExecute(stroke) == true) OnStroke.Execute(stroke);
            previous = position;
        }

        private class ToolCommand<T> : ICommand
        {
            private readonly Action<T> execute;
            public ToolCommand(Action<T> execute) => this.execute = execute;
            public bool CanExecute(object parameter) => parameter is T;
            public void Execute(object parameter) { if(parameter is T value) execute(value); }
            public event EventHandler CanExecuteChanged
            {
                add => CommandManager.RequerySuggested += value;
                remove => CommandManager.RequerySuggested -= value;
            }
        }

        private static Cursor CreateCursor(int diameter, DpiScale dpi)
        {
            int width = (int)Math.Ceiling((diameter + 4) * dpi.DpiScaleX) + 1;
            int height = (int)Math.Ceiling((diameter + 4) * dpi.DpiScaleY) + 1;
            var pixels = new byte[checked(width * height * 4)];
            for(int y = 0; y < height; y++)
                for(int x = 0; x < width; x++)
                {
                    double dx = (x - width / 2) / dpi.DpiScaleX, dy = (y - height / 2) / dpi.DpiScaleY;
                    double edge = Math.Abs(Math.Sqrt(dx * dx + dy * dy) - diameter / 2.0);
                    if(edge > 1) continue;
                    int offset = (y * width + x) * 4;
                    byte color = edge <= 0.4 ? (byte)255 : (byte)0;
                    pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = color;
                    pixels[offset + 3] = 255;
                }
            IntPtr colorBitmap = IntPtr.Zero, maskBitmap = IntPtr.Zero;
            try
            {
                var header = new BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
                colorBitmap = CreateDIBSection(IntPtr.Zero, ref header, 0, out var bits, IntPtr.Zero, 0);
                if(colorBitmap == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                Marshal.Copy(pixels, 0, bits, pixels.Length);
                maskBitmap = CreateBitmap(width, height, 1, 1, IntPtr.Zero);
                if(maskBitmap == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                var info = new IconInfo { X = width / 2, Y = height / 2, Color = colorBitmap, Mask = maskBitmap };
                var handle = CreateIconIndirect(ref info);
                if(handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                var owned = new CursorHandle(handle);
                try { return CursorInteropHelper.Create(owned); }
                catch { owned.Dispose(); throw; }
            }
            finally
            {
                if(colorBitmap != IntPtr.Zero) DeleteObject(colorBitmap);
                if(maskBitmap != IntPtr.Zero) DeleteObject(maskBitmap);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IconInfo { public int IsIcon, X, Y; public IntPtr Mask, Color; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapHeader
        {
            public uint Size; public int Width, Height; public ushort Planes, BitCount;
            public uint Compression, SizeImage; public int XPelsPerMeter, YPelsPerMeter; public uint ClrUsed, ClrImportant;
        }
        private sealed class CursorHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public CursorHandle(IntPtr handle) : base(true) => SetHandle(handle);
            protected override bool ReleaseHandle() => DestroyCursor(handle);
        }
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr CreateIconIndirect(ref IconInfo info);
        [DllImport("user32.dll")] private static extern bool DestroyCursor(IntPtr cursor);
        [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader header, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, IntPtr bits);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr bitmap);
    }

    public struct BrushStrokeEventArgs
    {
        public Point Start, End;
        public double Radius;
    }
}
