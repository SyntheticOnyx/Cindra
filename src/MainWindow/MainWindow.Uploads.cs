using static Cindra.Core.Localizer;
using Cindra.Network;
using System;
using System.Linq;
using System.Windows;

namespace Cindra
{
    public partial class MainWindow
    {
        private const int UploadShownAfterMs = 400;
        private long _uploadingSince;

        private void UpdateUploadProgress()
        {
            var uploads = _client?.Uploads;
            if (uploads == null || uploads.Count == 0)
            {
                _uploadingSince = 0;
                UploadStatus.Visibility = Visibility.Collapsed;
                return;
            }

            long now = Environment.TickCount64;
            if (_uploadingSince == 0) _uploadingSince = now;
            if (now - _uploadingSince < UploadShownAfterMs) return;

            var current = uploads.FirstOrDefault(u => u.Sent > 0) ?? uploads[0];
            int percent = (int)(current.Sent * 100 / Math.Max(1, current.Total));
            string name = current.Name ?? T("upload.attachment");
            string text = uploads.Count == 1
                ? T("upload.one", name, percent)
                : T("upload.more", name, percent, uploads.Count - 1);

            LblUpload.Text = text;
            UploadStatus.ToolTip = text;
            UploadProgress.Value = percent;
            UploadStatus.Visibility = Visibility.Visible;
        }
    }
}
