using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Desktop.Behaviors;
using Testumgebung.Desktop.Views;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    // Reale native Werkeransicht mit ihren XAML-Bindungen und dem Antwortpfad des Prüfplatzes.
    // Logischer WPF-Fokus statt globaler Tastatureingaben auf dem CI-Runner.
    private static void VerifyNativeOperatorConfirmationFocus(Dispatcher dispatcher)
    {
        var shell = new ShellViewModel(ui: new WpfUiDispatcher(dispatcher));
        var station = shell.SelectedStation;
        var view = new OperatorView { DataContext = shell };
        var window = Sta.ShowHost(view);
        window.Width = 1280;
        window.Height = 900;
        using var stop = new CancellationTokenSource();
        try
        {
            window.UpdateLayout();
            Sta.Flush(dispatcher);

            Button ConfirmButton(OperatorContentViewModel prompt) => Assert.Single(Descendants(view).OfType<Button>(),
                button => ReferenceEquals(button.DataContext, prompt) && ReferenceEquals(button.Command, prompt.ConfirmCommand));
            Task<object?> Ask(OperatorPromptKind kind, string id, OperatorDisplayMode displayMode = OperatorDisplayMode.ReplacePrevious)
                => ((IOperatorInterface)station).AskAsync("native-focus-test",
                    new OperatorPrompt(kind, id, InputType: kind == OperatorPromptKind.Input ? VarType.String : null,
                        DefaultValue: kind == OperatorPromptKind.Input ? "SN" : null, AllowedValues: kind == OperatorPromptKind.Choice ? ["A", "B"] : null,
                        DisplayMode: displayMode) { DisplayId = id }, stop.Token);

            var first = Ask(OperatorPromptKind.Instruction, "first", OperatorDisplayMode.UntilGroupEnd);
            WaitTraceUi(dispatcher, () => station.ActiveContent?.DisplayId == "first");
            window.UpdateLayout();
            Sta.Flush(dispatcher);
            var previous = ConfirmButton(station.ActiveContent!);
            Assert.Same(previous, FocusManager.GetFocusedElement(window));
            Assert.True(KeyboardNavigation.GetAcceptsReturn(previous));
            Assert.False(previous.IsDefault);
            Assert.False(first.IsCompleted);
            previous.Command.Execute(null);
            WaitTraceUi(dispatcher, () => first.IsCompletedSuccessfully);
            Assert.Equal(true, first.Result);

            var second = Ask(OperatorPromptKind.ImageConfirmation, "second");
            WaitTraceUi(dispatcher, () => station.ActiveContent?.DisplayId == "second");
            window.UpdateLayout();
            Sta.Flush(dispatcher);
            var current = ConfirmButton(station.ActiveContent!);
            Assert.NotSame(previous, current);
            Assert.False(previous.IsVisible);
            Assert.Same(current, FocusManager.GetFocusedElement(window));
            Assert.True(KeyboardNavigation.GetAcceptsReturn(current));
            Assert.False(second.IsCompleted);
            current.Command.Execute(null);
            WaitTraceUi(dispatcher, () => second.IsCompletedSuccessfully);
            Assert.Equal(true, second.Result);

            var input = Ask(OperatorPromptKind.Input, "input");
            WaitTraceUi(dispatcher, () => station.ActiveContent?.DisplayId == "input");
            window.UpdateLayout();
            Sta.Flush(dispatcher);
            var prompt = station.ActiveContent!;
            var field = Assert.Single(Descendants(view).OfType<TextBox>(), box => ReferenceEquals(box.DataContext, prompt));
            Assert.Same(field, FocusManager.GetFocusedElement(window));
            Assert.False(FocusBehavior.GetAutoFocus(ConfirmButton(prompt)));
            Assert.False(input.IsCompleted);
            prompt.ConfirmCommand.Execute(null);
            WaitTraceUi(dispatcher, () => input.IsCompletedSuccessfully);
            Assert.Equal("SN", input.Result);

            var choice = Ask(OperatorPromptKind.Choice, "choice");
            WaitTraceUi(dispatcher, () => station.ActiveContent?.DisplayId == "choice");
            window.UpdateLayout();
            Sta.Flush(dispatcher);
            prompt = station.ActiveContent!;
            Assert.False(FocusBehavior.GetAutoFocus(ConfirmButton(prompt)));
            Assert.False(choice.IsCompleted);
            prompt.ChooseCommand.Execute("A");
            WaitTraceUi(dispatcher, () => choice.IsCompletedSuccessfully);
            Assert.Equal("A", choice.Result);
        }
        finally
        {
            stop.Cancel();
            window.Close();
            Sta.Flush(dispatcher);
        }
    }
}
