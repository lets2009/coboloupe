using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using CoboLoupe.Core.Data;
using CoboLoupe.Core.Layout;

namespace CoboLoupe.Core.Settings
{
    public sealed class RecentEntry
    {
        public string DataPath { get; set; } = "";
        public string LayoutPath { get; set; } = "";
    }

    /// <summary>データとコピー句の組ごとの設定。データの中身・絞り込みの値は持たない。</summary>
    public sealed class PairSettings
    {
        public FileFormat? Format { get; set; }
        public int? RecordLength { get; set; }
        public List<LayoutRule> Rules { get; set; } = new List<LayoutRule>();
        public Dictionary<int, int> RedefinesSelection { get; set; } = new Dictionary<int, int>();
        public List<string> HiddenColumns { get; set; } = new List<string>();
        public Dictionary<string, int> ColumnWidths { get; set; } = new Dictionary<string, int>();
        public bool ShowFiller { get; set; } = true;
        /// <summary>コピー句の文字コード（Auto＝自動判定）。</summary>
        public CoboLoupe.Core.Copybook.SourceEncoding CopybookEncoding { get; set; }
    }

    public sealed class AppSettings
    {
        public const int MaxRecent = 10;

        public List<RecentEntry> Recent { get; set; } = new List<RecentEntry>();
        public Dictionary<string, PairSettings> Pairs { get; set; } = new Dictionary<string, PairSettings>();
        public int[]? WindowBounds { get; set; }
        public string? FontName { get; set; }
        public float FontSize { get; set; } = 9f;
        public bool CopyWithHeader { get; set; } = true;

        public void PushRecent(string data, string layout)
        {
            Recent.RemoveAll(r => string.Equals(r.DataPath, data, StringComparison.OrdinalIgnoreCase)
                                  && string.Equals(r.LayoutPath, layout, StringComparison.OrdinalIgnoreCase));
            Recent.Insert(0, new RecentEntry { DataPath = data, LayoutPath = layout });
            if (Recent.Count > MaxRecent) Recent.RemoveRange(MaxRecent, Recent.Count - MaxRecent);
        }

        public static string PairKey(string data, string layout) => (Full(data) + "|" + Full(layout)).ToLowerInvariant();

        private static string Full(string p)
        {
            try { return Path.GetFullPath(p); } catch { return p; }
        }

        public PairSettings GetPair(string data, string layout)
        {
            var key = PairKey(data, layout);
            if (!Pairs.TryGetValue(key, out var p)) Pairs[key] = p = new PairSettings();
            return p;
        }
    }

    /// <summary>exe と同じフォルダに保存。書けなければ %APPDATA%\CoboLoupe\。</summary>
    public sealed class SettingsStore
    {
        public const string FileName = "CoboLoupe.settings.json";
        private readonly string _exePath;
        private readonly string _appPath;

        public string ActivePath { get; private set; }

        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
        };

        public SettingsStore(string exeDir, string appDataDir)
        {
            _exePath = Path.Combine(exeDir, FileName);
            _appPath = Path.Combine(appDataDir, "CoboLoupe", FileName);
            ActivePath = _exePath;
        }

        public AppSettings Load()
        {
            foreach (var p in new[] { _exePath, _appPath })
            {
                try
                {
                    if (!File.Exists(p)) continue;
                    ActivePath = p;
                    return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(p), Options) ?? new AppSettings();
                }
                catch (Exception) { return new AppSettings(); }
            }
            return new AppSettings();
        }

        public void Save(AppSettings s)
        {
            var json = JsonSerializer.Serialize(s, Options);
            try
            {
                File.WriteAllText(_exePath, json);
                ActivePath = _exePath;
                return;
            }
            catch (Exception) { }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_appPath)!);
                File.WriteAllText(_appPath, json);
                ActivePath = _appPath;
            }
            catch (Exception) { /* 設定が保存できなくても作業は続けられる */ }
        }
    }
}
