using Cindra.Core;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Markup;

namespace Cindra.Core
{
    public sealed record LanguageInfo(string Code, string Name)
    {
        public override string ToString() => Name;
    }

    public sealed class Localizer : INotifyPropertyChanged
    {
        public const string DefaultCode = "en-US";
        private const string NameKey = "language.name";
        private const string ResourcePrefix = "Languages.";

        public static Localizer Current { get; } = new();

        private readonly Dictionary<string, Dictionary<string, string>> _languages = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _strings = new();
        private Dictionary<string, string> _fallback = new();

        public string Code { get; private set; } = DefaultCode;
        public IReadOnlyList<LanguageInfo> Languages { get; private set; } = Array.Empty<LanguageInfo>();
        public List<string> BrokenFiles { get; } = new();

        public event PropertyChangedEventHandler? PropertyChanged;

        private Localizer() => Load(null);

        public string this[string key] =>
            _strings.TryGetValue(key, out var text) || _fallback.TryGetValue(key, out text) ? text : key;

        public static string T(string key) => Current[key];

        public static string T(string key, params object?[] args)
        {
            try
            {
                return string.Format(CultureInfo.CurrentCulture, Current[key], args);
            }
            catch (FormatException)
            {
                return Current._fallback.TryGetValue(key, out var text)
                    ? string.Format(CultureInfo.CurrentCulture, text, args)
                    : key;
            }
        }

        public static Binding BindingFor(string key) => new($"[{key}]") { Source = Current, Mode = BindingMode.OneWay };

        public void Load(string? folder)
        {
            _languages.Clear();
            BrokenFiles.Clear();

            var assembly = typeof(Localizer).Assembly;
            foreach (var resource in assembly.GetManifestResourceNames())
            {
                if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;
                using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
                Add(resource[ResourcePrefix.Length..^".json".Length], reader.ReadToEnd());
            }

            if (folder != null && Directory.Exists(folder))
            {
                foreach (var file in Directory.GetFiles(folder, "*.json"))
                {
                    try
                    {
                        Add(Path.GetFileNameWithoutExtension(file), File.ReadAllText(file));
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning($"[Localizer] {file}: {ex.Message}");
                        BrokenFiles.Add(Path.GetFileName(file));
                    }
                }
            }

            _fallback = _languages.GetValueOrDefault(DefaultCode) ?? new();
            Languages = _languages
                .Select(l => new LanguageInfo(l.Key, l.Value.GetValueOrDefault(NameKey) ?? l.Key))
                .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            Use(Code);
        }

        public void Use(string? code)
        {
            Code = Languages.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase))?.Code ?? DefaultCode;
            _strings = _languages.GetValueOrDefault(Code) ?? new();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
        }

        private void Add(string code, string json)
        {
            var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            using var document = JsonDocument.Parse(json, options);
            var entries = document.RootElement.EnumerateObject()
                .Where(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString()!.Length > 0)
                .ToList();

            if (!_languages.TryGetValue(code, out var strings)) _languages[code] = strings = new();
            foreach (var entry in entries) strings[entry.Name] = entry.Value.GetString()!;
        }
    }
}

namespace Cindra
{
    public sealed class TrExtension : MarkupExtension
    {
        public TrExtension(string key) => Key = key;

        public string Key { get; }

        public override object ProvideValue(IServiceProvider serviceProvider) =>
            Localizer.BindingFor(Key).ProvideValue(serviceProvider);
    }
}
