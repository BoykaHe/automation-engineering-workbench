using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Xunit;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public sealed class WpfContextTests(WpfContext wpf)
{
    [Fact]
    public void Settle_returns_with_every_element_measured_and_arranged()
    {
        wpf.Run(() =>
        {
            var panel = new StackPanel();
            var root = new Border { Child = panel };
            foreach (string text in new[] { "A label long enough to wrap across lines", "Second label", "Third label" })
                panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            root.Measure(new Size(80, 300));
            root.Arrange(new Rect(0, 0, 80, 300));
            foreach (UIElement leaf in panel.Children) leaf.InvalidateMeasure();

            WpfContext.Settle(root);

            Assert.True(root.IsMeasureValid && root.IsArrangeValid);
            Assert.All(DesktopCapture.Descendants<UIElement>(root), element => Assert.True(element.IsMeasureValid && element.IsArrangeValid));
            Assert.True(((TextBlock)panel.Children[0]).ActualHeight > 0);
        });
    }

    [Fact]
    public void Settle_ignores_collapsed_subtrees()
    {
        wpf.Run(() =>
        {
            var contents = new StackPanel();
            var nested = new TextBlock { Text = "Inside the collapsed border" };
            contents.Children.Add(nested);
            var collapsed = new Border { Visibility = Visibility.Collapsed, Child = contents };
            var visible = new TextBlock { Text = "Visible sibling" };
            var root = new StackPanel { Children = { collapsed, visible } };
            root.Measure(new Size(200, 100));
            root.Arrange(new Rect(0, 0, 200, 100));
            visible.InvalidateMeasure();

            WpfContext.Settle(root, timeout: TimeSpan.FromSeconds(1));

            Assert.True(root.IsMeasureValid && root.IsArrangeValid);
            Assert.True(visible.IsMeasureValid && visible.IsArrangeValid);
            Assert.False(nested.IsMeasureValid);
        });
    }

    [Fact]
    public void Settle_waits_for_the_ready_condition()
    {
        wpf.Run(() =>
        {
            const string updated = "The new label takes up more space";
            var label = new TextBlock { Text = "A", HorizontalAlignment = HorizontalAlignment.Left };
            var root = new Border { Child = label };
            root.Measure(new Size(400, 100));
            root.Arrange(new Rect(0, 0, 400, 100));
            double original = label.ActualWidth;

            WpfContext.Settle(root, () =>
            {
                if (label.Text == updated) return true;
                label.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => label.Text = updated));
                return false;
            });

            Assert.Equal(updated, label.Text);
            Assert.True(label.ActualWidth > original);
        });
    }

    [Theory]
    [InlineData(Visibility.Visible)]
    [InlineData(Visibility.Hidden)]
    public void Settle_times_out_naming_the_element(Visibility visibility)
    {
        wpf.Run(() =>
        {
            var leaf = new InvalidatingElement { Name = "UnsettledLeaf", Visibility = visibility };
            var root = new Border { Child = leaf };
            try
            {
                root.Measure(new Size(100, 100));
                root.Arrange(new Rect(0, 0, 100, 100));
                var error = Assert.Throws<TimeoutException>(() => WpfContext.Settle(root, timeout: TimeSpan.FromMilliseconds(100)));
                Assert.Contains(nameof(InvalidatingElement), error.Message);
                Assert.Contains(leaf.Name, error.Message);
            }
            finally { leaf.KeepInvalidating = false; }
        });
    }

    private sealed class InvalidatingElement : FrameworkElement
    {
        internal bool KeepInvalidating { get; set; } = true;

        protected override Size MeasureOverride(Size availableSize)
        {
            if (KeepInvalidating) InvalidateMeasure();
            return new Size(40, 20);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            // WPF ignores self-invalidation during measure. Invalidate again once measure has finished.
            if (KeepInvalidating) InvalidateMeasure();
            return finalSize;
        }
    }

    [Fact]
    public void The_wpf_thread_runs_on_a_desktop_without_user_input()
    {
        wpf.Run(() =>
        {
            var name = new System.Text.StringBuilder(256);
            Assert.True(GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2 /* UOI_NAME */, name,
                name.Capacity * sizeof(char), out _));
            Assert.StartsWith(WpfContext.DesktopPrefix, name.ToString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Offscreen_window_honours_requested_dimensions_beyond_the_virtual_screen()
    {
        wpf.Run(() =>
        {
            double width = SystemParameters.VirtualScreenWidth + 400;
            double height = SystemParameters.VirtualScreenHeight + 400;
            var window = new Window { Width = width, Height = height };
            try
            {
                WpfContext.ShowWindow(window);
                WpfContext.Drain();
                Assert.Equal(width, window.ActualWidth);
                Assert.Equal(height, window.ActualHeight);
                window.Width = 1360;
                window.Height = 812;
                WpfContext.Drain();
                Assert.Equal(1360, window.ActualWidth);
                Assert.Equal(812, window.ActualHeight);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Window_left_button_stays_released_when_the_native_button_state_changes_without_capture()
    {
        wpf.Run(() =>
        {
            var window = new Window { Width = 160, Height = 100 };
            try
            {
                WpfContext.ShowWindow(window);
                WpfContext.Drain();
                Assert.True(window.Left + window.ActualWidth < SystemParameters.VirtualScreenLeft);
                Assert.True(window.Top + window.ActualHeight < SystemParameters.VirtualScreenTop);
                Assert.Null(Mouse.Captured);
                var keys = new byte[256];
                Assert.True(SetKeyboardState(keys));
                Assert.Equal(MouseButtonState.Released, WpfContext.ReadLeftButton(window));
                keys[0x01 /* VK_LBUTTON */] = 0x80;
                Assert.True(SetKeyboardState(keys));
                Assert.NotEqual(0, GetKeyState(0x01) & 0x8000);
                Assert.Equal(MouseButtonState.Released, WpfContext.ReadLeftButton(window));
                Assert.Null(Mouse.Captured);
            }
            finally { Assert.True(SetKeyboardState(new byte[256])); window.Close(); }
        });
    }

    [Fact]
    public void Left_button_is_released_for_popup_content_without_a_window()
    {
        wpf.Run(() =>
        {
            var button = new Button();
            var popup = new Popup { Child = button, IsOpen = true };
            try
            {
                Assert.Null(Window.GetWindow(button));
                Assert.Equal(MouseButtonState.Released, WpfContext.ReadLeftButton(button));
            }
            finally { popup.IsOpen = false; }
        });
    }

    [Fact]
    public void Space_uses_window_input_even_when_the_native_queue_inherited_a_pressed_button()
    {
        wpf.Run(() =>
        {
            var button = new Button();
            var window = new Window { Content = button, Width = 160, Height = 100 };
            try
            {
                WpfContext.ShowWindow(window); window.Activate(); WpfContext.Drain(); button.Focus();
                var keys = new byte[256];
                keys[0x01] = 0x80;
                Assert.True(SetKeyboardState(keys));
                Assert.NotEqual(0, GetKeyState(0x01) & 0x8000);
                Assert.Equal(MouseButtonState.Released, WpfContext.ReadLeftButton(button));
                WpfContext.PressSpace(button);
                Assert.Equal(0, GetKeyState(0x01) & 0x8000);
                Assert.False(button.IsMouseCaptured);
            }
            finally { Assert.True(SetKeyboardState(new byte[256])); window.Close(); }
        });
    }

    [Fact]
    public void Space_key_up_uses_window_input_when_capture_changes_the_native_button_state()
    {
        wpf.Run(() =>
        {
            var (window, _, _) = WorkbenchControlTests.Window();
            window.ShowToast(ViewModels.ToastKind.Warning, Localization.LocalizedText.Literal("sticky"), "fixture", sticky: true);
            window.UpdateLayout();
            var button = window.ToastClose;
            int clicks = 0;
            bool captured = false;
            button.Click += (_, _) => clicks++;
            button.AddHandler(Keyboard.KeyDownEvent, new KeyEventHandler((_, _) =>
            {
                captured = button.IsMouseCaptured;
                var keys = new byte[256];
                keys[0x01] = 0x80;
                Assert.True(SetKeyboardState(keys));
                Assert.NotEqual(0, GetKeyState(0x01) & 0x8000);
                Assert.Equal(MouseButtonState.Pressed, Mouse.LeftButton);
                Assert.Equal(MouseButtonState.Released, WpfContext.ReadLeftButton(button));
            }), true);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            try
            {
                // Activate the offscreen window's mouse provider without moving the desktop cursor.
                Assert.Equal(IntPtr.Zero, GetCapture());
                SetCapture(hwnd);
                Assert.Equal(hwnd, GetCapture());
                SendMessage(hwnd, 0x0200 /* WM_MOUSEMOVE */, IntPtr.Zero, 0x00010001);
                Assert.True(button.Focus());
                WpfContext.PressSpace(button);
                Assert.True(captured);
                Assert.Equal(1, clicks);
                Assert.False(button.IsMouseCaptured);
                Assert.Equal(0, GetKeyState(0x01) & 0x8000);
            }
            finally
            {
                if (GetCapture() == hwnd) ReleaseCapture();
                Assert.True(SetKeyboardState(new byte[256]));
                window.Close();
            }
        });
    }

    [Fact]
    public void Space_waits_for_its_own_window_release_and_other_windows_keep_their_input_state()
    {
        wpf.Run(() =>
        {
            var button = new Button();
            var window = new Window { Content = button, Width = 160, Height = 100 };
            var other = new Window { Width = 160, Height = 100 };
            try
            {
                WpfContext.ShowWindow(window); WpfContext.ShowWindow(other);
                window.Activate(); WpfContext.Drain(); button.Focus();
                foreach (var target in new[] { window, other })
                    target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                        { RoutedEvent = Mouse.PreviewMouseDownEvent });
                Assert.Equal(MouseButtonState.Pressed, WpfContext.ReadLeftButton(button));
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                    window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                        { RoutedEvent = Mouse.PreviewMouseUpEvent })));
                WpfContext.PressSpace(button);
                Assert.Equal(MouseButtonState.Released, WpfContext.ReadLeftButton(button));
                Assert.Equal(MouseButtonState.Pressed, WpfContext.ReadLeftButton(other));
            }
            finally { window.Close(); other.Close(); }
        });
    }

    [Fact]
    public void Space_wait_pumps_the_queued_mouse_release()
    {
        wpf.Run(() =>
        {
            bool pressed = true;
            int attempts = 0;
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => pressed = false));
            WpfContext.PressSpace(() => State(pressed), () =>
            {
                attempts++;
                Assert.False(pressed);
                return new(true, true, Released, Released);
            });
            Assert.Equal(1, attempts);
        });
    }

    [Fact]
    public void Test_windows_are_offscreen_before_their_native_source_is_created()
    {
        wpf.Run(() =>
        {
            var window = new Window { Width = 160, Height = 100, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            bool checkedSource = false;
            window.SourceInitialized += (_, _) =>
            {
                Assert.True(window.Left + window.Width < SystemParameters.VirtualScreenLeft);
                Assert.True(window.Top + window.Height < SystemParameters.VirtualScreenTop);
                Assert.False(window.ShowInTaskbar);
                Assert.False(window.ShowActivated);
                Assert.Equal(WindowStartupLocation.Manual, window.WindowStartupLocation);
                checkedSource = true;
            };
            try
            {
                WpfContext.ShowWindow(window);
                WpfContext.Drain();
                Assert.True(checkedSource);
                Assert.True(window.Left + window.ActualWidth < SystemParameters.VirtualScreenLeft);
                Assert.True(window.Top + window.ActualHeight < SystemParameters.VirtualScreenTop);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Space_releases_capture_left_by_an_aborted_press()
    {
        wpf.Run(() =>
        {
            var button = new AbortedSpaceButton();
            int presses = 0, releases = 0;
            Assert.Throws<InvalidOperationException>(() => WpfContext.PressSpace(() => Released, () =>
            {
                Assert.False(button.IsMouseCaptured);
                presses++;
                return button.Press();
            }, releaseCapture: () =>
            {
                Assert.True(button.IsMouseCaptured);
                releases++;
                button.ReleaseCapture();
            }));
            Assert.True(button.CapturedOnKeyUp);
            Assert.False(button.IsMouseCaptured);
            Assert.NotSame(button, Mouse.Captured);
            Assert.Equal(3, presses);
            Assert.Equal(3, releases);
        });
    }

    [Fact]
    public void Space_releases_capture_when_key_delivery_throws()
    {
        var button = new AbortedSpaceButton();
        var expected = new InvalidOperationException("Interrupted key delivery");
        var actual = Assert.Throws<InvalidOperationException>(() => WpfContext.PressSpace(() => Released, () =>
        {
            button.Press();
            throw expected;
        }, releaseCapture: button.ReleaseCapture));
        Assert.Same(expected, actual);
        Assert.False(button.IsMouseCaptured);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void Space_retries_only_the_failed_mouse_contended_press(bool captured, bool downPressed, bool upPressed)
    {
        int attempts = 0;
        WpfContext.PressSpace(() => Released, () => ++attempts == 1
            ? new(false, captured, State(downPressed), State(upPressed))
            : new(true, true, Released, Released), wait: _ => Assert.Fail("A released mouse needs no wait."));
        Assert.Equal(2, attempts);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Space_reports_mouse_and_capture_after_three_failed_presses(bool captured, bool pressed)
    {
        wpf.Run(() =>
        {
            var owner = new Button { Name = "OtherCaptureOwner" };
            var state = new WpfContext.SpaceMouseState(pressed ? MouseButtonState.Pressed : MouseButtonState.Released, owner);
            int attempts = 0;
            var error = Assert.Throws<InvalidOperationException>(() => WpfContext.PressSpace(() => Released, () =>
            {
                attempts++;
                return new(false, captured, state, state);
            }));
            Assert.Equal(3, attempts);
            Assert.Contains("after 3 attempt(s)", error.Message);
            Assert.Contains($"left button={state.LeftButton}", error.Message);
            Assert.Contains("capture owner=Button 'OtherCaptureOwner'", error.Message);
            Assert.Contains($"capture acquired={captured}", error.Message);
        });
    }

    [Fact]
    public void Space_does_not_retry_a_failure_without_mouse_contention()
    {
        int attempts = 0;
        var error = Assert.Throws<InvalidOperationException>(() => WpfContext.PressSpace(() => Released, () =>
        {
            attempts++;
            return new(false, true, Released, Released);
        }));
        Assert.Equal(1, attempts);
        Assert.Contains("left button=Released", error.Message);
        Assert.Contains("capture acquired=True", error.Message);
        Assert.Contains("capture owner=<none in WPF>", error.Message);
    }

    [Fact]
    public void Space_waits_in_small_steps_until_release_before_each_press()
    {
        var clock = new TestClock();
        int waits = 0, attempts = 0;
        WpfContext.PressSpace(() => State(waits < (attempts + 1) * 2), () =>
        {
            attempts++;
            return new(attempts == 2, false, Released, Released);
        }, clock, duration =>
        {
            Assert.Equal(TimeSpan.FromMilliseconds(10), duration);
            waits++;
            clock.Advance(duration);
        });
        Assert.Equal(2, attempts);
        Assert.Equal(4, waits);
    }

    [Fact]
    public void Space_fails_after_five_seconds_without_pressing_a_held_mouse()
    {
        var clock = new TestClock();
        int attempts = 0, waits = 0;
        var error = Assert.Throws<InvalidOperationException>(() => WpfContext.PressSpace(() => State(true), () =>
        {
            attempts++;
            return new(true, true, Released, Released);
        }, clock, duration =>
        {
            Assert.InRange(duration, TimeSpan.FromTicks(1), TimeSpan.FromMilliseconds(10));
            waits++;
            clock.Advance(duration);
        }));
        Assert.Equal(0, attempts);
        Assert.Equal(500, waits);
        Assert.Equal(TimeSpan.FromSeconds(5).Ticks, clock.GetTimestamp());
        Assert.Contains("within 5 s", error.Message);
        Assert.Contains("left button=Pressed", error.Message);
        Assert.Contains("capture owner=<none in WPF>", error.Message);
    }

    [Fact]
    public void Space_on_a_focused_button_raises_both_keys_and_clicks_once_per_press()
    {
        wpf.Run(() =>
        {
            var button = new Button { Content = "Space fixture" };
            var window = new Window { Content = button, Width = 160, Height = 100 };
            var keys = new List<RoutedEvent>();
            int clicks = 0;
            button.AddHandler(Keyboard.KeyDownEvent, new KeyEventHandler((_, e) =>
            {
                Assert.Equal(Key.Space, e.Key);
                keys.Add(e.RoutedEvent);
            }), true);
            button.AddHandler(Keyboard.KeyUpEvent, new KeyEventHandler((_, e) =>
            {
                Assert.Equal(Key.Space, e.Key);
                keys.Add(e.RoutedEvent);
            }), true);
            button.Click += (_, _) => clicks++;
            try
            {
                WpfContext.ShowWindow(window); window.Activate(); WpfContext.Drain();
                button.Focus();
                Assert.Same(button, Keyboard.FocusedElement);
                WpfContext.PressSpace(button);
                Assert.Equal(1, clicks);
                WpfContext.PressSpace(button);
                Assert.Equal(2, clicks);
                Assert.Equal(new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent, Keyboard.KeyDownEvent, Keyboard.KeyUpEvent }, keys);
            }
            finally { window.Close(); }
        });
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetThreadDesktop(uint threadId);

    [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, System.Text.StringBuilder value, int length, out int needed);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetCapture();

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SetCapture(IntPtr hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern short GetKeyState(int virtualKey);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetKeyboardState(byte[] keys);

    private static WpfContext.SpaceMouseState Released => State(false);
    private static WpfContext.SpaceMouseState State(bool pressed) => new(pressed ? MouseButtonState.Pressed : MouseButtonState.Released, null);

    private sealed class TestClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        internal void Advance(TimeSpan duration) => _ticks += duration.Ticks;
    }

    private sealed class AbortedSpaceButton
    {
        internal bool CapturedOnKeyUp { get; private set; }
        internal bool IsMouseCaptured { get; private set; }
        internal WpfContext.SpacePressResult Press()
        {
            IsMouseCaptured = true;
            CapturedOnKeyUp = IsMouseCaptured;
            return new(false, true, State(true), Released);
        }
        internal void ReleaseCapture() => IsMouseCaptured = false;
    }
}
