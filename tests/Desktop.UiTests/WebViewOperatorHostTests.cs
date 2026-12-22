using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using Testumgebung.Desktop.Views;
using Testumgebung.Domain.Definitions;

namespace Testumgebung.Desktop.UiTests;

public sealed class WebViewRuntimeFactAttribute : FactAttribute
{
    public WebViewRuntimeFactAttribute()
    {
        if (!WebViewOperatorHost.RuntimeAvailable())
            Skip = "Microsoft Edge WebView2 Runtime fehlt; Browserintegration nicht ausführbar.";
    }
}

public sealed class WebViewOperatorHostTests
{
    private const string Page = """
        <!DOCTYPE html><html><body>
        <script>
        (async () => {
          const prior = localStorage.getItem('test');
          localStorage.setItem('test','stored');
          let externalBlocked = false;
          try { await fetch('https://example.com/'); } catch { externalBlocked = true; }
          const data = await (await fetch('asset.json')).json();
          chrome.webview.postMessage({ prior, externalBlocked, data });
        })();
        </script></body></html>
        """;
    private static OperatorViewDefinition View() => new("test",
        [new("index.html", Encoding.UTF8.GetBytes(Page)), new("asset.json", Encoding.UTF8.GetBytes("123"))]);

    [Fact]
    public void Composition_control_is_a_keyboard_target_without_autofocusing_on_creation()
    {
        Sta.Run(_ =>
        {
            var control = WebViewOperatorHost.CreateInputControl();
            try
            {
                Assert.True(control.Focusable);
                Assert.True(control.IsTabStop);
                Assert.Equal(Visibility.Hidden, control.Visibility);
                Assert.False(control.IsKeyboardFocusWithin);
            }
            finally { control.Dispose(); }
        });
    }

    [Theory]
    [InlineData(FocusNavigationDirection.First)]
    [InlineData(FocusNavigationDirection.Next)]
    [InlineData(FocusNavigationDirection.Previous)]
    public void Focus_is_forwarded_to_the_native_browser_without_reentering_it(FocusNavigationDirection direction)
    {
        Sta.Run(_ =>
        {
            var browser = new FocusProbe();
            Assert.True(WebViewOperatorHost.EnterBrowser(browser, direction));
            Assert.Equal(direction, Assert.Single(browser.Entries));
            browser.Focused = true;
            Assert.True(WebViewOperatorHost.EnterBrowser(browser, FocusNavigationDirection.First));
            Assert.Single(browser.Entries);
        });
    }

    [Theory]
    [InlineData(ModifierKeys.None, FocusNavigationDirection.Next)]
    [InlineData(ModifierKeys.Control, FocusNavigationDirection.Next)]
    [InlineData(ModifierKeys.Shift, FocusNavigationDirection.Previous)]
    [InlineData(ModifierKeys.Shift | ModifierKeys.Control, FocusNavigationDirection.Previous)]
    public void Keyboard_navigation_enters_the_browser_in_the_requested_direction(
        ModifierKeys modifiers, FocusNavigationDirection expected)
    {
        Sta.Run(_ =>
        {
            var browser = new FocusProbe();
            WebViewOperatorHost.FocusOnKeyboardNavigation(browser, browser, MouseButtonState.Released, modifiers);
            Assert.Equal(expected, Assert.Single(browser.Entries));

            browser.Focused = true;
            WebViewOperatorHost.FocusOnKeyboardNavigation(browser, browser, MouseButtonState.Released, modifiers);
            Assert.Single(browser.Entries);
        });
    }

    [Theory]
    [InlineData(false, MouseButtonState.Released)]
    [InlineData(false, MouseButtonState.Pressed)]
    [InlineData(true, MouseButtonState.Pressed)]
    public void Keyboard_navigation_does_not_steal_focus_from_another_element_or_a_mouse_click(
        bool browserIsNewFocus, MouseButtonState leftButton)
    {
        Sta.Run(_ =>
        {
            var browser = new FocusProbe();
            var newFocus = browserIsNewFocus ? (object)browser : new Button();
            WebViewOperatorHost.FocusOnKeyboardNavigation(browser, newFocus, leftButton, ModifierKeys.None);
            Assert.Empty(browser.Entries);
        });
    }

