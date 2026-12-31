using System.Windows;
using System.Windows.Input;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public enum DialogKind
    {
        Info,
        Warning,
        Error
    }

    public partial class AppDialog : Window
    {
        private AppDialog(DialogKind kind, string title, string message)
        {
            InitializeComponent();
            LblTitle.Text = title;
            LblMessage.Text = message;
            LblGlyph.Text = kind switch
            {
                DialogKind.Error => "\uE783",
                DialogKind.Warning => "\uE7BA",
                _ => "\uE946"
            };
        }

        public static void Show(Window? owner, DialogKind kind, string message)
        {
            var dialog = Create(owner, kind, T(kind switch
            {
                DialogKind.Error => "dialog.errorTitle",
                DialogKind.Warning => "dialog.warningTitle",
                _ => "dialog.infoTitle"
            }), message);
            dialog.BtnPrimary.Content = T("dialog.ok");
            dialog.BtnPrimary.IsDefault = true;
            dialog.BtnPrimary.IsCancel = true;
            dialog.RunModal();
        }

        public static bool Confirm(Window? owner, string title, string message, string confirmText)
        {
            var dialog = Create(owner, DialogKind.Warning, title, message);
            dialog.BtnPrimary.Content = confirmText;
            dialog.BtnSecondary.Content = T("dialog.cancel");
            dialog.BtnSecondary.Visibility = Visibility.Visible;
            dialog.BtnSecondary.IsDefault = true;
            return dialog.RunModal() == true;
        }

        private bool? RunModal()
        {
            var main = Owner as MainWindow;
            main?.BeginDialogBackdrop();
            try
            {
                return ShowDialog();
            }
            finally
            {
                main?.EndDialogBackdrop();
            }
        }

        private static AppDialog Create(Window? owner, DialogKind kind, string title, string message)
        {
            var dialog = new AppDialog(kind, title, message);
            if (owner is { IsVisible: true })
            {
                dialog.Owner = owner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            return dialog;
        }

        private void BtnPrimary_Click(object sender, RoutedEventArgs e) => DialogResult = true;

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();
    }
}
