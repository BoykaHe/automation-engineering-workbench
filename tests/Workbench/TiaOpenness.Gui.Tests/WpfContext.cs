using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using TiaOpenness.Gui;
using TiaOpenness.Gui.Localization;
using Xunit;

namespace TiaOpenness.Gui.Tests;

/// <summary>
/// One STA thread with a running dispatcher, shared by every test that touches WPF.
///
/// WPF objects can only be created on an STA thread, and <see cref="Application"/> is a
/// per-process singleton, so spinning up a thread per test would fail on the second one. The
/// real <see cref="App"/> is instantiated rather than a bare Application: that is what loads
/// App.xaml's merged dictionaries, so the tests check the resource set the product actually
/// ships instead of a list copied into the test project that would drift from it.
/// </summary>
public sealed class WpfContext : IDisposable
{
    private readonly Thread _thread;
    private Dispatcher? _dispatcher;
    private IntPtr _desktop;
    private Exception? _desktopFailure;
    private static readonly ConditionalWeakTable<Window, WindowMouseState> WindowMouse = new();

    static WpfContext()
    {
        // Product-created modal windows bypass ShowWindow; move them before their Loaded handlers run.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, args) =>
            {
                if (ReferenceEquals(sender, args.OriginalSource)) KeepOffscreen((Window)sender);
            }));
        EventManager.RegisterClassHandler(typeof(Window), Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(TrackMouse), true);
        EventManager.RegisterClassHandler(typeof(Window), Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(TrackMouse), true);
    }

    public WpfContext()
    {
        var ready = new ManualResetEventSlim();

        _thread = new Thread(() =>
        {
            try { _desktop = EnterOwnDesktop(); }
            catch (Exception error) { _desktopFailure = error; ready.Set(); return; }
            // A new input queue can inherit a held desktop button. Seed only this test thread's injected input state.
            SynchronizeMouse(MouseButtonState.Released);
            _dispatcher = Dispatcher.CurrentDispatcher;

            if (Application.Current is null)
            {
                var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
            }

            ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "wpf-test-ui",
        };

        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        if (!ready.Wait(TimeSpan.FromSeconds(30)))
        {
            throw new InvalidOperationException("The WPF test thread did not start.");
        }
        if (_desktopFailure != null) throw new InvalidOperationException("The WPF test thread has no desktop of its own.", _desktopFailure);
    }

    internal const string DesktopPrefix = "TiaOpenness.Gui.Tests.";

    /// <summary>
    /// Moves the new thread to a desktop that receives no user input. On the interactive desktop Windows replaces the keyboard
    /// state a test has set (<see cref="WithControlPressed"/>) as soon as the user presses any key or mouse button.
    /// </summary>
    private static IntPtr EnterOwnDesktop()
    {
        // The STA runtime start created a hidden COM window, and a thread that owns a window cannot change its desktop.
        CoUninitialize();
        try
        {
            var desktop = CreateDesktop(DesktopPrefix + Environment.ProcessId + "." + Guid.NewGuid().ToString("N"), null, IntPtr.Zero, 0,
                0x000F01FF /* DESKTOP_ALL_ACCESS */, IntPtr.Zero);
            if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (SetThreadDesktop(desktop)) return desktop;
            int code = Marshal.GetLastWin32Error();
            CloseDesktop(desktop);
            throw new Win32Exception(code);
        }
        finally { Marshal.ThrowExceptionForHR(CoInitializeEx(IntPtr.Zero, 2 /* COINIT_APARTMENTTHREADED */)); }
    }

    /// <summary>
    /// Runs on the UI thread; exceptions are re-thrown on the caller's thread. Work the test left queued (for example the
    /// window's deferred close after its asynchronous MCP detach) finishes before the next test starts.
    /// </summary>
    public void Run(Action action)
    {
        try { Ui().Invoke(action); }
        finally { Ui().Invoke(() => { }, DispatcherPriority.ContextIdle); }
    }

    public T Run<T>(Func<T> action)
    {
        try { return Ui().Invoke(action); }
        finally { Ui().Invoke(() => { }, DispatcherPriority.ContextIdle); }
    }

    /// <summary>
    /// Runs with the language forced, then puts it back. The catalogue is a process-wide
    /// singleton, so a test that leaves it in Chinese would quietly change the next one.
    /// </summary>
    public void RunWithLanguage(AppLanguage language, Action action) => Run(() =>
    {
        var previous = Loc.Current.Language;
        Loc.Current.Language = language;
        try
        {
            action();
        }
        finally
        {
            Loc.Current.Language = previous;
        }
    });

    internal static void Drain() => Drain(CancellationToken.None);

    private static void Drain(CancellationToken cancellation) =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle, cancellation);

    internal static void Settle(UIElement root, Func<bool>? ready = null, TimeSpan? timeout = null)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(10);
        using var deadline = new CancellationTokenSource(limit);
        while (true)
        {
            root.UpdateLayout();
            // A control that continually invalidates layout can starve the ContextIdle operation.
            try { Drain(deadline.Token); }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
            var invalid = FirstInvalidLayoutElement(root);
            if (invalid is null && ready?.Invoke() != false) return;
            if (deadline.IsCancellationRequested)
            {
                string reason = invalid is null ? "ready condition not met" : invalid.GetType().Name;
                if (invalid is FrameworkElement { Name.Length: > 0 } named) reason += $" '{named.Name}'";
                if (invalid != null)
                    reason += $" (Visibility={invalid.Visibility}, IsMeasureValid={invalid.IsMeasureValid}, "
                        + $"IsArrangeValid={invalid.IsArrangeValid})";
                throw new TimeoutException($"Layout did not settle within {limit}: {reason}.");
            }
        }
    }

    private static UIElement? FirstInvalidLayoutElement(DependencyObject node)
    {
        if (node is UIElement element)
        {
            if (element.Visibility == Visibility.Collapsed) return null;
            if (!element.IsMeasureValid || !element.IsArrangeValid) return element;
        }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var invalid = FirstInvalidLayoutElement(VisualTreeHelper.GetChild(node, i));
            if (invalid != null) return invalid;
        }
        return null;
    }

    internal static void UseDesignSize(MainWindow window)
    {
        var markup = SourceScan.Markup.Single(file => file.Name.EndsWith(".MainWindow.xaml", StringComparison.Ordinal));
        var design = XElement.Parse(markup.Text);
        double width = (double)design.Attribute("Width")!, height = (double)design.Attribute("Height")!;
        var workArea = MainWindow.StartupWorkArea();
        Assert.Equal(MainWindow.ClampStartupDimension(width, window.MinWidth, workArea.Width), window.Width);
        Assert.Equal(MainWindow.ClampStartupDimension(height, window.MinHeight, workArea.Height), window.Height);
        window.Width = width;
        window.Height = height;
    }

    internal static void ShowWindow(Window window)
    {
        KeepOffscreen(window);
        var interop = new WindowInteropHelper(window);
        bool creatingWindow = interop.Handle == IntPtr.Zero;
        var requested = (window.Width, window.Height);
        window.Show();
        if (!creatingWindow) return;

        // The first Show can replace the requested dimensions before the HWND is available to hook.
        HwndSource.FromHwnd(interop.Handle).AddHook(AllowOffscreenSize);
        if (double.IsFinite(requested.Width) && requested.Width != window.Width)
            window.SetCurrentValue(FrameworkElement.WidthProperty, requested.Width);
        if (double.IsFinite(requested.Height) && requested.Height != window.Height)
            window.SetCurrentValue(FrameworkElement.HeightProperty, requested.Height);
    }

    private static IntPtr AllowOffscreenSize(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmGetMinMaxInfo = 0x0024;
        if (message == WmGetMinMaxInfo && HwndSource.FromHwnd(hwnd)?.RootVisual is Window window)
        {
            var limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            var dpi = VisualTreeHelper.GetDpi(window);
            if (double.IsFinite(window.Width))
                limits.MaxTrackSize.X = Math.Max(limits.MaxTrackSize.X, (int)Math.Ceiling(window.Width * dpi.DpiScaleX));
            if (double.IsFinite(window.Height))
                limits.MaxTrackSize.Y = Math.Max(limits.MaxTrackSize.Y, (int)Math.Ceiling(window.Height * dpi.DpiScaleY));
            // Let WPF apply the window's own MinWidth/MaxWidth and height constraints to these limits.
            Marshal.StructureToPtr(limits, lParam, false);
        }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        internal System.Drawing.Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    private static void KeepOffscreen(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = SystemParameters.VirtualScreenLeft - 10000;
        window.Top = SystemParameters.VirtualScreenTop - 10000;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
    }

    internal static void PressSpace(ButtonBase button)
    {
        bool clicked = false;
        RoutedEventHandler onClick = (_, _) => clicked = true;
        button.AddHandler(ButtonBase.ClickEvent, onClick, true);
        try
        {
            PressSpace(ReadMouse, () =>
            {
                clicked = false;
                RaiseKey(Keyboard.KeyDownEvent);
                var down = ReadMouse();
                bool captured = button.IsMouseCaptured;
                RaiseKey(Keyboard.KeyUpEvent);
                return new SpacePressResult(clicked, captured, down, ReadMouse());
            }, releaseCapture: ReleaseCapture);
        }
        finally
        {
            ReleaseCapture();
            button.RemoveHandler(ButtonBase.ClickEvent, onClick);
        }

        void RaiseKey(RoutedEvent routedEvent)
        {
            // Capture on Space down can refresh native input. ButtonBase reads it again on Space up.
            SynchronizeMouse(ReadLeftButton(button));
            button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(button), 0, Key.Space) { RoutedEvent = routedEvent });
        }
        SpaceMouseState ReadMouse() => new(ReadLeftButton(button), Mouse.Captured);
        void ReleaseCapture()
        {
            if (button.IsMouseCaptured) button.ReleaseMouseCapture();
        }
    }

    // These are routed test-window events, independent of a physical button held on the interactive desktop.
    internal static MouseButtonState ReadLeftButton(FrameworkElement element) =>
        Window.GetWindow(element) is { } window && WindowMouse.TryGetValue(window, out var state)
            ? state.LeftButton : MouseButtonState.Released;

    private static void TrackMouse(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton == MouseButton.Left)
            WindowMouse.GetValue((Window)sender, _ => new()).LeftButton = args.RoutedEvent == Mouse.PreviewMouseDownEvent
                ? MouseButtonState.Pressed : MouseButtonState.Released;
    }

    private sealed class WindowMouseState
    {
        internal MouseButtonState LeftButton;
    }

    private static void SynchronizeMouse(MouseButtonState leftButton)
    {
        var keys = new byte[256];
        if (leftButton == MouseButtonState.Pressed) keys[0x01 /* VK_LBUTTON */] = 0x80;
        if (!SetKeyboardState(keys)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    internal static void WithControlPressed(Action action, bool shift = false)
    {
        var previous = new byte[256];
        if (!GetKeyboardState(previous)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var pressed = (byte[])previous.Clone();
        pressed[KeyInterop.VirtualKeyFromKey(Key.LeftCtrl)] |= 0x80;
        pressed[0x11 /* VK_CONTROL */] |= 0x80;
        if (shift)
        {
            pressed[KeyInterop.VirtualKeyFromKey(Key.LeftShift)] |= 0x80;
            pressed[0x10 /* VK_SHIFT */] |= 0x80;
        }
        if (!SetKeyboardState(pressed)) throw new Win32Exception(Marshal.GetLastWin32Error());
        bool restored;
        try { action(); }
        finally { restored = SetKeyboardState(previous); }
        if (!restored) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoInitializeEx(IntPtr reserved, uint apartment);

    [DllImport("user32.dll", EntryPoint = "CreateDesktopW", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr CreateDesktop(string name, string? device, IntPtr mode, uint flags, uint access, IntPtr security);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadDesktop(IntPtr desktop);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetKeyboardState([Out] byte[] keys);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetKeyboardState(byte[] keys);

    // The input seam keeps contention tests deterministic; the real path above always raises both Space events.
    internal static void PressSpace(Func<SpaceMouseState> readMouse, Func<SpacePressResult> press,
        TimeProvider? clock = null, Action<TimeSpan>? wait = null, Action? releaseCapture = null)
    {
        clock ??= TimeProvider.System;
        wait ??= WaitForInput;
        long started = clock.GetTimestamp();
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            SpaceMouseState mouse;
            while ((mouse = readMouse()).LeftButton == MouseButtonState.Pressed)
            {
                var remaining = TimeSpan.FromSeconds(5) - clock.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero)
                    throw new InvalidOperationException($"Space could not wait for the left button to be released within 5 s; {Describe(mouse)}.");
                wait(remaining < TimeSpan.FromMilliseconds(10) ? remaining : TimeSpan.FromMilliseconds(10));
            }

            SpacePressResult result;
            try { result = press(); }
            finally { releaseCapture?.Invoke(); }
            if (result.Clicked) return;
            bool contention = !result.CaptureAcquired || result.AfterKeyDown.LeftButton == MouseButtonState.Pressed
                || result.AfterKeyUp.LeftButton == MouseButtonState.Pressed;
            string reason = $"capture acquired={result.CaptureAcquired}; key down: {Describe(result.AfterKeyDown)}; key up: {Describe(result.AfterKeyUp)}";
            if (!contention || attempt == 3)
                throw new InvalidOperationException($"Space did not click after {attempt} attempt(s); {reason}.");
        }
    }

    internal static void WaitForDecisionGuard(Views.ApprovalsDrawer view)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (view.DecisionGuard.ClickGuardActive && elapsed.Elapsed < TiaMcp.Tests.Shared.TestDeadlines.Hang)
            WaitForInput(TimeSpan.FromMilliseconds(20));
        Assert.False(view.DecisionGuard.ClickGuardActive);
    }

    internal static void WaitForInput(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = duration };
        timer.Tick += (_, _) => frame.Continue = false;
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
    }

    private static string Describe(SpaceMouseState mouse)
    {
        string owner = mouse.CaptureOwner switch
        {
            FrameworkElement element => $"{element.GetType().Name} '{element.Name}'",
            null => "<none in WPF>",
            _ => mouse.CaptureOwner.GetType().Name,
        };
        return $"left button={mouse.LeftButton}, capture owner={owner}";
    }

    internal readonly record struct SpaceMouseState(MouseButtonState LeftButton, IInputElement? CaptureOwner);
    internal readonly record struct SpacePressResult(bool Clicked, bool CaptureAcquired,
        SpaceMouseState AfterKeyDown, SpaceMouseState AfterKeyUp);

    internal static void Complete(System.Threading.Tasks.Task task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(5), DispatcherPriority.Background, (_, _) =>
            { if (task.IsCompleted) frame.Continue = false; }, Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame); timer.Stop();
        }
        task.GetAwaiter().GetResult(); Drain();
    }

    private Dispatcher Ui()
        => _dispatcher ?? throw new InvalidOperationException("The WPF test thread has no dispatcher.");

    /// <summary>
    /// Waits for the dispatcher to finish tearing down its windows. Returning right after the shutdown
    /// request let the test host exit while the STA thread still ran window procedures, which the CLR
    /// reports as a crash ("managed code after the runtime thread state has been destroyed").
    /// </summary>
    public void Dispose()
    {
        if (_dispatcher is null) return;
        _dispatcher.InvokeShutdown();
        // Windows refuses to close a desktop that a thread still uses.
        if (_thread.Join(TimeSpan.FromSeconds(30))) CloseDesktop(_desktop);
    }
}

[CollectionDefinition(WpfCollection.Name)]
public sealed class WpfCollection : ICollectionFixture<WpfContext>
{
    public const string Name = "wpf";
}