    [Fact]
    public void Tab_or_native_focus_transfer_cancels_the_click_retry_but_window_focus_loss_does_not()
    {
        Sta.Run(_ =>
        {
            using var control = new WebView2CompositionControl { Visibility = Visibility.Hidden };
            using var source = new HwndSource(new HwndSourceParameters("Focus recovery test"));
            var native = new Button();
            var grid = new Grid();
            grid.Children.Add(control);
            grid.Children.Add(native);
            var window = new Window { Content = grid };
            var recovery = new WebViewOperatorHost.PointerFocusRecovery(control);
            try
            {
                Assert.Same(window, Window.GetWindow(control));
                void RaiseKey(Key key) => native.RaiseEvent(new KeyEventArgs(
                    Keyboard.PrimaryDevice, source, Environment.TickCount, key)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                    Handled = true,
                });
                void RaiseFocus(UIElement target) => target.RaiseEvent(new KeyboardFocusChangedEventArgs(
                    Keyboard.PrimaryDevice, Environment.TickCount, control, target)
                {
                    RoutedEvent = Keyboard.GotKeyboardFocusEvent,
                    Handled = true,
                });

                recovery.Queue();
                RaiseKey(Key.A);
                Assert.True(recovery.IsPending);
                RaiseFocus(window);
                Assert.True(recovery.IsPending);
                RaiseKey(Key.Tab);
                Assert.False(recovery.IsPending);

                // A new click may recover native focus again, but an actual
                // native target selected by traversal must win even without a key event.
                recovery.Queue();
                Assert.True(recovery.IsPending);
                RaiseFocus(native);
                Assert.False(recovery.IsPending);
            }
            finally
            {
                recovery.Cancel();
                window.Content = null;
                window.Close();
            }
        });
    }

    [Fact]
    public void Pointer_retry_only_yields_to_another_wpf_focus_target()
    {
        Sta.Run(_ =>
        {
            var browser = new Button();
            var window = new Window();
            var native = new Button();
            try
            {
                Assert.False(WebViewOperatorHost.PointerFocusRecovery.HasOtherFocusTarget(null, browser, window, false));
                Assert.False(WebViewOperatorHost.PointerFocusRecovery.HasOtherFocusTarget(browser, browser, window, false));
                Assert.False(WebViewOperatorHost.PointerFocusRecovery.HasOtherFocusTarget(window, browser, window, false));
                Assert.False(WebViewOperatorHost.PointerFocusRecovery.HasOtherFocusTarget(native, browser, window, true));
                Assert.True(WebViewOperatorHost.PointerFocusRecovery.HasOtherFocusTarget(native, browser, window, false));
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(true, true, true, true, true)]
    [InlineData(false, true, true, true, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(true, true, true, false, false)]
    public void Pointer_focus_recovery_requires_an_active_and_still_eligible_browser(
        bool inputEnabled, bool pointerOverBrowser, bool buttonReleased, bool windowActive, bool expected)
        => Assert.Equal(expected, WebViewOperatorHost.CanRecoverPointerFocus(
            inputEnabled, pointerOverBrowser, buttonReleased, windowActive));

    private sealed class FocusProbe : IKeyboardInputSink
    {
        public bool Focused { get; set; }
        public List<FocusNavigationDirection> Entries { get; } = [];
        public IKeyboardInputSite KeyboardInputSite { get; set; } = null!;
        public bool HasFocusWithin() => Focused;
        public bool TabInto(TraversalRequest request)
        {
            Entries.Add(request.FocusNavigationDirection);
            return true;
        }

        public bool OnMnemonic(ref MSG msg, ModifierKeys modifiers) => false;
        public bool TranslateAccelerator(ref MSG msg, ModifierKeys modifiers) => false;
        public bool TranslateChar(ref MSG msg, ModifierKeys modifiers) => false;
        public IKeyboardInputSite RegisterKeyboardInputSink(IKeyboardInputSink sink) => throw new NotSupportedException();
    }

    [WebViewRuntimeFact]
    public void Embedded_resources_and_storage_are_isolated_in_real_composition_control()
    {
        Sta.Run(dispatcher =>
        {
            var surface = new ContentControl();
            var native = new Button { Content = "Native overlay", VerticalAlignment = VerticalAlignment.Top };
            var grid = new Grid();
            grid.Children.Add(surface);
            grid.Children.Add(native);
            var window = new Window { Content = grid, Width = 480, Height = 320, ShowInTaskbar = false };
            using var host = new WebViewOperatorHost(surface);
            window.Show();
            try
            {
                for (var i = 0; i < 2; i++)
                {
                    var message = new TaskCompletionSource<string>();
                    void Received(object? sender, Testumgebung.Presentation.ViewModels.OperatorViewMessageEventArgs e)
                        => message.TrySetResult(e.Json);
                    host.MessageReceived += Received;
                    Wait(dispatcher, host.OpenAsync(View()), "Controller öffnen", TimeSpan.FromSeconds(90));
                    Wait(dispatcher, message.Task);
                    using var json = JsonDocument.Parse(message.Task.Result);
                    Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("prior").ValueKind);
                    Assert.True(json.RootElement.GetProperty("externalBlocked").GetBoolean());
                    Assert.Equal(123, json.RootElement.GetProperty("data").GetInt32());
                    var control = Assert.IsType<WebView2CompositionControl>(surface.Content);
                    Assert.True(native.IsVisible);
                    var popup = new TaskCompletionSource<bool>();
                    control.CoreWebView2.NewWindowRequested += (_, e) => popup.TrySetResult(e.Handled);
                    var open = control.CoreWebView2.ExecuteScriptAsync("window.open('https://example.com/');");
                    Wait(dispatcher, open);
                    Wait(dispatcher, popup.Task);
                    Assert.True(popup.Task.Result);
                    var canceled = new TaskCompletionSource<bool>();
                    control.CoreWebView2.NavigationStarting += (_, e) =>
                    {
                        if (e.Uri.StartsWith("https://example.com", StringComparison.Ordinal))
                            canceled.TrySetResult(e.Cancel);
                    };
                    control.CoreWebView2.Navigate("https://example.com/");
                    Wait(dispatcher, canceled.Task);
                    Assert.True(canceled.Task.Result);
                    host.MessageReceived -= Received;
                    host.Close();
                    Assert.Null(surface.Content);
                }
            }
            finally { host.Close(); window.Close(); }
        });
    }

    [WebViewRuntimeFact]
    public void Bridge_is_present_before_page_scripts_and_round_trips_json()
    {
        Sta.Run(dispatcher =>
        {
            const string html = """
                <!doctype html><script>
                testumgebung.onUpdate(data => testumgebung.send("updated", data));
                testumgebung.ready({prompts: true});
                testumgebung.getState().then(data => testumgebung.send("state", data));
                </script>
                """;
            var surface = new ContentControl();
            var window = new Window { Content = surface, Width = 480, Height = 320, ShowInTaskbar = false };
            using var host = new WebViewOperatorHost(surface);
            var updated = new TaskCompletionSource<string>();
            var state = new TaskCompletionSource<string>();
            host.MessageReceived += (_, e) =>
            {
                using var json = JsonDocument.Parse(e.Json);
                var root = json.RootElement;
                Assert.Equal(1, root.GetProperty("v").GetInt32());
                switch (root.GetProperty("kind").GetString())
                {
                    case "ready":
                        Assert.True(root.GetProperty("prompts").GetBoolean());
                        host.SendJson("{\"v\":1,\"kind\":\"update\",\"data\":{\"value\":42}}");
                        break;
                    case "getState":
                        host.SendJson(JsonSerializer.Serialize(new { v = 1, kind = "reply", id = root.GetProperty("id").GetString(), data = new { value = 123 } }));
                        break;
                    case "send":
                        var payload = root.GetProperty("payload").GetRawText();
                        if (root.GetProperty("type").GetString() == "updated") updated.TrySetResult(payload);
                        else state.TrySetResult(payload);
                        break;
                }
            };
            window.Show();
            try
            {
                Wait(dispatcher, host.OpenAsync(new("bridge", [new("index.html", Encoding.UTF8.GetBytes(html))])), "Bridge-Controller öffnen", TimeSpan.FromSeconds(90));
                Wait(dispatcher, Task.WhenAll(updated.Task, state.Task));
                Assert.Equal(42, JsonDocument.Parse(updated.Task.Result).RootElement.GetProperty("value").GetInt32());
                Assert.Equal(123, JsonDocument.Parse(state.Task.Result).RootElement.GetProperty("value").GetInt32());
            }
            finally { host.Close(); window.Close(); }
        });
    }

    private static void Wait(Dispatcher dispatcher, Task task, string stage = "Browserereignis", TimeSpan? timeout = null)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = timeout ?? TimeSpan.FromSeconds(30) };
            timer.Tick += (_, _) => frame.Continue = false;
            _ = task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
            timer.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); }
        }
        Assert.True(task.IsCompleted, $"Timed out waiting for WebView2: {stage}.");
        task.GetAwaiter().GetResult();
    }
}
