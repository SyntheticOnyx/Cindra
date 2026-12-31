using Cindra.Core;
using System.Diagnostics;
using System.IO;
using System.Windows;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private string _releaseFeed = AppInfo.LatestReleaseUrl;
        private string _downloadPrefix = AppInfo.ReleasesUrl + "/download/";
        private string _programPath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Cindra.exe");
        private Action<ProcessStartInfo> _startProgram = command => Process.Start(command);
        private ProcessStartInfo? _applyUpdate;
        private NewRelease? _newRelease;
        private string? _updateStatus;
        private bool _checkingVersion;
        private bool _updating;

        private string ProgramFolder => Path.GetDirectoryName(_programPath)!;

        private async Task CheckForUpdatesAsync()
        {
            if (_checkingVersion || _newRelease != null || !_config.CheckForUpdates) return;
            _checkingVersion = true;
            try
            {
                _newRelease = await UpdateCheck.FindNewerAsync(_releaseFeed, AppInfo.Version);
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

        private bool CanInstall(NewRelease release) =>
            release.Sha256 != null && release.Download?.StartsWith(_downloadPrefix, StringComparison.Ordinal) == true;

        private void ShowUpdateNotice()
        {
            bool show = _newRelease != null && _config.CheckForUpdates;
            BtnUpdate.Content = show ? T(CanInstall(_newRelease!) ? "update.install" : "update.available", _newRelease!.Version) : "";
            BtnUpdate.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void ChkCheckUpdates_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            _config.CheckForUpdates = ChkCheckUpdates.IsChecked == true;
            ShowUpdateNotice();
            await CheckForUpdatesAsync();
        }

        private async void BtnUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_newRelease is not { } release || _updating || _connecting) return;
            if (!CanInstall(release) || !Updater.CanWrite(ProgramFolder))
            {
                OpenLink(AppInfo.ReleasesUrl);
                return;
            }

            long megabytes = Math.Max(1, (release.Size + 512 * 1024) / (1024 * 1024));
            if (!AppDialog.Confirm(this, T("update.title"), T("update.confirm", release.Version, megabytes), T("update.now"))) return;
            await InstallUpdateAsync(release);
        }

        private async Task InstallUpdateAsync(NewRelease release)
        {
            SetUpdating(true);
            string work = Updater.WorkFolder;
            try
            {
                Directory.CreateDirectory(work);
                string package = Path.Combine(work, $"Cindra-{release.Version}.zip");

                ShowUpdateStatus(T("update.downloading", 0));
                var progress = new Progress<int>(percent =>
                {
                    if (_updating && _applyUpdate == null) ShowUpdateStatus(T("update.downloading", percent));
                });
                await Updater.DownloadAsync(release, package, progress);

                ShowUpdateStatus(T("update.installing"));
                string files = await Task.Run(() => Updater.Unpack(package));
                _applyUpdate = Updater.ApplyCommand(files, _programPath, Environment.ProcessId);

                SaveCurrentConfig();
                Close();
            }
            catch (Exception ex)
            {
                _applyUpdate = null;
                Trace.TraceError($"[Updates] Install failed: {ex}");
                DeleteWorkFolder(work);
                SetUpdating(false);
                if (AppDialog.Confirm(this, T("update.title"), T("update.failed", ex.Message), T("update.openPage")))
                    OpenLink(AppInfo.ReleasesUrl);
            }
        }

        private static void DeleteWorkFolder(string work)
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); }
            catch (Exception ex) { Trace.TraceWarning($"[Updates] Temporary files not removed: {ex.Message}"); }
        }

        private void SetUpdating(bool updating)
        {
            _updating = updating;
            if (!updating) _updateStatus = null;
            BtnUpdate.IsEnabled = !updating;
            SetConnectionUiState();
        }

        private void ShowUpdateStatus(string text)
        {
            _updateStatus = text;
            ShowNotice();
        }

        private void StartUpdate()
        {
            if (_applyUpdate == null) return;
            try { _startProgram(_applyUpdate); }
            catch (Exception ex) { Trace.TraceError($"[Updates] Could not start the installer: {ex.Message}"); }
        }
    }
}
