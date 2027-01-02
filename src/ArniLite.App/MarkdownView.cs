using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArniLite.Core;

namespace ArniLite
{
    public sealed class MarkdownView : StackPanel
    {
        private static readonly Brush DarkText = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1C));
        private static readonly Brush LightText = new SolidColorBrush(Color.FromRgb(0xF7, 0xF3, 0xEC));
        private static readonly Brush DarkRule = new SolidColorBrush(Color.FromRgb(0xD5, 0xD1, 0xC9));
        private static readonly Brush LightRule = new SolidColorBrush(Color.FromRgb(0x8A, 0x84, 0x7A));
        private static readonly FontFamily InterfaceFont = new FontFamily("Segoe UI");
        private static readonly FontFamily CodeFont = new FontFamily("Consolas");

        public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
            nameof(Source),
            typeof(string),
            typeof(MarkdownView),
            new PropertyMetadata(string.Empty, OnChanged));

        public static readonly DependencyProperty LightProperty = DependencyProperty.Register(
            nameof(Light),
            typeof(bool),
            typeof(MarkdownView),
            new PropertyMetadata(false, OnChanged));

        static MarkdownView()
        {
            DarkText.Freeze();
            LightText.Freeze();
            DarkRule.Freeze();
            LightRule.Freeze();
        }

        public MarkdownView()
        {
            Orientation = Orientation.Vertical;
        }

        public string Source
        {
            get => (string)GetValue(SourceProperty);
            set => SetValue(SourceProperty, value);
        }

        public bool Light
        {
            get => (bool)GetValue(LightProperty);
            set => SetValue(LightProperty, value);
        }

        private static void OnChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        {
            ((MarkdownView)sender).Rebuild();
        }

        private void Rebuild()
        {
            Children.Clear();
            var foreground = Light ? LightText : DarkText;
            var blocks = PlainMarkdown.Format(Source);
            FlowDocument document = null!;
            for (var i = 0; i < blocks.Count; i++)
            {
                var block = blocks[i];
                if (block.Kind == MarkdownKind.Table)
                {
                    FlushDocument(document, foreground);
                    document = null!;
                    Children.Add(TableView(block, foreground));
                    continue;
                }

                if (document == null)
                {
                    document = CreateDocument(foreground, InterfaceFont, 14);
                }

                if (block.Kind == MarkdownKind.Blank)
                {
                    document.Blocks.Add(Spacer(8));
                    continue;
                }

                if (block.Kind == MarkdownKind.Rule)
                {
                    document.Blocks.Add(RuleBlock());
                    continue;
                }

                var previews = new List<Image>();
                document.Blocks.Add(CreateParagraph(block, foreground, previews));
                for (var previewIndex = 0; previewIndex < previews.Count; previewIndex++)
                {
                    document.Blocks.Add(new BlockUIContainer(previews[previewIndex])
                    {
                        Margin = new Thickness(0),
                    });
                }
            }

            FlushDocument(document, foreground);
        }

        private void FlushDocument(FlowDocument document, Brush foreground)
        {
            if (document == null || document.Blocks.Count == 0)
            {
                return;
            }

            var box = new FitRichTextBox
            {
                Document = document,
                Foreground = foreground,
                FontFamily = InterfaceFont,
                FontSize = 14,
                Margin = new Thickness(0),
                WrapContent = true,
            };
            TranscriptSelection.Attach(box);
            Children.Add(box);
        }

        private ScrollViewer TableView(MarkdownBlock block, Brush foreground)
        {
            var paragraph = CreateParagraph(block, foreground, new List<Image>());
            var box = new FitRichTextBox
            {
                Document = CreateDocument(foreground, CodeFont, 13),
                Foreground = foreground,
                FontFamily = CodeFont,
                FontSize = 13,
                Margin = new Thickness(0),
                WrapContent = false,
            };
            box.Document.Blocks.Add(paragraph);
            box.Document.PageWidth = 4096;
            TranscriptSelection.Attach(box);
            return new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = box,
                Margin = new Thickness(0, 4, 0, 6),
            };
        }

        private static FlowDocument CreateDocument(Brush foreground, FontFamily font, double fontSize)
        {
            return new FlowDocument
            {
                PagePadding = new Thickness(0),
                TextAlignment = TextAlignment.Left,
                FontFamily = font,
                FontSize = fontSize,
                Foreground = foreground,
            };
        }

        private Paragraph CreateParagraph(MarkdownBlock block, Brush foreground, List<Image> previews)
        {
            var paragraph = new Paragraph
            {
                Margin = new Thickness(0, block.Kind == MarkdownKind.Heading ? 8 : 0, 0, 2),
                FontFamily = block.Kind == MarkdownKind.Table ? CodeFont : InterfaceFont,
                FontSize = FontSizeFor(block),
                Foreground = foreground,
                TextAlignment = TextAlignment.Left,
            };

            for (var runIndex = 0; runIndex < block.Runs.Count; runIndex++)
            {
                var run = block.Runs[runIndex];
                if (run.Break)
                {
                    paragraph.Inlines.Add(new LineBreak());
                    continue;
                }

                var inline = new Run(run.Text)
                {
                    FontWeight = run.Bold || block.Kind == MarkdownKind.Heading ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = foreground,
                };
                if (run.Code && block.Kind != MarkdownKind.Table)
                {
                    inline.FontFamily = CodeFont;
                }

                if (TryLocalOrWebLink(run.Link, out var uri))
                {
                    var link = new Hyperlink(inline)
                    {
                        NavigateUri = uri,
                        Cursor = Cursors.Hand,
                        Foreground = foreground,
                    };
                    link.Click += (_, args) =>
                    {
                        args.Handled = true;
                        OpenTarget(uri);
                    };
                    paragraph.Inlines.Add(link);
                    if (TryLocalImage(uri, out var preview))
                    {
                        previews.Add(PreviewImage(uri, preview));
                    }
                }
                else
                {
                    paragraph.Inlines.Add(inline);
                }
            }

            return paragraph;
        }

        private static BlockUIContainer Spacer(double height)
        {
            return new BlockUIContainer(new Border { Height = height })
            {
                Margin = new Thickness(0),
            };
        }

        private BlockUIContainer RuleBlock()
        {
            return new BlockUIContainer(new Border
            {
                Height = 1,
                Background = Light ? LightRule : DarkRule,
            })
            {
                Margin = new Thickness(0, 6, 0, 6),
            };
        }

        private static Image PreviewImage(Uri uri, BitmapImage source)
        {
            var image = new Image
            {
                Source = source,
                MaxWidth = 480,
                MaxHeight = 360,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 4),
                Cursor = Cursors.Hand,
                ToolTip = uri.LocalPath,
            };
            image.MouseLeftButtonUp += (_, args) =>
            {
                args.Handled = true;
                OpenTarget(uri);
            };
            return image;
        }

        private static bool TryLocalImage(Uri uri, out BitmapImage image)
        {
            image = null;
            if (uri == null || !uri.IsFile)
            {
                return false;
            }

            var path = uri.LocalPath;
            var extension = Path.GetExtension(path);
            if (!extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".gif", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!File.Exists(path))
            {
                return false;
            }

            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.DecodePixelWidth = 960;
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                image = bitmap;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryLocalOrWebLink(string target, out Uri uri)
        {
            uri = null;
            var value = (target ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                return false;
            }

            if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                return Uri.TryCreate(value, UriKind.Absolute, out uri);
            }

            if (value.Length >= 3 && char.IsLetter(value[0]) && value[1] == ':' && (value[2] == '\\' || value[2] == '/'))
            {
                return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.IsFile;
            }

            return false;
        }

        private static void OpenTarget(Uri uri)
        {
            try
            {
                if (uri == null)
                {
                    return;
                }

                if (uri.IsFile)
                {
                    // The model writes these links: a program or script is shown in its folder, never started.
                    if (Directory.Exists(uri.LocalPath) || OpenableFile.IsDocument(uri.LocalPath))
                    {
                        Process.Start(uri.LocalPath);
                    }
                    else if (File.Exists(uri.LocalPath))
                    {
                        Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + uri.LocalPath + "\"");
                    }

                    return;
                }

                if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                {
                    Process.Start(uri.AbsoluteUri);
                }
            }
            catch (Exception)
            {
            }
        }

        private static double FontSizeFor(MarkdownBlock block)
        {
            if (block.Kind == MarkdownKind.Table)
            {
                return 13;
            }

            if (block.Kind != MarkdownKind.Heading)
            {
                return 14;
            }

            if (block.HeadingLevel <= 1)
            {
                return 18;
            }

            if (block.HeadingLevel == 2)
            {
                return 16;
            }

            return 15;
        }
    }
}
