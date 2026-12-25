using System;
using System.Windows;
using ArniLite.Core;

namespace ArniLite
{
    public partial class RenameWindow : Window
    {
        public RenameWindow(string current, string hintKey)
        {
            InitializeComponent();
            HintText.Text = StringCatalog.Get(hintKey);
            NameBox.Text = current ?? string.Empty;
            Loaded += (_, _) =>
            {
                FitToOwner();
                NameBox.Focus();
                NameBox.SelectAll();
            };
        }

        private void FitToOwner()
        {
            var owner = Owner;
            if (owner == null || owner.ActualWidth <= 0) return;
            var maxWidth = Math.Max(MinWidth, owner.ActualWidth - 48);
            MaxWidth = maxWidth;
            if (Width > maxWidth) Width = maxWidth;
            if (owner.ActualHeight > 0) MaxHeight = Math.Max(160, owner.ActualHeight - 48);
        }

        public string Result { get; private set; } = string.Empty;

        private void Save_OnClick(object sender, RoutedEventArgs e)
        {
            var name = (NameBox.Text ?? string.Empty).Trim();
            if (name.Length == 0) return;
            Result = name;
            DialogResult = true;
        }

        private void Cancel_OnClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
