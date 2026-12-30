using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ABiasMaterials
{
    // WindowChrome owns non-client hit testing and extends the frame over the client area.
    internal sealed class GlassWindowHelper : IDisposable
    {
        private const int DwmImmersiveDarkMode = 20;
        private const int DwmCornerPreference = 33;
        private const int DwmSystemBackdrop = 38;
        private const int BackdropNone = 1, Acrylic = 3;
        private const int AccentDisabled = 0, AccentBlur = 3, AccentAcrylic = 4;
        private const int WcaAccentPolicy = 19;
        private const int RemoteSession = 0x1000;
        private const int NotifyForThisSession = 0;
        private const int DeviceChangeMessage = 0x0219;
        private const int DbtDevNodesChanged = 0x0007;
        private const int DbtDeviceArrival = 0x8000;
        private const int DbtDeviceRemoveComplete = 0x8004;

        private readonly HwndSource source;
        private readonly FrameworkElement canvas;
        private bool usingAccent;
        private bool pending;
        private bool pendingLayout;
        private bool sessionNotificationRegistered;
        private bool disposed;
        private DispatcherTimer deviceChangeTimer;

        public bool IsGlassEnabled { get; private set; }
        public event Action LayoutChanged;
        public event Action GlassChanged;
        public event Action DeviceChanged;

        public GlassWindowHelper(Window window, FrameworkElement canvas)
        {
            this.canvas = canvas;
            source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
            source.AddHook(WindowMessage);
            Refresh();
        }

        private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int Destroy = 0x0002;
            const int SettingChange = 0x001A, ThemeChanged = 0x031A, CompositionChanged = 0x031E;
            const int DisplayChange = 0x007E, SessionChange = 0x02B1;
            const int WindowPosChanged = 0x0047, DpiChanged = 0x02E0;
            if (message == Destroy)
                UnregisterSessionNotification();

            if (message == DeviceChangeMessage)
            {
                long changeType = wParam.ToInt64();
                if (changeType == DbtDevNodesChanged || changeType == DbtDeviceArrival ||
                    changeType == DbtDeviceRemoveComplete)
                    ScheduleDeviceChanged();
            }

            if (message == SettingChange || message == DisplayChange || message == DpiChanged ||
                (message == WindowPosChanged && IsZoomed(hwnd)))
                ScheduleLayoutUpdate();

            if (!pending && (message == SettingChange || message == ThemeChanged || message == CompositionChanged ||
                             message == DisplayChange || message == SessionChange || message == DpiChanged))
            {
                pending = true;
                canvas.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Refresh));
            }
            return IntPtr.Zero;
        }

        private void ScheduleDeviceChanged()
        {
            if (disposed || source.IsDisposed) return;
            try
            {
                if (deviceChangeTimer == null)
                {
                    deviceChangeTimer = new DispatcherTimer(DispatcherPriority.Background, canvas.Dispatcher)
                    {
                        Interval = TimeSpan.FromMilliseconds(600)
                    };
                    deviceChangeTimer.Tick += DeviceChangeTimerTick;
                }
                deviceChangeTimer.Stop();
                deviceChangeTimer.Interval = TimeSpan.FromMilliseconds(600);
                deviceChangeTimer.Start();
            }
            catch (Exception)
            {
                // Device notifications are advisory; never disturb the UI message loop.
            }
        }

        private void DeviceChangeTimerTick(object sender, EventArgs args)
        {
            deviceChangeTimer?.Stop();
            if (disposed || source.IsDisposed) return;
            DeviceChanged?.Invoke();
        }

        private void Refresh()
        {
            pending = false;
            if (disposed || source.IsDisposed) return;
            bool enabled = false;
            try
            {
                IntPtr hwnd = source.Handle;
                // app.manifest declares Windows 10 compatibility for accurate OS build numbers.
                int build = Environment.OSVersion.Version.Build;
                if (IsGlassEnabled)
                {
                    if (usingAccent) TryAccent(hwnd, AccentDisabled);
                    else TryAttribute(hwnd, DwmSystemBackdrop, BackdropNone);
                }

                if (build >= 22000)
                {
                    TryAttribute(hwnd, DwmCornerPreference, 2);
                    TryAttribute(hwnd, DwmImmersiveDarkMode, 0);
                }
                if (build >= 17134 && !SystemParameters.HighContrast && GetSystemMetrics(RemoteSession) == 0 &&
                    DwmIsCompositionEnabled(out bool composed) >= 0 && composed &&
                    (int)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                                            "EnableTransparency", 1) != 0)
                {
                    usingAccent = false;
                    // Mica samples wallpaper only. Prefer live accent blur if system Acrylic is unavailable.
                    enabled = build >= 22621 && TryAttribute(hwnd, DwmSystemBackdrop, Acrylic);
                    if (!enabled)
                    {
                        usingAccent = true;
                        enabled = TryAccent(hwnd, AccentAcrylic) || TryAccent(hwnd, AccentBlur);
                    }
                    if (enabled) source.CompositionTarget.BackgroundColor = Colors.Transparent;
                }
            }
            catch (Exception)
            {
                // Policy/registry restrictions and unavailable native APIs must not prevent startup.
                enabled = false;
            }

            bool changed = IsGlassEnabled != enabled;
            IsGlassEnabled = enabled;
            canvas.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty,
                IsGlassEnabled ? "GlassCanvasBrush" : "FallbackCanvasBrush");
            if (changed) GlassChanged?.Invoke();
        }

        private void ScheduleLayoutUpdate()
        {
            if (pendingLayout || disposed || source.IsDisposed) return;
            if (canvas.Dispatcher.HasShutdownStarted || canvas.Dispatcher.HasShutdownFinished) return;
            pendingLayout = true;
            canvas.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                pendingLayout = false;
                if (disposed || source.IsDisposed) return;
                LayoutChanged?.Invoke();
            }));
        }

        public void RegisterSessionNotification()
        {
            if (disposed || sessionNotificationRegistered || source.IsDisposed) return;
            try
            {
                IntPtr hwnd = source.Handle;
                if (hwnd == IntPtr.Zero) return;
                sessionNotificationRegistered = WTSRegisterSessionNotification(hwnd, NotifyForThisSession);
            }
            catch (Exception)
            {
                sessionNotificationRegistered = false;
            }
        }

        private void UnregisterSessionNotification()
        {
            if (!sessionNotificationRegistered) return;
            sessionNotificationRegistered = false;
            try
            {
                if (source.IsDisposed) return;
                IntPtr hwnd = source.Handle;
                if (hwnd != IntPtr.Zero)
                    WTSUnRegisterSessionNotification(hwnd);
            }
            catch (Exception)
            {
                // Native unregister failures during shutdown must not prevent closing.
            }
        }

        public bool TryGetWorkAreaDip(out Size workArea)
        {
            workArea = Size.Empty;
            if (disposed || source.IsDisposed) return false;
            try
            {
                IntPtr hwnd = source.Handle;
                if (hwnd == IntPtr.Zero) return false;
                IntPtr monitor = MonitorFromWindow(hwnd, 2);
                if (monitor == IntPtr.Zero) return false;
                var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
                if (!GetMonitorInfo(monitor, ref info)) return false;

                var scale = VisualTreeHelper.GetDpi(canvas);
                if (scale.DpiScaleX <= 0 || scale.DpiScaleY <= 0) return false;
                double width = (info.Work.Right - info.Work.Left) / scale.DpiScaleX;
                double height = (info.Work.Bottom - info.Work.Top) / scale.DpiScaleY;
                if (width <= 0 || height <= 0) return false;
                workArea = new Size(width, height);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryAttribute(IntPtr hwnd, int attribute, int value)
        {
            try { return DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int)) >= 0; }
            catch (ExternalException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
            catch (DllNotFoundException) { return false; }
        }

        private static bool TryAccent(IntPtr hwnd, int state)
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                // ACCENT_POLICY uses AABBGGRR, unlike WPF's AARRGGBB.
                var policy = new AccentPolicy { State = state, Flags = 2, GradientColor = 0x30F2F7FA };
                int size = Marshal.SizeOf(typeof(AccentPolicy));
                buffer = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(policy, buffer, false);
                var data = new CompositionAttributeData { Attribute = WcaAccentPolicy, Data = buffer, Size = new IntPtr(size) };
                return SetWindowCompositionAttribute(hwnd, ref data);
            }
            catch (ExternalException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
            catch (DllNotFoundException) { return false; }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            }
        }

        // Measure the actual overhang on each edge. Some shells already constrain the
        // maximized window to the work area, in which case no extra inset is required.
        public Thickness MaximizedInsets()
        {
            var monitor = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetWindowRect(source.Handle, out RectNative window) ||
                !GetMonitorInfo(MonitorFromWindow(source.Handle, 2), ref monitor))
                return new Thickness(7);

            var scale = VisualTreeHelper.GetDpi(canvas);
            return new Thickness(Math.Max(0, monitor.Work.Left - window.Left) / scale.DpiScaleX,
                                 Math.Max(0, monitor.Work.Top - window.Top) / scale.DpiScaleY,
                                 Math.Max(0, window.Right - monitor.Work.Right) / scale.DpiScaleX,
                                 Math.Max(0, window.Bottom - monitor.Work.Bottom) / scale.DpiScaleY);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (deviceChangeTimer != null)
            {
                deviceChangeTimer.Stop();
                deviceChangeTimer.Tick -= DeviceChangeTimerTick;
                deviceChangeTimer = null;
            }
            UnregisterSessionNotification();
            LayoutChanged = null;
            GlassChanged = null;
            DeviceChanged = null;
            if (!source.IsDisposed) source.RemoveHook(WindowMessage);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy { public int State, Flags, GradientColor, AnimationId; }
        [StructLayout(LayoutKind.Sequential)]
        private struct CompositionAttributeData { public int Attribute; public IntPtr Data, Size; }
        [StructLayout(LayoutKind.Sequential)]
        private struct RectNative { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { public int Size; public RectNative Monitor, Work; public int Flags; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("dwmapi.dll")]
        private static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionAttributeData data);
        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RectNative rect);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int dwFlags);
        [DllImport("wtsapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);
    }
}
