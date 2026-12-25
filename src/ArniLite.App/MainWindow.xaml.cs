using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ArniLite.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ArniLite.Core;
using ArniLite.Storage;

namespace ArniLite
{
    public partial class MainWindow : Window
    {
        private bool _stickToBottom = true;
        private bool _scrollScheduled;
        private bool _scrollingToEnd;
        private bool _navigationVisible = true;
        private bool _inspectorVisible;
        private double _navigationWidth = NavigationLayout.DefaultWidth;
        private bool _applyingPanels;
        private bool _resizingNavigation;
        private bool _exit;
        private bool _balloonShown;
        private bool _ownTrayIcon;
        private System.Windows.Forms.NotifyIcon _tray;
        private System.Windows.Forms.ToolStripMenuItem _openItem;
        private System.Windows.Forms.ToolStripMenuItem _exitItem;
        private System.Drawing.Icon _trayIcon;
        private readonly MainViewModel _model;

        public MainWindow(OsFacts os, PreferencesStore? preferences = null)
        {
            InitializeComponent();
            Width = System.Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = System.Math.Min(Height, SystemParameters.WorkArea.Height);
            try
            {
                var exe = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(exe))
                {
                    if (icon != null)
                    {
                        Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                            icon.Handle,
                            System.Windows.Int32Rect.Empty,
                            System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                    }
                }
            }
            catch (System.Exception)
            {
            }
            _model = new MainViewModel(os, preferences);
            _navigationWidth = NavigationLayout.Preferred(_model.Preferences.Store.Value.NavigationWidth);
            DataContext = _model;
            _model.Chat.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ChatSession.Items)) WatchTranscript();
            };
            WatchTranscript();
            _model.Chat.TextGrew += OnTextGrew;
            StringCatalog.LanguageChanged += OnLanguageChanged;
            Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
            DataObject.AddPastingHandler(Draft, Draft_OnPaste);
            Loaded += (_, _) => { ScrollTranscriptToEnd(); Draft.Focus(); _ = _model.Updates.CheckAutomaticallyAsync(); };
            Closed += (_, _) =>
            {
                Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
                DisposeTray();
                _model.Automations.Stop();
                _model.Chat.Stop();
                _model.DisposeFeatures();
                if (_transcriptItems != null) _transcriptItems.CollectionChanged -= ItemsOnCollectionChanged;
                _model.Chat.TextGrew -= OnTextGrew;
                StringCatalog.LanguageChanged -= OnLanguageChanged;
                PreviewPlayer.Release();
            };
        }

        protected override void OnSourceInitialized(System.EventArgs e)
        {
            base.OnSourceInitialized(e);
            var source = System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            source?.AddHook(OnWindowMessage);
        }

        private System.IntPtr OnWindowMessage(System.IntPtr hwnd, int msg, System.IntPtr wParam, System.IntPtr lParam, ref bool handled)
        {
            const int queryEndSession = 0x0011;
            if (msg == queryEndSession) _exit = true;
            return System.IntPtr.Zero;
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            // Stay resident whenever background mode is on — including a second Close
            // while already hidden, which used to tear down the process and orphan the tray icon.
            if (!_exit && _model.Preferences.BackgroundAutomations)
            {
                e.Cancel = true;
                if (IsVisible) Dispatcher.BeginInvoke(new System.Action(HideToTray));
                return;
            }

            base.OnClosing(e);
        }

        public void Reveal()
        {
            if (_tray != null) _tray.Visible = false;
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            FocusDraft();
        }

        public void FocusDraft()
        {
            Draft.Focus();
            Draft.CaretIndex = Draft.Text == null ? 0 : Draft.Text.Length;
        }

        private void OnLanguageChanged(object? sender, System.EventArgs e)
        {
            _model.Chat.RefreshLocalization();
            PreviewPlayer.RefreshLocalization();
            if (_openItem != null) _openItem.Text = StringCatalog.Get("TrayOpen");
            if (_exitItem != null) _exitItem.Text = StringCatalog.Get("TrayExit");
        }

        private void OnSessionEnding(object sender, Microsoft.Win32.SessionEndingEventArgs e)
        {
            Dispatcher.BeginInvoke(new System.Action(ExitFully));
        }

        private void HideToTray()
        {
            AccountPopup.IsOpen = false;
            Hide();
            EnsureTray();
            _tray.Visible = true;
            if (_balloonShown) return;
            _balloonShown = true;
            _tray.ShowBalloonTip(6000, "Arni", StringCatalog.Get("TrayStillRunning"), System.Windows.Forms.ToolTipIcon.Info);
        }

        private void EnsureTray()
        {
            if (_tray != null) return;
            _trayIcon = LoadTrayIcon();
            _openItem = new System.Windows.Forms.ToolStripMenuItem(StringCatalog.Get("TrayOpen"), null, (_, _) => Dispatcher.BeginInvoke(new System.Action(Reveal)));
            _exitItem = new System.Windows.Forms.ToolStripMenuItem(StringCatalog.Get("TrayExit"), null, (_, _) => Dispatcher.BeginInvoke(new System.Action(ExitFully)));
            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add(_openItem);
            menu.Items.Add(_exitItem);
            _tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = _trayIcon,
                Text = "Arni",
                Visible = false,
                ContextMenuStrip = menu
            };
            _tray.MouseClick += (_, args) =>
            {
                if (args.Button == System.Windows.Forms.MouseButtons.Left)
                {
                    Dispatcher.BeginInvoke(new System.Action(Reveal));
                }
            };
            _tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new System.Action(Reveal));
        }

        private System.Drawing.Icon LoadTrayIcon()
        {
            try
            {
                var exe = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                using (var extracted = System.Drawing.Icon.ExtractAssociatedIcon(exe))
                {
                    if (extracted != null)
                    {
                        _ownTrayIcon = true;
                        return (System.Drawing.Icon)extracted.Clone();
                    }
                }
            }
            catch (System.Exception)
            {
            }

            return System.Drawing.SystemIcons.Application;
        }

        private void ExitFully()
        {
            if (_exit) return;
            _exit = true;
            DisposeTray();
            var others = new System.Collections.Generic.List<Window>();
            foreach (Window window in System.Windows.Application.Current.Windows)
            {
                if (!ReferenceEquals(window, this)) others.Add(window);
            }

            foreach (var window in others) window.Close();
            Close();
        }

        private void DisposeTray()
        {
            if (_tray == null) return;
            _tray.Visible = false;
            var menu = _tray.ContextMenuStrip;
            _tray.Dispose();
            menu?.Dispose();
            _tray = null;
            _openItem = null;
            _exitItem = null;
            if (_ownTrayIcon) _trayIcon?.Dispose();
            _trayIcon = null;
            _ownTrayIcon = false;
        }

        private void Account_OnClick(object sender, RoutedEventArgs e)
        {
            AccountPopup.IsOpen = !AccountPopup.IsOpen;
        }

        private void Chats_OnClick(object sender, MouseButtonEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            while (source != null && source is not ListBoxItem)
            {
                source = source is Visual || source is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(source)
                    : LogicalTreeHelper.GetParent(source);
            }

            if (source is ListBoxItem item && item.DataContext is SideEntry entry && entry.CanOpen)
            {
                _model.Automations.IsOpen = false;
            }
        }

        private void Chats_OnRightDown(object sender, MouseButtonEventArgs e)
        {
            var item = FindChatItem(e.OriginalSource as DependencyObject);
            if (item != null) item.IsSelected = true;
        }

        private void ChatMenu_OnOpened(object sender, RoutedEventArgs e)
        {
            var menu = sender as ContextMenu;
            var entry = (menu?.PlacementTarget as ListBox)?.SelectedItem as SideEntry
                ?? FindChatItem(Mouse.DirectlyOver as DependencyObject)?.DataContext as SideEntry;
            if (menu == null) return;
            menu.Tag = entry;
            menu.IsEnabled = entry != null && (entry.CanArchive || entry.CanRename) && _model.Chat.CanNavigate;
            foreach (var item in menu.Items)
            {
                var menuItem = item as MenuItem;
                if (menuItem == null) continue;
                if (Equals(menuItem.Header, StringCatalog.Get("Rename"))) menuItem.Visibility = entry != null && entry.CanRename ? Visibility.Visible : Visibility.Collapsed;
                if (Equals(menuItem.Header, StringCatalog.Get("Archive"))) menuItem.Visibility = entry != null && entry.CanArchive ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void Rename_OnClick(object sender, RoutedEventArgs e)
        {
            var entry = ((sender as MenuItem)?.Parent as ContextMenu)?.Tag as SideEntry
                ?? FindChatItem(Mouse.DirectlyOver as DependencyObject)?.DataContext as SideEntry;
            if (entry != null) _model.Chat.RenameCommand.Execute(entry);
        }

        private void Archive_OnClick(object sender, RoutedEventArgs e)
        {
            var entry = ((sender as MenuItem)?.Parent as ContextMenu)?.Tag as SideEntry
                ?? FindChatItem(Mouse.DirectlyOver as DependencyObject)?.DataContext as SideEntry;
            if (entry != null) _model.Chat.ArchiveCommand.Execute(entry);
        }

        private static ListBoxItem? FindChatItem(DependencyObject? source)
        {
            while (source != null && source is not ListBoxItem)
            {
                source = source is Visual || source is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(source)
                    : LogicalTreeHelper.GetParent(source);
            }

            return source as ListBoxItem;
        }

        private void AccountBilling_OnClick(object sender, RoutedEventArgs e)
        {
            var section = (sender as Button)?.Tag as string ?? "topup";
            AccountPopup.IsOpen = false;
            try { ExternalBrowser.Open("https://chat.arnion.kz/#" + section); }
            catch (AuthLinkException) { }
        }

        private void AccountSignOut_OnClick(object sender, RoutedEventArgs e)
        {
            AccountPopup.IsOpen = false;
        }

        private void Window_OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!AccountPopup.IsOpen || !(e.OriginalSource is DependencyObject source)) return;
            if (IsInside(AccountButton, source) || IsInside(AccountPanel, source)) return;
            AccountPopup.IsOpen = false;
        }

        private static bool IsInside(DependencyObject parent, DependencyObject source)
        {
            while (source != null)
            {
                if (source == parent) return true;
                source = source is Visual || source is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(source)
                    : LogicalTreeHelper.GetParent(source);
            }
            return false;
        }

        private void Settings_OnClick(object sender, RoutedEventArgs e)
        {
            new SettingsWindow(_model) { Owner = this }.ShowDialog();
        }
        private void Updates_OnClick(object sender, RoutedEventArgs e)
        {
            new SettingsWindow(_model, true) { Owner = this }.ShowDialog();
        }
        private void Dictate_OnClick(object sender, RoutedEventArgs e)
        {
            if (!_model.Dictation.IsInstalled && !_model.Dictation.IsActive)
                new SettingsWindow(_model, speech: true) { Owner = this }.ShowDialog();
            else if (_model.Dictation.ToggleCommand.CanExecute(null)) _model.Dictation.ToggleCommand.Execute(null);
        }

        private System.Collections.ObjectModel.ObservableCollection<TranscriptRow> _transcriptItems;

        private void WatchTranscript()
        {
            var items = _model.Chat.Items;
            if (ReferenceEquals(_transcriptItems, items))
            {
                return;
            }

            if (_transcriptItems != null)
            {
                _transcriptItems.CollectionChanged -= ItemsOnCollectionChanged;
            }

            _transcriptItems = items;
            _transcriptItems.CollectionChanged += ItemsOnCollectionChanged;
            _stickToBottom = true;
            ScrollTranscriptToEnd();
        }

        private void OnTextGrew()
        {
            if (_stickToBottom && !_scrollScheduled)
            {
                _scrollScheduled = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new System.Action(() =>
                {
                    _scrollScheduled = false;
                    if (_stickToBottom) ScrollTranscriptToEnd();
                }));
            }
        }

        private void ItemsOnCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                _stickToBottom = true;
                LatestButton.Visibility = Visibility.Collapsed;
            }
            OnTextGrew();
        }

        private void ScrollTranscriptToEnd()
        {
            if (Transcript.Items.Count == 0) return;
            _scrollingToEnd = true;
            Transcript.ApplyTemplate();
            var scroll = Transcript.Template.FindName("PART_ScrollViewer", Transcript) as ScrollViewer;
            scroll?.ScrollToEnd();
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new System.Action(() => _scrollingToEnd = false));
        }

        private void Transcript_OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            var scroll = e.OriginalSource as ScrollViewer;
            if (scroll == null || scroll.TemplatedParent != Transcript) return;
            if (!_scrollingToEnd && e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
            {
                _stickToBottom = scroll.ScrollableHeight - scroll.VerticalOffset < 48;
            }
            LatestButton.Visibility = _stickToBottom ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Latest_OnClick(object sender, RoutedEventArgs e)
        {
            _stickToBottom = true;
            LatestButton.Visibility = Visibility.Collapsed;
            ScrollTranscriptToEnd();
        }

        private void ToggleNavigation_OnClick(object sender, RoutedEventArgs e)
        {
            _navigationVisible = !_navigationVisible;
            if (_navigationVisible && ActualWidth < 1120) _inspectorVisible = false;
            UpdatePanels();
        }

        private void ToggleFiles_OnClick(object sender, RoutedEventArgs e)
        {
            _inspectorVisible = !_inspectorVisible;
            UpdatePanels();
        }

        private void Window_OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_resizingNavigation) return;
            if (NavigationColumn != null && InspectorColumn != null && PanelSplitter != null && NavigationSplitter != null) UpdatePanels();
        }

        private void NavigationSplitter_OnDragStarted(object sender, DragStartedEventArgs e)
        {
            _resizingNavigation = true;
        }

        private void NavigationSplitter_OnDragCompleted(object sender, DragCompletedEventArgs e)
        {
            _resizingNavigation = false;
            if (e.Canceled || NavigationColumn == null || Navigation.Visibility != Visibility.Visible) return;
            _navigationWidth = NavigationLayout.Clamp(NavigationColumnWidth(), ActualWidth, InspectorWidth());
            SaveNavigationWidth();
            UpdatePanels();
        }

        private double NavigationColumnWidth()
        {
            if (NavigationColumn.Width.IsAbsolute && NavigationColumn.Width.Value > 0)
            {
                return NavigationColumn.Width.Value;
            }

            return NavigationColumn.ActualWidth;
        }

        private void NewChat_OnClick(object sender, RoutedEventArgs e)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new System.Action(() => Draft.Focus()));
        }

        private double InspectorWidth()
        {
            return _inspectorVisible ? (ActualWidth >= 1120 ? 340 : 300) : 0;
        }

        private void SaveNavigationWidth()
        {
            if (System.Math.Abs(_model.Preferences.Store.Value.NavigationWidth - _navigationWidth) < 0.5) return;
            _model.Preferences.Store.Value.NavigationWidth = _navigationWidth;
            try { _model.Preferences.Store.Save(); }
            catch (System.Exception ex) when (ex is System.IO.IOException || ex is System.UnauthorizedAccessException)
            {
                DiagnosticLog.Current.Write("preferences_save_failed", exception: ex);
            }
        }

        private void UpdatePanels()
        {
            if (_applyingPanels) return;
            _applyingPanels = true;
            try
            {
                var inspectorWidth = InspectorWidth();
                var showNavigation = _navigationVisible && (!_inspectorVisible || ActualWidth >= 1120);
                if (showNavigation)
                {
                    NavigationLayout.GetBounds(ActualWidth, inspectorWidth, out var minWidth, out var maxWidth);
                    NavigationColumn.MinWidth = minWidth;
                    NavigationColumn.MaxWidth = maxWidth;
                    NavigationColumn.Width = new GridLength(NavigationLayout.Clamp(_navigationWidth, ActualWidth, inspectorWidth));
                    Navigation.Visibility = Visibility.Visible;
                    NavigationSplitter.Visibility = Visibility.Visible;
                }
                else
                {
                    NavigationColumn.MinWidth = 0;
                    NavigationColumn.MaxWidth = double.PositiveInfinity;
                    NavigationColumn.Width = new GridLength(0);
                    Navigation.Visibility = Visibility.Collapsed;
                    NavigationSplitter.Visibility = Visibility.Collapsed;
                }

                InspectorColumn.Width = new GridLength(inspectorWidth);
                Inspector.Visibility = _inspectorVisible ? Visibility.Visible : Visibility.Collapsed;
                if (!_inspectorVisible) PreviewPlayer.Release();
                PanelSplitter.Visibility = Inspector.Visibility;
                FilesButton.Background = _inspectorVisible ? new SolidColorBrush(Color.FromRgb(0xE7, 0xED, 0xE0)) : Brushes.Transparent;
            }
            finally
            {
                _applyingPanels = false;
            }
        }

        private void Window_OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N)
            {
                if (_model.Chat.NewChatCommand.CanExecute(null)) _model.Chat.NewChatCommand.Execute(null);
                Draft.Focus();
            }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.B) ToggleNavigation_OnClick(sender, e);
            else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.E) ToggleFiles_OnClick(sender, e);
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.K)
            {
                _navigationVisible = true;
                if (ActualWidth < 1120) _inspectorVisible = false;
                UpdatePanels();
                SearchBox.Focus();
            }
            else return;
            e.Handled = true;
        }

        private void Attach_OnClick(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                Title = StringCatalog.Get("AddContext"),
                Filter = StringCatalog.Get("AttachFilter"),
            };
            if (dialog.ShowDialog(this) == true)
            {
                _model.Chat.AttachPaths(dialog.FileNames);
            }
        }

        private void Composer_OnDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Composer_OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                _model.Chat.AttachPaths((string[])e.Data.GetData(DataFormats.FileDrop));
            }
        }

        private void Draft_OnPaste(object sender, DataObjectPastingEventArgs e)
        {
            if (TakeClipboardAttachment(e.DataObject))
            {
                e.CancelCommand();
            }
        }

        private void Draft_OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            var paste = (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
                || (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift);
            if (paste)
            {
                IDataObject data = null;
                try
                {
                    data = Clipboard.GetDataObject();
                }
                catch (System.Exception)
                {
                }

                if (data != null && TakeClipboardAttachment(data))
                {
                    e.Handled = true;
                    return;
                }
            }

            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                var model = DataContext as MainViewModel;
                if (model?.Chat.SendCommand.CanExecute(null) == true)
                {
                    model.Chat.SendCommand.Execute(null);
                }

                e.Handled = true;
            }
        }

        private bool TakeClipboardAttachment(IDataObject data)
        {
            if (data == null)
            {
                return false;
            }

            try
            {
                if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
                {
                    _model.Chat.AttachPaths(paths);
                    return true;
                }
            }
            catch (System.Exception)
            {
            }

            var image = ReadClipboardImage(data);
            if (image == null)
            {
                return false;
            }

            _model.Chat.AttachImage(image);
            return true;
        }

        private static BitmapSource ReadClipboardImage(IDataObject data)
        {
            foreach (var format in new[] { "PNG", "image/png", "JFIF", "image/jpeg", "image/jpg", "image/bmp", "image/gif", "image/tiff" })
            {
                var frame = DecodeClipboardImage(data, format);
                if (frame != null)
                {
                    return frame;
                }
            }

            try
            {
                if (data.GetDataPresent(DataFormats.Bitmap, false) && data.GetData(DataFormats.Bitmap, false) is BitmapSource bitmap)
                {
                    return FreezeImage(bitmap);
                }
            }
            catch (System.Exception)
            {
            }

            try
            {
                if (Clipboard.ContainsImage())
                {
                    var image = Clipboard.GetImage();
                    if (image != null)
                    {
                        return FreezeImage(image);
                    }
                }
            }
            catch (System.Exception)
            {
            }

            return null;
        }

        private static BitmapSource DecodeClipboardImage(IDataObject data, string format)
        {
            try
            {
                if (!data.GetDataPresent(format, false))
                {
                    return null;
                }

                var raw = data.GetData(format, false);
                Stream stream = raw as Stream;
                if (raw is byte[] bytes)
                {
                    stream = new MemoryStream(bytes);
                }

                if (stream == null)
                {
                    return null;
                }

                var copy = new MemoryStream();
                if (stream.CanSeek)
                {
                    stream.Position = 0;
                }

                stream.CopyTo(copy);
                if (copy.Length < 8)
                {
                    return null;
                }

                copy.Position = 0;
                var decoder = BitmapDecoder.Create(copy, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                return decoder.Frames.Count == 0 ? null : FreezeImage(decoder.Frames[0]);
            }
            catch (System.Exception)
            {
                return null;
            }
        }

        private static BitmapSource FreezeImage(BitmapSource source)
        {
            if (source.IsFrozen)
            {
                return source;
            }

            var clone = source.Clone();
            clone.Freeze();
            return clone;
        }
    }
}
