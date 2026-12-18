using System;
using System.Runtime.InteropServices;

namespace CoboLoupe.Core.Settings
{
    public enum OSKind { Windows, MacOS, Linux }

    /// <summary>
    /// 設定ファイルの置き場所。<see cref="SettingsStore"/>(exeDir, appDataDir) に渡す 2 つを返す
    /// （SettingsStore は appDataDir に「CoboLoupe」を付ける）。
    /// Windows はこれまでどおり exe の隣、書けなければ %APPDATA%\CoboLoupe。
    /// Mac は ~/Library/Application Support/CoboLoupe（.app の中には書かない）。Linux は $XDG_CONFIG_HOME か ~/.config の CoboLoupe。
    /// </summary>
    public static class SettingsLocation
    {
        public static OSKind Current =>
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? OSKind.Windows
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? OSKind.MacOS
            : OSKind.Linux;

        public static (string Primary, string FallbackParent) For(OSKind os, string exeDir, string home, string? appData, string? xdgConfig)
        {
            switch (os)
            {
                case OSKind.Windows:
                    return (exeDir, appData ?? home);
                case OSKind.MacOS:
                {
                    var support = Join(home, "Library/Application Support");
                    return (Join(support, "CoboLoupe"), support);
                }
                default:
                {
                    var cfg = string.IsNullOrEmpty(xdgConfig) ? Join(home, ".config") : xdgConfig!.TrimEnd('/');
                    return (Join(cfg, "CoboLoupe"), cfg);
                }
            }
        }

        /// <summary>この PC での置き場所。</summary>
        public static (string Primary, string FallbackParent) ForCurrent(string exeDir) =>
            For(Current, exeDir,
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"));

        private static string Join(string a, string b) => a.TrimEnd('/') + "/" + b;
    }
}
