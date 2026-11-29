// Finding which archive in a folder holds a file: every archive in the folder (and its subfolders, when asked) is read
// with 7-Zip, and the files inside whose names match what was typed are listed with their archive. Nothing is extracted;
// archives that hide their list of files behind a password are counted as skipped.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Kudupack.Core
{
    /// <summary>A file found inside an archive.</summary>
    public sealed class ArchiveHit
    {
        /// <summary>The archive.</summary>
        public string Archive { get; set; }
        /// <summary>The file's place inside it ("Reports\2024\summary.pdf").</summary>
        public string Inside { get; set; }
        /// <summary>Its size, unpacked.</summary>
        public ulong Size { get; set; }
        /// <summary>When it last changed.</summary>
        public DateTime Modified { get; set; }

        /// <summary>The archive's name.</summary>
        public string ArchiveName => Path.GetFileName(Archive);
        /// <summary>The file's name.</summary>
        public string Name => Inside.Contains('\\') ? Inside.Substring(Inside.LastIndexOf('\\') + 1) : Inside;
        /// <summary>The folder inside the archive it's in ("" at the top).</summary>
        public string FolderInside => Inside.Contains('\\') ? Inside.Substring(0, Inside.LastIndexOf('\\')) : string.Empty;
        /// <summary>Its size in words.</summary>
        public string SizeText => Paths.FormatSize(Size);
    }

    /// <summary>What a search found, and what it couldn't read.</summary>
    public sealed class ArchiveSearchResult
    {
        /// <summary>The files found.</summary>
        public List<ArchiveHit> Hits { get; } = new List<ArchiveHit>();
        /// <summary>How many archives were looked in.</summary>
        public int Archives { get; set; }
        /// <summary>Archives that couldn't be read (their list of files needs a password, or they're damaged), with why.</summary>
        public List<string> Skipped { get; } = new List<string>();
    }

    public static class ArchiveSearch
    {
        /// <summary>
        /// True when a name matches what was typed: a pattern with * and ? ("*.pdf", "report??.docx"), else a part of the
        /// name. Upper and lower case are the same; several things can be typed apart with ";".
        /// </summary>
        public static bool Matches(string typed, string name)
        {
            if (string.IsNullOrWhiteSpace(typed) || string.IsNullOrEmpty(name)) return false;
            foreach (var part in typed.Split(';').Select(p => p.Trim()).Where(p => p.Length > 0))
            {
                if (part.IndexOfAny(new[] { '*', '?' }) >= 0)
                {
                    var re = "^" + Regex.Escape(part).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                    if (Regex.IsMatch(name, re, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return true;
                }
                else if (name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>
        /// The archives to look in: files that look like archives, in the folder (and below it, when asked). Of an archive
        /// split into parts only the first part is taken (7-Zip reads the others with it); folders that can't be read are
        /// left out.
        /// </summary>
        public static List<string> ArchivesIn(string folder, bool subfolders, CancellationToken cancel = default)
        {
            var found = new List<string>();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return found;
            var stack = new Stack<string>();
            stack.Push(folder);
            while (stack.Count > 0)
            {
                cancel.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                try
                {
                    foreach (var f in Directory.GetFiles(dir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                        if (ArchiveEngine.LooksLikeArchive(f) && IsFirstPart(f)) found.Add(f);
                    if (subfolders)
                        foreach (var d in Directory.GetDirectories(dir))
                            if ((new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) == 0) stack.Push(d);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // A folder that can't be read is left out.
                }
            }
            return found;
        }

        /// <summary>False for the second and later parts of an archive split into parts (.002, .part2.rar, .r00, .z01).</summary>
        public static bool IsFirstPart(string path)
        {
            var name = Path.GetFileName(path).ToLowerInvariant();
            var m = Regex.Match(name, @"\.(\d{3})$");
            if (m.Success) return m.Groups[1].Value == "001";
            m = Regex.Match(name, @"\.part(\d+)\.rar$");
            if (m.Success) return int.Parse(m.Groups[1].Value) == 1;
            return !Regex.IsMatch(name, @"\.(r\d\d|z\d\d)$");
        }

        /// <summary>
        /// Looks inside each archive for files whose names match. <paramref name="progress"/> gets archives done and the
        /// total. An archive that can't be read is skipped and named in the result.
        /// </summary>
        public static ArchiveSearchResult Search(IList<string> archives, string typed, Action<int, int> progress, CancellationToken cancel)
        {
            var result = new ArchiveSearchResult();
            for (var i = 0; i < archives.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var path = archives[i];
                try
                {
                    // No one is asked for passwords here: an archive whose list of files is hidden is skipped.
                    var reporter = new ProgressReporter(null, null, cancel, _ => null);
                    using (var session = ArchiveSession.Open(path, reporter))
                    {
                        result.Archives++;
                        foreach (var f in session.AllFiles)
                            if (Matches(typed, f.Name))
                                result.Hits.Add(new ArchiveHit { Archive = path, Inside = f.FullPath, Size = f.Size, Modified = f.Modified });
                    }
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
                catch (OperationCanceledException)
                {
                    // 7-Zip wanted a password for the list of files (or the archive is damaged and looked locked); with
                    // nobody asked, that answer is "no", so the archive is skipped. Only Stop ends the search.
                    result.Skipped.Add(Path.GetFileName(path));
                }
                catch (Exception ex)
                {
                    result.Skipped.Add(Path.GetFileName(path) + ": " + ex.Message);
                }
                progress?.Invoke(i + 1, archives.Count);
            }
            return result;
        }
    }
}
