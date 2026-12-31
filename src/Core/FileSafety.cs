using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Cindra.Core
{
    public static class FileSafety
    {
        private const int MaxFileNameLength = 150;

        private static readonly HashSet<string> RiskyExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".dll", ".scr", ".com", ".pif", ".cpl", ".sys", ".ocx", ".msi", ".msp", ".msix", ".appx",
            ".appxbundle", ".msixbundle", ".appinstaller", ".application", ".appref-ms", ".gadget",
            ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".sct",
            ".py", ".pyw", ".jar", ".lnk", ".url", ".scf", ".reg", ".inf", ".msc", ".chm", ".diagcab",
            ".settingcontent-ms", ".library-ms", ".search-ms", ".iso", ".img", ".vhd", ".vhdx",
            ".xll", ".docm", ".xlsm", ".pptm"
        };

        public static bool IsBidiControl(char c) =>
            c is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

        public static string CleanName(string? name)
        {
            string clean = new string((name ?? string.Empty).Where(c => !IsBidiControl(c) && !char.IsControl(c)).ToArray());
            clean = clean[(clean.LastIndexOfAny(new[] { '/', '\\' }) + 1)..];

            var invalid = Path.GetInvalidFileNameChars();
            clean = new string(clean.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
            clean = Regex.Replace(clean, @"\s+", " ").Trim().TrimEnd('.', ' ');

            if (clean.Length > MaxFileNameLength)
            {
                string extension = Path.GetExtension(clean);
                if (extension.Length > 20) extension = string.Empty;
                clean = clean[..(MaxFileNameLength - extension.Length)] + extension;
            }
            return clean.Length == 0 ? "file" : clean;
        }

        public static bool CanRunCode(string path) => RiskyExtensions.Contains(Path.GetExtension(path.TrimEnd('.', ' ')));

        public static void MarkAsDownloaded(string path)
        {
            try
            {
                File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[FileSafety] Zone mark not written: {ex.Message}");
            }
        }
    }
}
