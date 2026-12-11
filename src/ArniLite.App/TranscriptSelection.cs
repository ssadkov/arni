using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ArniLite.Core;

namespace ArniLite
{
    public static class TranscriptSelection
    {
        public static readonly DependencyProperty EnableProperty = DependencyProperty.RegisterAttached(
            "Enable",
            typeof(bool),
            typeof(TranscriptSelection),
            new PropertyMetadata(false, OnEnableChanged));

        public static bool GetEnable(DependencyObject element) => (bool)element.GetValue(EnableProperty);

        public static void SetEnable(DependencyObject element, bool value) => element.SetValue(EnableProperty, value);

        public static void Attach(TextBoxBase box)
        {
            if (box == null)
            {
                return;
            }

            // Assign immediately: RichTextBox installs Cut/Copy/Paste when ContextMenu is still null.
            ApplyMenu(box);
            box.ContextMenuOpening -= OnContextMenuOpening;
            box.ContextMenuOpening += OnContextMenuOpening;
        }

        public static string SelectedText(TextBoxBase box)
        {
            if (box is TextBox text)
            {
                return text.SelectedText ?? string.Empty;
            }

            if (box is RichTextBox rich)
            {
                return rich.Selection?.Text ?? string.Empty;
            }

            return string.Empty;
        }

        public static void QuoteIntoDraft(string selection)
        {
            var quote = QuoteText.Format(selection);
            if (quote.Length == 0)
            {
                return;
            }

            if (!(Application.Current?.MainWindow is MainWindow window) || !(window.DataContext is MainViewModel model))
            {
                return;
            }

            var draft = model.Chat.Draft;
            model.Chat.Draft = string.IsNullOrWhiteSpace(draft)
                ? quote
                : draft.TrimEnd() + Environment.NewLine + Environment.NewLine + quote;
            window.FocusDraft();
        }

        private static void OnEnableChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        {
            if ((bool)args.NewValue && sender is TextBoxBase box)
            {
                Attach(box);
            }
        }

        private static void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (sender is TextBoxBase box)
            {
                ApplyMenu(box);
            }
        }

        private static void ApplyMenu(TextBoxBase box)
        {
            box.ContextMenu = BuildMenu(() => SelectedText(box));
        }

        private static ContextMenu BuildMenu(Func<string> selected)
        {
            var menu = new ContextMenu();
            var copy = new MenuItem { Header = StringCatalog.Get("Copy") };
            copy.Click += (_, __) =>
            {
                var text = selected();
                if (text.Length == 0)
                {
                    return;
                }

                try
                {
                    Clipboard.SetDataObject(text, true);
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                }
            };

            var toChat = new MenuItem { Header = StringCatalog.Get("CopyToChat") };
            toChat.Click += (_, __) => QuoteIntoDraft(selected());

            menu.Opened += (_, __) =>
            {
                var has = !string.IsNullOrWhiteSpace(selected());
                copy.IsEnabled = has;
                toChat.IsEnabled = has;
            };

            menu.Items.Add(copy);
            menu.Items.Add(toChat);
            return menu;
        }
    }
}
