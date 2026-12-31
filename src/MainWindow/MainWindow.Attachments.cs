using Microsoft.Win32;
using static Cindra.Core.Localizer;
using Cindra.Core;
using Cindra.Media;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Cindra
{
    public partial class MainWindow
    {
        private static void DeleteOrphanTempFiles()
        {
            using var current = Process.GetCurrentProcess();
            if (Process.GetProcessesByName("Cindra").Any(p => p.Id != current.Id)) return;

            string tempDir = Path.Combine(Path.GetTempPath(), "Cindra");
            if (!Directory.Exists(tempDir)) return;

            foreach (var file in Directory.GetFiles(tempDir))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[MainWindow] Old temp file not deleted: {ex.Message}");
                }
            }
        }

        private void DeleteTempFiles()
        {
            _tempFiles.RemoveAll(file =>
            {
                try
                {
                    File.Delete(file);
                    return true;
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[MainWindow] Temp file not deleted: {ex.Message}");
                    return false;
                }
            });
        }

        private void ReleaseTempFile(string path)
        {
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    File.Delete(path);
                    _tempFiles.Remove(path);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"[MainWindow] Temp file not deleted: {ex.Message}");
                }
            }, DispatcherPriority.ApplicationIdle);
        }

        private void AttachSaveContextMenu(FrameworkElement target, byte[] data, string defaultFileName, string filter)
        {
            var menu = new ContextMenu();
            var saveItem = new MenuItem();
            saveItem.Click += async (_, _) => await SaveWithDialogAsync(data, defaultFileName, filter);
            saveItem.SetBinding(MenuItem.HeaderProperty, Localizer.BindingFor("media.save"));

            menu.Items.Add(saveItem);
            target.ContextMenu = menu;
        }

        private void AddFileAttachment(StackPanel bubbleStack, string fileName, byte[] data)
        {
            fileName = FileSafety.CleanName(fileName);
            double sizeMb = data.Length / (1024.0 * 1024.0);
            string sizeStr = sizeMb >= 1.0 ? $"{sizeMb:0.00} MB" : $"{data.Length / 1024.0:0.0} KB";

            var fileInfoText = new TextBlock
            {
                Text = $"{fileName} ({sizeStr})",
                Foreground = Brushes.White,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            };

            var btnDownload = new Button
            {
                Padding = new Thickness(12, 6, 12, 6),
                Background = Paint("Brush.Accent"),
                Foreground = Brushes.White,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            btnDownload.SetBinding(ContentControl.ContentProperty, Localizer.BindingFor("media.saveFile"));
            btnDownload.Click += async (_, _) => await SaveWithDialogAsync(data, fileName, null);

            bubbleStack.Children.Add(fileInfoText);
            bubbleStack.Children.Add(btnDownload);
        }

        private async Task SaveWithDialogAsync(byte[] data, string fileName, string? filter)
        {
            try
            {
                var dlg = new SaveFileDialog { FileName = FileSafety.CleanName(fileName) };
                if (filter != null) dlg.Filter = filter;

                if (dlg.ShowDialog() != true) return;
                if (FileSafety.CanRunCode(dlg.FileName) && !AppDialog.Confirm(this, T("dialog.riskyTitle"),
                        T("dialog.riskyFile", Path.GetFileName(dlg.FileName)), T("dialog.saveAnyway")))
                    return;

                await File.WriteAllBytesAsync(dlg.FileName, data);
                FileSafety.MarkAsDownloaded(dlg.FileName);
            }
            catch (Exception ex)
            {
                ShowError(T("error.save", DescribeFileError(ex)));
            }
        }

        private static bool CanDisplayImage(byte[] bytes)
        {
            try
            {
                if (!ChatMediaHelper.IsSafeImageSize(bytes)) return false;

                using var ms = new MemoryStream(bytes);
                if (ChatMediaHelper.IsGif(bytes))
                    return new GifBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames.Count > 0;

                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                return true;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[MainWindow] Invalid image received: {ex.Message}");
                return false;
            }
        }

        private bool TryWriteTempFile(byte[] data, string extension, out string path)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "Cindra");
            path = Path.Combine(tempDir, $"{Guid.NewGuid():N}{extension}");
            try
            {
                Directory.CreateDirectory(tempDir);
                File.WriteAllBytes(path, data);
                _tempFiles.Add(path);
                return true;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[MainWindow] Temp file not written: {ex.Message}");
                return false;
            }
        }

        private static byte[] BitmapSourceToPngBytes(BitmapSource source)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
    }
}
