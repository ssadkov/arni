using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Xunit;

namespace ArniLite.AppTests
{
    public class MarkdownViewTests
    {
        [Fact]
        public Task FormattedLinesShareOneSelection() => OnDispatcher(() =>
        {
            var view = Show("### Place\nSay **hi** there\nSecond **line** here");
            try
            {
                var boxes = FindBoxes(view.View);
                var box = Assert.Single(boxes);
                box.SelectAll();
                var selected = box.Selection.Text ?? string.Empty;
                Assert.Contains("Place", selected);
                Assert.Contains("hi", selected);
                Assert.Contains("Second", selected);
                Assert.Contains("line", selected);

                var start = TextNear(box, "hi");
                var end = TextNear(box, "line");
                box.Selection.Select(start, end.GetPositionAtOffset(4) ?? end);
                var partial = box.Selection.Text ?? string.Empty;
                Assert.Contains("hi", partial);
                Assert.Contains("Second", partial);
                Assert.Contains("line", partial);
            }
            finally
            {
                view.Window.Close();
            }

            return Task.CompletedTask;
        });

        [Fact]
        public Task PlainWrappedTextStillSelectsAcrossLines() => OnDispatcher(() =>
        {
            var view = Show("first plain line\nsecond plain line");
            try
            {
                var box = Assert.Single(FindBoxes(view.View));
                box.SelectAll();
                var selected = box.Selection.Text ?? string.Empty;
                Assert.Contains("first plain line", selected);
                Assert.Contains("second plain line", selected);
            }
            finally
            {
                view.Window.Close();
            }

            return Task.CompletedTask;
        });

        private static Host Show(string source)
        {
            var view = new MarkdownView { Source = source, Width = 420 };
            var window = new Window
            {
                Content = view,
                Width = 460,
                Height = 320,
                Left = -20000,
                Top = -20000,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();
            return new Host { Window = window, View = view };
        }

        private static TextPointer TextNear(RichTextBox box, string fragment)
        {
            var pointer = box.Document.ContentStart;
            while (pointer != null)
            {
                if (pointer.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
                {
                    var text = pointer.GetTextInRun(LogicalDirection.Forward) ?? string.Empty;
                    var index = text.IndexOf(fragment, StringComparison.Ordinal);
                    if (index >= 0)
                    {
                        return pointer.GetPositionAtOffset(index) ?? pointer;
                    }
                }

                pointer = pointer.GetNextContextPosition(LogicalDirection.Forward);
            }

            throw new InvalidOperationException("Missing text: " + fragment);
        }

        private static List<RichTextBox> FindBoxes(DependencyObject root)
        {
            var boxes = new List<RichTextBox>();
            Collect(root, boxes);
            return boxes;
        }

        private static void Collect(DependencyObject root, List<RichTextBox> boxes)
        {
            if (root is RichTextBox box)
            {
                boxes.Add(box);
            }

            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                Collect(VisualTreeHelper.GetChild(root, i), boxes);
            }
        }

        private static Task OnDispatcher(Func<Task> action)
        {
            var completion = new TaskCompletionSource<bool>();
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                dispatcher.BeginInvoke(new Action(async () =>
                {
                    try { await action(); completion.TrySetResult(true); }
                    catch (Exception ex) { completion.TrySetException(ex); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Send); }
                }));
                Dispatcher.Run();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            return completion.Task;
        }

        private sealed class Host
        {
            public Window Window { get; set; } = null!;
            public MarkdownView View { get; set; } = null!;
        }
    }
}
