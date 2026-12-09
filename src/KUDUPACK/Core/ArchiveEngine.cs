// Shared pieces for working with archives: how progress is reported, the question about files already there, and
// starting 7-Zip.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SevenZip;

namespace Kudupack.Core
{
    /// <summary>What to do with files that already exist where an archive is being extracted.</summary>
    public enum OverwriteChoice { Replace, KeepBoth, Skip, Cancel }

    /// <summary>Files an extraction would replace, for asking the user what to do.</summary>
    public sealed class OverwriteQuestion
    {
        /// <summary>The folder being extracted into.</summary>
        public string Folder { get; set; }

        /// <summary>The existing files' paths relative to <see cref="Folder"/>.</summary>
        public List<string> Names { get; set; }
    }

    /// <summary>Progress, status text and cancellation passed to background work.</summary>
    public sealed class ProgressReporter
    {
        /// <summary>Where the percentage done is reported.</summary>
        private readonly IProgress<int> _percent;
        /// <summary>Where what's happening is reported, in words.</summary>
        private readonly IProgress<string> _status;
        /// <summary>Asks the person what to do about files already there (null: replace them).</summary>
        private readonly Func<OverwriteQuestion, OverwriteChoice> _askOverwrite;

        /// <summary>
        /// Progress and status reporting, the Cancel button, and the questions to ask the person during work in the
        /// background.
        /// </summary>
        public ProgressReporter(IProgress<int> percent, IProgress<string> status, CancellationToken token, Func<string, string> askPassword,
            Func<OverwriteQuestion, OverwriteChoice> askOverwrite = null)
        {
            _percent = percent;
            _status = status;
            Token = token;
            AskPassword = askPassword;
            _askOverwrite = askOverwrite;
        }

        /// <summary>Set when the person presses Cancel.</summary>
        public CancellationToken Token { get; }

        /// <summary>Asks the user for a password on the UI thread. Returns null if cancelled.</summary>
        public Func<string, string> AskPassword { get; }

        /// <summary>Asks the user on the UI thread what to do with existing files. Without a window to ask, both are kept.</summary>
        public OverwriteChoice AskOverwrite(OverwriteQuestion question) =>
            _askOverwrite == null ? OverwriteChoice.KeepBoth : _askOverwrite(question);

        /// <summary>Reports how far the work has got, from 0 to 100.</summary>
        public void Percent(int value) => _percent?.Report(Math.Max(0, Math.Min(100, value)));
        /// <summary>Reports what's happening, in words.</summary>
        public void Status(string text) => _status?.Report(text);

        /// <summary>A reporter that maps 0-100 into a slice of this reporter's range.</summary>
        public ProgressReporter Slice(int from, int to)
        {
            var parent = this;
            return new ProgressReporter(
                new Progress<int>(p => parent.Percent(from + (to - from) * p / 100)),
                _status, Token, AskPassword, _askOverwrite);
        }

        /// <summary>A reporter that reports nothing and asks nothing (for work nobody watches).</summary>
        public static ProgressReporter None => new ProgressReporter(null, null, CancellationToken.None, _ => null);
    }

    public static class ArchiveEngine
    {
        /// <summary>True once 7-Zip's library is set up.</summary>
        private static bool _initialized;
        /// <summary>Makes sure 7-Zip is set up only once, even from two threads.</summary>
        private static readonly object Gate = new object();

        /// <summary>Extensions KUDUPACK can open.</summary>
        public static readonly string[] OpenExtensions =
        {
            ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".tbz2", ".xz", ".txz",
            ".lzma", ".z", ".taz", ".iso", ".cab", ".arj", ".lzh", ".lha", ".wim", ".cpio", ".rpm",
            ".deb", ".001", ".jar", ".apk", ".vhd", ".dmg",
            // 1.8: kinds the bundled 7-Zip reads that weren't offered before (MoreFormats.cs).
            ".zst", ".tzst", ".esd", ".swm", ".vhdx", ".vmdk", ".qcow", ".qcow2", ".img", ".msi", ".msp", ".pkg", ".xar",
            ".msix", ".appx", ".nupkg", ".chm", ".zipx", ".squashfs"
        };

        /// <summary>The names of the kinds of archive KUDUPACK opens, for the file dialog.</summary>
        public static readonly string[] OpenFormatLabels =
        {
            "ZIP", "7Z", "RAR", "TAR", "GZ", "TGZ", "BZ2", "XZ", "ZST", "ISO", "CAB", "ARJ", "LZH", "WIM", "CPIO", "DEB", "RPM",
            "VHDX", "VMDK", "MSI", "GPG", "AGE"
        };

        /// <summary>The names of the kinds of archive KUDUPACK makes.</summary>
        public static readonly string[] CreateFormatLabels =
        {
            "ZIP", "7Z", "TAR", "TAR.GZ", "TAR.BZ2", "TAR.XZ"
        };

        public static string OpenFileFilter
        {
            get
            {
                var patterns = string.Join(";", OpenExtensions.Concat(LockedFiles.Extensions).Select(e => "*" + e));
                return $"Archives|{patterns}|All files|*.*";
            }
        }

        /// <summary>Tells SevenZipSharp where the bundled 7z.dll is (the one for 64-bit or 32-bit Windows).</summary>
        public static void Init()
        {
            lock (Gate)
            {
                if (_initialized) return;
                var baseDir = AppDomain.CurrentDomain.BaseDirectory;
                var lib = Path.Combine(baseDir, Environment.Is64BitProcess ? "x64" : "x86", "7z.dll");
                if (!File.Exists(lib)) lib = Path.Combine(baseDir, "7z.dll");
                if (!File.Exists(lib))
                    throw new FileNotFoundException("The archive engine (7z.dll) is missing. Please reinstall KUDUPACK.", lib);
                SevenZipBase.SetLibraryPath(lib);
                MoreFormats.Register();
                _initialized = true;
            }
        }

        /// <summary>True for a file whose name ends like an archive KUDUPACK opens.</summary>
        public static bool LooksLikeArchive(string path) =>
            !string.IsNullOrEmpty(path) && File.Exists(path) && LooksLikeArchiveName(path);

        /// <summary>True for a file KUDUPACK opens in its window: an archive, or a locked file (.gpg, .age).</summary>
        public static bool CanOpen(string path) =>
            !string.IsNullOrEmpty(path) && File.Exists(path) && (LooksLikeArchiveName(path) || LockedFiles.IsLocked(path));

        /// <summary>True when a name ends like an archive's (the file need not exist, as for one inside an archive).</summary>
        public static bool LooksLikeArchiveName(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            var name = path.ToLowerInvariant();
            return OpenExtensions.Any(ext => name.EndsWith(ext, StringComparison.Ordinal)) || System.Text.RegularExpressions.Regex.IsMatch(name, @"\.(part\d+\.rar|r\d\d|z\d\d)$");
        }
    }
}
