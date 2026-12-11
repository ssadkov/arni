using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ArniLite
{
    internal sealed class FitRichTextBox : RichTextBox
    {
        public FitRichTextBox()
        {
            IsReadOnly = true;
            IsDocumentEnabled = true;
            IsReadOnlyCaretVisible = false;
            BorderThickness = new Thickness(0);
            Background = Brushes.Transparent;
            Padding = new Thickness(0);
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            FocusVisualStyle = null;
            CaretBrush = Brushes.Transparent;
            AcceptsTab = false;
            AcceptsReturn = false;
            Document.PagePadding = new Thickness(0);
            // Selection-only boxes must not open IME: ImmComposition crashes with ArgumentNullException.
            InputMethod.SetIsInputMethodEnabled(this, false);
            // Non-null menu blocks the built-in Cut/Copy/Paste menu until Attach replaces it.
            ContextMenu = new ContextMenu();
        }

        public bool WrapContent { get; set; } = true;

        protected override Size MeasureOverride(Size constraint)
        {
            var width = constraint.Width;
            if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
            {
                width = ActualWidth > 0 ? ActualWidth : 700;
            }

            if (WrapContent)
            {
                Document.PageWidth = Math.Max(width, 1);
            }
            else if (Document.PageWidth < 2)
            {
                Document.PageWidth = 4096;
            }

            return base.MeasureOverride(new Size(width, double.PositiveInfinity));
        }
    }
}
