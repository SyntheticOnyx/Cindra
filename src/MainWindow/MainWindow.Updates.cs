using Cindra.Core;
using System.Diagnostics;
using System.Windows;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private string _releaseFeed = AppInfo.LatestReleaseUrl;
        private string? _newVersion;
        private bool _checkingVersion;

        private async Task CheckForUpdatesAsync()
        {
            if (_checkingVersion || _newVersion != null || !_config.CheckForUpdates) return;
            _checkingVersion = true;
            try
            {
                _newVersion = await UpdateCheck.FindNewerAsync(_releaseFeed, AppInfo.Version);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[Updates] Check failed: {ex.Message}");
            }
            finally
            {
                _checkingVersion = false;
            }
            ShowUpdateNotice();
        }

        private void ShowUpdateNotice()
        {
            bool show = _newVersion != null && _config.CheckForUpdates;
            BtnUpdate.Content = show ? T("update.available", _newVersion!) : "";
            BtnUpdate.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void ChkCheckUpdates_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            _config.CheckForUpdates = ChkCheckUpdates.IsChecked == true;
            ShowUpdateNotice();
            await CheckForUpdatesAsync();
        }

        private void BtnUpdate_Click(object sender, RoutedEventArgs e) => OpenLink(AppInfo.ReleasesUrl);
    }
}
