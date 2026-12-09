// KUDUPACK's settings, kept in the registry (HKEY_CURRENT_USER\Software\KUDUPACK), or in Data\settings.txt next to a
// portable copy (Core/Portable.cs): the theme, choices, recent archives.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Kudupack.Core
{
    /// <summary>Light, dark, or the same as Windows.</summary>
    public enum ThemeMode { System, Light, Dark }

    /// <summary>
    /// Settings are stored under HKEY_CURRENT_USER (or next to a portable copy), so no administrator rights are needed.
    /// </summary>
    public static class Settings
    {
        /// <summary>Where the settings are kept in the registry.</summary>
        private const string KeyPath = @"Software\KUDUPACK";
        /// <summary>How many recent archives are remembered.</summary>
        private const int MaxRecent = 8;

        /// <summary>A setting, or `fallback` when it isn't there or can't be read.</summary>
        private static string Get(string name, string fallback)
        {
            return SettingsStore.Get(KeyPath, name) ?? fallback;
        }

        /// <summary>Keeps a setting (quietly does nothing if it can't be written).</summary>
        private static void Set(string name, string value) => SettingsStore.Set(KeyPath, name, value);

        /// <summary>A yes/no setting.</summary>
        private static bool GetBool(string name, bool fallback) => Get(name, fallback ? "1" : "0") == "1";
        /// <summary>Keeps a yes/no setting.</summary>
        private static void SetBool(string name, bool value) => Set(name, value ? "1" : "0");

        /// <summary>The language chosen in Settings: a code ("ml"), or empty for the same as Windows.</summary>
        public static string Language
        {
            get => Get("AppLanguage", string.Empty);
            set => Set("AppLanguage", value);
        }

        public static ThemeMode Theme
        {
            get => Enum.TryParse(Get("Theme", "System"), out ThemeMode mode) ? mode : ThemeMode.System;
            set => Set("Theme", value.ToString());
        }

        public static bool OpenFolderAfterExtract
        {
            get => GetBool("OpenFolderAfterExtract", true);
            set => SetBool("OpenFolderAfterExtract", value);
        }

        public static bool DeleteAfterExtract
        {
            get => GetBool("DeleteAfterExtract", false);
            set => SetBool("DeleteAfterExtract", value);
        }

        public static bool CheckForUpdates
        {
            get => GetBool("CheckForUpdates", true);
            set => SetBool("CheckForUpdates", value);
        }

        public static bool ShowPreview
        {
            get => GetBool("ShowPreview", true);
            set => SetBool("ShowPreview", value);
        }

        public static CreateFormat LastFormat
        {
            get => Enum.TryParse(Get("LastFormat", "Zip"), out CreateFormat f) ? f : CreateFormat.Zip;
            set => Set("LastFormat", value.ToString());
        }

        public static int LastLevel
        {
            get => int.TryParse(Get("LastLevel", "2"), out var l) && l >= 0 && l <= 4 ? l : 2;
            set => Set("LastLevel", value.ToString());
        }

        /// <summary>The person's age key file (its place only, never what's in it), for unlocking and "also for me".</summary>
        public static string AgeKeyFile
        {
            get => Get("AgeKeyFile", string.Empty);
            set => Set("AgeKeyFile", value ?? string.Empty);
        }

        /// <summary>How the last archive made was locked for sharing (None, OpenPgp or Age).</summary>
        public static LockKind LastLock
        {
            get => Enum.TryParse(Get("LastLock", nameof(LockKind.None)), out LockKind k) ? k : LockKind.None;
            set => Set("LastLock", value.ToString());
        }

        /// <summary>True when the last locked archive was locked with a password rather than people's keys.</summary>
        public static bool LastLockWithPassword
        {
            get => GetBool("LastLockWithPassword", false);
            set => SetBool("LastLockWithPassword", value);
        }

        public static string SkippedVersion
        {
            get => Get("SkippedVersion", string.Empty);
            set => Set("SkippedVersion", value);
        }

        public static List<string> Recent
        {
            get
            {
                return Get("Recent", string.Empty)
                    .Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)
                    .ToList();
            }
        }

        /// <summary>Puts an archive at the top of the recent list.</summary>
        public static void AddRecent(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            var list = Recent;
            list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, path);
            Set("Recent", string.Join("|", list.Take(MaxRecent)));
        }

        /// <summary>Takes an archive off the recent list.</summary>
        public static void RemoveRecent(string path)
        {
            var list = Recent;
            list.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            Set("Recent", string.Join("|", list));
        }

        /// <summary>Empties the recent list.</summary>
        public static void ClearRecent() => Set("Recent", string.Empty);

        /// <summary>The recent archives that are still there.</summary>
        public static List<string> ExistingRecent() => Recent.Where(File.Exists).ToList();
    }
}
