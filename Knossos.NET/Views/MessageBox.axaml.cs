using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia;
using Avalonia.Layout;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Knossos.NET.Views
{
    /// <summary>
    /// Knossos Messagebox. Se muestra como tarjeta sobre el overlay (DialogHost),
    /// en la capa MessageBox para que quede por encima de cualquier ventana abierta.
    /// No es thread-safe: llamar desde el hilo de UI.
    /// </summary>
    public partial class MessageBox : UserControl
    {
        private readonly Border _card;

        public enum MessageBoxButtons
        {
            OK,
            OKCancel,
            YesNo,
            YesNoCancel,
            Continue,
            ContinueCancel,
            Details,
            DetailsOKCancel,
            DetailsContinueCancel,
            DontWarnAgainOK,
            ContinueCancelSkipVersion,
            InstallBuildModes,
            ContinueCancelDontWarnAgain,
            MoveVersionScope,
            MoveCancel,
        }

        public enum MessageBoxResult
        {
            OK,
            Cancel,
            Yes,
            No,
            Continue,
            Details,
            DontWarnAgain,
            SkipVersion,
            InstallNormal,
            InstallDeveloper,
            MoveCurrentVersion,
            MoveAllVersions
        }

        private readonly TextBlock _title;
        private readonly TextBlock _body;
        private readonly WrapPanel _buttonsHostPanel;
        private readonly ComboBox _librarySelector;

        public string Title { get => _title.Text!; set => _title.Text = value; }
        public string Text { get => _body.Text!; set => _body.Text = value; }

        public MessageBox()
        {
            AvaloniaXamlLoader.Load(this);
            _title = this.FindControl<TextBlock>("TitleText")!;
            _body = this.FindControl<TextBlock>("BodyText")!;
            _buttonsHostPanel = this.FindControl<WrapPanel>("ButtonsHostPanel")!;
            _librarySelector = this.FindControl<ComboBox>("LibrarySelector")!;
            _card = this.FindControl<Border>("CardBorder")!;
        }

        public void UseWindowChrome()
        {
            _card.Margin = new Thickness(0);
            _card.CornerRadius = new CornerRadius(0);
            _card.BorderThickness = new Thickness(0);
            _card.BoxShadow = default;
            _card.HorizontalAlignment = HorizontalAlignment.Stretch;
            _card.VerticalAlignment = VerticalAlignment.Stretch;
            _title.IsVisible = false;
        }

        public static async Task<MessageBoxResult> Show(Window? parent, string text, string title, MessageBoxButtons buttons)
        {
            var answer = await ShowCore(parent, text, title, buttons, null);
            return answer.Result;
        }

        /// <summary>Displays an informational dialog on the UI thread without waiting for dismissal.</summary>
        internal static void Notify(Window? parent, string text, string title)
        {
            try
            {
                _ = ShowCore(parent, text, title, MessageBoxButtons.OK, null);
            }
            catch (Exception ex)
            {
                Log.Add(Log.LogSeverity.Error, "MessageBox.Notify", ex);
            }
        }

        public static Task<(MessageBoxResult Result, string? LibraryPath)> ShowWithLibrary(
            Window? parent, string text, string title, MessageBoxButtons buttons) =>
            ShowWithLibrary(parent, text, title, buttons, Knossos.GetLibraryPaths());

        public static Task<(MessageBoxResult Result, string? LibraryPath)> ShowWithLibrary(
            Window? parent, string text, string title, MessageBoxButtons buttons, IReadOnlyList<string> libraries) =>
            ShowCore(parent, text, title, buttons, libraries);

        private static Task<(MessageBoxResult Result, string? LibraryPath)> ShowCore(
            Window? parent, string text, string title, MessageBoxButtons buttons, IReadOnlyList<string>? libraries)
        {
            var tcs = new TaskCompletionSource<(MessageBoxResult Result, string? LibraryPath)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var view = new MessageBox { Title = title, Text = text };
            if (libraries is { Count: > 0 })
            {
                view._librarySelector.ItemsSource = libraries;
                view._librarySelector.SelectedIndex = 0;
                view.FindControl<StackPanel>("LibraryPicker")!.IsVisible = libraries.Count > 1;
            }

            bool overlay = Knossos.globalSettings.singleViewMode || KnUtils.IsAndroid || KnUtils.IsBrowser;

            Window? window = overlay ? null : new Window
            {
                Title = title,
                Content = view,
                SizeToContent = SizeToContent.WidthAndHeight,
                MinWidth = 320,
                MaxWidth = 520,
                CanResize = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };

            Action dismiss = overlay
                ? () => DialogHost.Hide(view)
                : () => window!.Close();

            var cancelled = (MessageBoxResult.Cancel, (string?)null);
            bool dismissing = false;

            void Dismiss(MessageBoxResult result)
            {
                if (dismissing) return;
                dismissing = true;
                try
                {
                    // Closed and DetachedFromVisualTree can run synchronously during dismissal.
                    var library = result == MessageBoxResult.Cancel ? null : view._librarySelector.SelectedItem as string;
                    dismiss();
                    tcs.TrySetResult((result, library));
                }
                catch (Exception ex)
                {
                    tcs.TrySetResult(cancelled);
                    Log.Add(Log.LogSeverity.Error, "MessageBox.Dismiss", ex);
                }
                finally
                {
                    dismissing = false;
                }
            }

            void CancelIfClosed()
            {
                if (!dismissing)
                    tcs.TrySetResult(cancelled);
            }

            void OnEscape(object? sender, KeyEventArgs e)
            {
                if (e.Key != Key.Escape || view._librarySelector.IsDropDownOpen ||
                    (overlay && !DialogHost.IsTopmost(view, DialogHost.Layer.MessageBox))) return;
                e.Handled = true;
                Dismiss(MessageBoxResult.Cancel);
            }

            TopLevel? keyboardHost = null;
            view.AttachedToVisualTree += (_, _) =>
            {
                keyboardHost = TopLevel.GetTopLevel(view);
                keyboardHost?.AddHandler(KeyDownEvent, OnEscape, RoutingStrategies.Tunnel);
            };
            view.DetachedFromVisualTree += (_, _) =>
            {
                keyboardHost?.RemoveHandler(KeyDownEvent, OnEscape);
                keyboardHost = null;
                if (overlay) CancelIfClosed();
            };

            void AddButton(string caption, MessageBoxResult r, bool isDefault = false, string? classes = null, double? width = null)
            {
                var b = new Button { Content = caption, MinWidth = width ?? 100, Margin = new Thickness(4) };
                if (!string.IsNullOrEmpty(classes)) b.Classes.Add(classes!);
                b.Click += (_, _) => Dismiss(r);
                view._buttonsHostPanel.Children.Add(b);
                if (isDefault) view.AttachedToVisualTree += (_, __) => b.Focus();
            }

            ButtonCreation(AddButton, buttons);

            if (overlay)
            {
                if (DialogHost.Show(view, DialogHost.Layer.MessageBox,
                    onDismiss: () => Dismiss(MessageBoxResult.Cancel)) == null)
                    tcs.TrySetResult(cancelled);
            }
            else
            {
                view.UseWindowChrome();
                window!.Closed += (_, _) => CancelIfClosed();

                if (parent != null && parent.IsVisible)
                    window.ShowDialog(parent);
                else
                    window.Show();
            }

            return tcs.Task;
        }

        /// <summary>
        /// Do not use externally
        /// </summary>
        internal static void ButtonCreation(Action<string, MessageBoxResult, bool, string?, double?> addButtonMethod, MessageBoxButtons buttons)
        {
            if (buttons == MessageBoxButtons.OK || buttons == MessageBoxButtons.OKCancel || buttons == MessageBoxButtons.DetailsOKCancel)
                addButtonMethod("OK", MessageBoxResult.OK, true, "Accept", null);

            if (buttons == MessageBoxButtons.YesNo || buttons == MessageBoxButtons.YesNoCancel)
            {
                addButtonMethod("Yes", MessageBoxResult.Yes, false, "Accept", null);
                addButtonMethod("No", MessageBoxResult.No, true, "Cancel", null);
            }

            if (buttons is MessageBoxButtons.Continue or MessageBoxButtons.ContinueCancel or MessageBoxButtons.DetailsContinueCancel
                or MessageBoxButtons.ContinueCancelSkipVersion or MessageBoxButtons.ContinueCancelDontWarnAgain)
                addButtonMethod("Continue", MessageBoxResult.Continue, false, "Accept", null);

            if (buttons is MessageBoxButtons.OKCancel or MessageBoxButtons.YesNoCancel or MessageBoxButtons.ContinueCancel
                or MessageBoxButtons.DetailsOKCancel or MessageBoxButtons.DetailsContinueCancel
                or MessageBoxButtons.ContinueCancelSkipVersion or MessageBoxButtons.ContinueCancelDontWarnAgain)
                addButtonMethod("Cancel", MessageBoxResult.Cancel, true, "Cancel", null);

            if (buttons == MessageBoxButtons.Details || buttons == MessageBoxButtons.DetailsOKCancel || buttons == MessageBoxButtons.DetailsContinueCancel)
                addButtonMethod("Details", MessageBoxResult.Details, false, "Option", null);

            if (buttons == MessageBoxButtons.DontWarnAgainOK)
            {
                addButtonMethod("OK", MessageBoxResult.OK, true, "Accept", null);
            }

            if (buttons is MessageBoxButtons.DontWarnAgainOK or MessageBoxButtons.ContinueCancelDontWarnAgain)
                addButtonMethod("Don't warn again", MessageBoxResult.DontWarnAgain, false, "Option", 150);

            if (buttons == MessageBoxButtons.ContinueCancelSkipVersion)
                addButtonMethod("Skip this version", MessageBoxResult.SkipVersion, false, "Option", 150);

            if (buttons == MessageBoxButtons.MoveVersionScope)
            {
                addButtonMethod("Move this version", MessageBoxResult.MoveCurrentVersion, false, "accent", null);
                addButtonMethod("Move all versions", MessageBoxResult.MoveAllVersions, false, "accent", null);
                addButtonMethod("Cancel", MessageBoxResult.Cancel, true, null, null);
            }

            if (buttons == MessageBoxButtons.MoveCancel)
            {
                addButtonMethod("Move", MessageBoxResult.Continue, false, "accent", null);
                addButtonMethod("Cancel", MessageBoxResult.Cancel, true, null, null);
            }

            if (buttons == MessageBoxButtons.InstallBuildModes)
            {
                addButtonMethod("Normal mode", MessageBoxResult.InstallNormal, true, "Accept", 120);
                addButtonMethod("Developer mode", MessageBoxResult.InstallDeveloper, false, "Option", 150);
                addButtonMethod("Cancel", MessageBoxResult.Cancel, false, "Cancel", null);
            }
        }
    }
}
