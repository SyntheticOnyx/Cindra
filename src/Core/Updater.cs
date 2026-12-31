using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Cindra.Core
{
    public static class Updater
    {
        private const string ProgramName = "Cindra.exe";
        private const string OldSuffix = ".cindra-old";
        private const long LargestDownload = 500L * 1024 * 1024;
        private const string ApplyArgument = "--apply-update";

        public static string WorkFolder => Path.Combine(Path.GetTempPath(), "Cindra-update");

        public static bool CanWrite(string folder)
        {
            try
            {
                string probe = Path.Combine(folder, $"{Guid.NewGuid():N}{OldSuffix}");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[Updates] Folder is not writable: {ex.Message}");
                return false;
            }
        }

        public static async Task DownloadAsync(NewRelease release, string destination, IProgress<int> progress)
        {
            if (release.Size <= 0 || release.Size > LargestDownload) throw new InvalidDataException("Unexpected download size.");

            using var stall = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Cindra");

            using var response = await client.GetAsync(release.Download, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            response.EnsureSuccessStatusCode();

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(stall.Token))
            await using (var file = File.Create(destination))
            {
                var buffer = new byte[81920];
                long received = 0;
                int shown = -1;
                while (true)
                {
                    stall.CancelAfter(TimeSpan.FromSeconds(30));
                    int read = await source.ReadAsync(buffer, stall.Token);
                    if (read == 0) break;
                    received += read;
                    if (received > release.Size) throw new InvalidDataException("The download is larger than expected.");
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), stall.Token);

                    int percent = (int)(received * 100 / release.Size);
                    if (percent != shown) progress.Report(shown = percent);
                }
                if (received != release.Size) throw new InvalidDataException("The download is incomplete.");
            }

            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The downloaded file does not match the published one.");
        }

        public static string Unpack(string zipPath)
        {
            string files = zipPath + ".files";
            if (Directory.Exists(files)) Directory.Delete(files, true);
            ZipFile.ExtractToDirectory(zipPath, files);
            if (!File.Exists(Path.Combine(files, ProgramName))) throw new InvalidDataException("The package has no program in it.");
            return files;
        }

        public static ProcessStartInfo ApplyCommand(string files, string program, int runningProcess)
        {
            var command = new ProcessStartInfo(Path.Combine(files, ProgramName)) { UseShellExecute = false };
            command.ArgumentList.Add(ApplyArgument);
            command.ArgumentList.Add(program);
            command.ArgumentList.Add(runningProcess.ToString());
            return command;
        }

        public static bool IsApplyRequest(string[] args, out string program, out int runningProcess)
        {
            program = string.Empty;
            runningProcess = 0;
            if (args.Length != 3 || args[0] != ApplyArgument || !int.TryParse(args[2], out runningProcess)) return false;
            program = args[1];
            return Path.IsPathFullyQualified(program);
        }

        public static string? Apply(string files, string program, int runningProcess)
        {
            try
            {
                using var running = Process.GetProcessById(runningProcess);
                if (!running.WaitForExit(TimeSpan.FromSeconds(60))) return "Cindra is still running.";
            }
            catch (ArgumentException)
            {
                Trace.TraceInformation("[Updates] The previous version had already closed.");
            }

            try
            {
                Install(files, Path.GetDirectoryName(program)!, program);
                return null;
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[Updates] Install failed: {ex}");
                return ex.Message;
            }
        }

        public static void Install(string files, string folder, string program)
        {
            var replaced = new List<(string Target, string? Backup)>();
            try
            {
                foreach (var file in Directory.EnumerateFiles(files, "*", SearchOption.AllDirectories))
                {
                    string name = Path.GetRelativePath(files, file);
                    string target = name.Equals(ProgramName, StringComparison.OrdinalIgnoreCase) ? program : Path.Combine(folder, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                    string? backup = null;
                    if (File.Exists(target))
                    {
                        backup = $"{target}.{DateTime.UtcNow.Ticks}{OldSuffix}";
                        File.Move(target, backup);
                    }
                    replaced.Add((target, backup));
                    File.Copy(file, target);
                }
            }
            catch
            {
                Restore(replaced);
                throw;
            }
        }

        private static void Restore(List<(string Target, string? Backup)> replaced)
        {
            for (int i = replaced.Count - 1; i >= 0; i--)
            {
                var (target, backup) = replaced[i];
                try
                {
                    if (File.Exists(target)) File.Delete(target);
                    if (backup != null) File.Move(backup, target);
                }
                catch (Exception ex)
                {
                    Trace.TraceError($"[Updates] Could not restore {target}: {ex.Message}");
                }
            }
        }

        public static async Task RemoveOldFilesAsync(string folder)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                bool left = false;
                try { if (Directory.Exists(WorkFolder)) Directory.Delete(WorkFolder, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { left = true; }

                foreach (var directory in new[] { folder, Path.Combine(folder, "Languages") })
                {
                    if (!Directory.Exists(directory)) continue;
                    foreach (var file in Directory.GetFiles(directory, "*" + OldSuffix))
                    {
                        try { File.Delete(file); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { left = true; }
                    }
                }
                if (!left) return;
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
        }
    }
}
