// Commands for scripts: list, extract, test, create, find and repair archives without a window. Each runs to the end and
// ends with the usual exit codes (Scripting.cs). Nobody can be asked anything here, so files already there are never
// replaced unless --existing replace says so, and password-protected archives are left to the window (no password on a
// command line). What this writes stays in English: scripts read it. lang.py: only Lang.T texts
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace Kudupack.Core
{
    public static class Commands
    {
        /// <summary>The commands, as typed after "--".</summary>
        private static readonly string[] Names = { "list", "extract", "test", "create", "find", "repair", "help" };

        /// <summary>The help shown by --help.</summary>
        public const string HelpText =
@"Commands for scripts (password-protected archives, and files locked with OpenPGP or age
(.gpg, .age), are left to the window):

  --list <archive>                     every file in it: size, date and path
        [--csv]                        as CSV instead
  --extract <archive>... [--to <folder>]
                                       takes everything out (without --to: into a new folder
                                       named after each archive, beside it); names that would
                                       land outside the folder are never written
        [--existing keep-both|skip|replace]
                                       files already there: kept and the new one renamed
                                       (the usual), left as they are, or replaced
  --test <archive>...                  checks every file can be unpacked and is whole
  --create <new archive> <files or folders>...
                                       packs them; the kind comes from the ending: .zip, .7z,
                                       .tar, .tar.gz, .tar.bz2, .tar.xz, or .iso for a disc
                                       image (never replaces a file)
        [--level 0-4]                  0 just stores, 2 the usual, 4 the tightest
        [--disc-name <name>]           .iso only: the disc's name (else from the file name)
  --find <name or pattern> --in <folder> [--subfolders] [--csv]
                                       which archives in the folder hold files with that name
                                       (a part of it, or * and ?; several apart with ;)
  --repair <zip> [--to <new zip>]      saves what can be saved from a damaged ZIP into
                                       ""name (repaired).zip"" (the damaged one is only read)
  --help                               this

Exit codes for each: --list 1 when it's empty; --extract 1 when some files couldn't come out
or were left out; --test 1 when something is damaged; --find 1 when nothing was found or an
archive couldn't be read; --repair 1 when some files were lost.";

        /// <summary>True when the command line asks for one of the commands (else the window opens as usual).</summary>
        public static bool IsScript(string[] args)
        {
            var first = args?.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a));
            return first != null && first.StartsWith("--", StringComparison.Ordinal) &&
                Names.Contains(first.Substring(2).Split('=')[0].ToLowerInvariant());
        }

        /// <summary>Runs a command and returns its exit code.</summary>
        public static int Run(string[] args) => ScriptOutput.Run(() =>
        {
            try
            {
                return Do(args);
            }
            catch (Exception ex) when (ex is SevenZip.SevenZipException || ex is OperationCanceledException)
            {
                // The archive engine's own troubles are "couldn't be done" too, said in its words.
                throw new InvalidOperationException(ex.Message, ex);
            }
        });

        private static int Do(string[] args)
        {
            var a = ScriptArgs.Parse(args, "csv", "subfolders", "help");
            switch (a.Command)
            {
                case "list": return List(a);
                case "extract": return Extract(a);
                case "test": return Test(a);
                case "create": return Create(a);
                case "find": return Find(a);
                case "repair": return Repair(a);
                default:
                    a.NothingElse();
                    return ScriptOutput.Help(HelpText);
            }
        }

        // ------------------------------------------------------------------ the commands

        private static int List(ScriptArgs a)
        {
            var given = a.Expect(1, "one archive")[0];
            var csv = a.Has("csv");
            a.NothingElse();
            var path = Existing(given);
            using (var s = OpenOrRefuse(path))
            {
                if (csv) ScriptOutput.Line("Path,Size,Modified");
                foreach (var f in s.AllFiles.OrderBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase))
                {
                    var when = f.Modified <= new DateTime(1981, 1, 1) ? "" : f.Modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                    ScriptOutput.Line(csv
                        ? $"{Csv(f.FullPath)},{f.Size},{when}"
                        : $"{f.Size,14:N0}  {when,-16}  {f.FullPath}");
                }
                if (!csv) ScriptOutput.Line($"{Count(s.AllFiles.Count, "file")}, {Paths.FormatSize(s.UnpackedSize)} unpacked ({s.FormatName}).");
                return s.AllFiles.Count == 0 ? ScriptExit.Found : ScriptExit.Done;
            }
        }

        private static int Extract(ScriptArgs a)
        {
            var given = a.AtLeastOne("one or more archives");
            var to = a.Value("to");
            var existing = a.Choice("existing", "keep-both", "keep-both", "skip", "replace");
            a.NothingElse();
            var archives = given.Select(Existing).ToList();
            if (to != null) to = Path.GetFullPath(to);

            var done = 0;
            var problems = false;
            foreach (var path in archives)
            {
                try
                {
                    using (var s = OpenOrRefuse(path))
                    {
                        if (s.HasEncrypted) throw new InvalidOperationException(Locked(path));
                        var folder = to ?? Paths.UniqueFolder(Path.GetDirectoryName(path), Paths.ArchiveBaseName(path));
                        Directory.CreateDirectory(folder);
                        var report = s.ExtractAll(folder, Reporter(question => existing == "replace" ? OverwriteChoice.Replace
                            : existing == "skip" ? OverwriteChoice.Skip : OverwriteChoice.KeepBoth));
                        var notes = new List<string>();
                        if (report.Replaced > 0) notes.Add($"{report.Replaced} replaced");
                        if (report.KeptBoth > 0) notes.Add($"{report.KeptBoth} already there kept, the new ones renamed");
                        if (report.Skipped > 0) notes.Add($"{report.Skipped} already there left as they were");
                        ScriptOutput.Line($"{Path.GetFileName(path)}: {Count(s.AllFiles.Count - report.Unsafe.Count - report.Skipped, "file")} into {folder}" +
                            (notes.Count > 0 ? " (" + string.Join("; ", notes) + ")" : "") + ".");
                        foreach (var name in report.Unsafe)
                            ScriptOutput.Problem($"  Not written, its name would land outside the folder: {name}");
                        if (report.Unsafe.Count > 0 || report.Skipped > 0) problems = true;
                        done++;
                    }
                }
                catch (Exception ex) when (Expected(ex))
                {
                    ScriptOutput.Problem($"{Path.GetFileName(path)}: {ex.Message}");
                    problems = true;
                }
            }
            if (done == 0) return ScriptExit.Failed;
            return problems ? ScriptExit.Found : ScriptExit.Done;
        }

        private static int Test(ScriptArgs a)
        {
            var given = a.AtLeastOne("one or more archives");
            a.NothingElse();
            var archives = given.Select(Existing).ToList();
            var whole = 0;
            var damaged = 0;
            var unread = 0;
            foreach (var path in archives)
            {
                try
                {
                    using (var s = OpenOrRefuse(path))
                    {
                        if (s.HasEncrypted) throw new InvalidOperationException(Locked(path));
                        var ok = s.Test(Reporter(null));
                        ScriptOutput.Line($"{(ok ? "whole  " : "damaged")}  {path}");
                        if (ok) whole++;
                        else damaged++;
                    }
                }
                catch (Exception ex) when (Expected(ex))
                {
                    // An archive that can't even be opened is damaged too (or isn't one).
                    ScriptOutput.Line($"damaged  {path}");
                    ScriptOutput.Problem($"  {ex.Message}");
                    unread++;
                }
            }
            ScriptOutput.Line($"{Count(whole, "archive")} whole, {damaged + unread} damaged or unreadable.");
            if (whole == 0 && damaged == 0) return ScriptExit.Failed;
            return damaged + unread > 0 ? ScriptExit.Found : ScriptExit.Done;
        }

        private static int Create(ScriptArgs a)
        {
            var plain = a.Plain;
            if (plain.Count < 2) throw new ScriptUsageException("--create needs the new archive's name, then the files or folders to put in it.");
            var output = Path.GetFullPath(plain[0]);
            if (LockedFiles.IsLocked(output))
                throw new ScriptUsageException("Locked archives (.gpg, .age) are made in the window: passwords and keys aren't taken on a command line.");
            var format = FormatOf(output) ?? throw new ScriptUsageException(
                "The new archive's name must end in .zip, .7z, .tar, .tar.gz, .tar.bz2, .tar.xz or .iso.");
            var level = a.Number("level", 2, 0, 4);
            var discName = a.Value("disc-name");
            if (discName != null && format != CreateFormat.Iso) throw new ScriptUsageException("--disc-name is only for .iso disc images.");
            a.NothingElse();
            var inputs = plain.Skip(1).Select(p => Path.GetFullPath(p)).ToList();
            foreach (var i in inputs)
                if (!File.Exists(i) && !Directory.Exists(i)) throw new InvalidOperationException("There's no file or folder " + i);
            if (File.Exists(output) || Directory.Exists(output))
                throw new InvalidOperationException("There's already a file called " + output + ". Choose a new name: it is never replaced.");
            foreach (var i in inputs)
                if (string.Equals(i, output, StringComparison.OrdinalIgnoreCase) || (Directory.Exists(i) && Paths.IsInside(output, i)))
                    throw new InvalidOperationException("The new archive can't go inside what's being packed: " + i);

            var options = new CreateOptions { OutputPath = output, Format = format, Level = level, DiscName = discName };
            options.Inputs.AddRange(inputs);
            ArchiveCreator.Create(options, Reporter(null));
            var size = new FileInfo(output).Length;
            ScriptOutput.Line($"Made {output} ({Paths.FormatSize(size)}).");
            if (format == CreateFormat.Iso)
                ScriptOutput.Line($"Disc name: {IsoMaker.DiscName(discName ?? Path.GetFileNameWithoutExtension(output))}" +
                    (options.UdfOnly ? " (UDF only: a file is 4 GB or bigger, or names or folders go too deep, so very old systems may not read it)" : ""));
            return ScriptExit.Done;
        }

        private static int Find(ScriptArgs a)
        {
            var typed = string.Join(" ", a.AtLeastOne("a name or pattern to look for"));
            var folder = a.Value("in") ?? throw new ScriptUsageException("--find needs --in <folder>.");
            var subfolders = a.Has("subfolders");
            var csv = a.Has("csv");
            a.NothingElse();
            folder = Path.GetFullPath(folder);
            if (!Directory.Exists(folder)) throw new InvalidOperationException("There's no folder " + folder);

            var archives = ArchiveSearch.ArchivesIn(folder, subfolders);
            ArchiveEngine.Init();
            var result = ArchiveSearch.Search(archives, typed, null, CancellationToken.None);
            if (csv) ScriptOutput.Line("Archive,Inside,Size,Modified");
            foreach (var h in result.Hits)
            {
                var when = h.Modified <= new DateTime(1981, 1, 1) ? "" : h.Modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                ScriptOutput.Line(csv ? $"{Csv(h.Archive)},{Csv(h.Inside)},{h.Size},{when}" : $"{h.Archive}  ›  {h.Inside}");
            }
            foreach (var s in result.Skipped) ScriptOutput.Problem("Couldn't look inside: " + s);
            if (!csv) ScriptOutput.Line($"{Count(result.Hits.Count, "file")} found in {Count(result.Archives, "archive")} looked through.");
            return result.Hits.Count == 0 || result.Skipped.Count > 0 ? ScriptExit.Found : ScriptExit.Done;
        }

        private static int Repair(ScriptArgs a)
        {
            var given = a.Expect(1, "one damaged ZIP")[0];
            var to = a.Value("to");
            a.NothingElse();
            var path = Existing(given);
            if (!ZipRepair.LooksLikeZip(path)) throw new InvalidOperationException(Path.GetFileName(path) + " doesn't look like a ZIP.");
            to = to == null ? ZipRepair.OutputPath(path) : Path.GetFullPath(to);
            if (string.Equals(to, path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The repaired copy needs a new name: the damaged ZIP is never written to.");
            if (File.Exists(to)) throw new InvalidOperationException("There's already a file called " + to + ". Choose a new name: it is never replaced.");

            var report = ZipRepair.Repair(path, to);
            ScriptOutput.Line($"Saved {Count(report.Saved.Count, "file")} whole into {report.Output}.");
            if (report.Unchecked.Count > 0) ScriptOutput.Line($"{Count(report.Unchecked.Count, "file")} kept without checking (locked or packed another way).");
            foreach (var lost in report.Lost) ScriptOutput.Problem("Lost: " + lost);
            return report.Lost.Count > 0 ? ScriptExit.Found : ScriptExit.Done;
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>The kind of archive a new name asks for by its ending, or null.</summary>
        public static CreateFormat? FormatOf(string name)
        {
            var n = name.ToLowerInvariant();
            if (n.EndsWith(".tar.gz") || n.EndsWith(".tgz")) return CreateFormat.TarGz;
            if (n.EndsWith(".tar.bz2") || n.EndsWith(".tbz2")) return CreateFormat.TarBz2;
            if (n.EndsWith(".tar.xz") || n.EndsWith(".txz")) return CreateFormat.TarXz;
            if (n.EndsWith(".tar")) return CreateFormat.Tar;
            if (n.EndsWith(".7z")) return CreateFormat.SevenZip;
            if (n.EndsWith(".zip")) return CreateFormat.Zip;
            if (n.EndsWith(".iso")) return CreateFormat.Iso;
            return null;
        }

        /// <summary>The full path of a file that must be there.</summary>
        private static string Existing(string path)
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full)) throw new InvalidOperationException("There's no file " + full);
            return full;
        }

        /// <summary>Opens an archive without asking for a password; a hidden list of files is refused in plain words.</summary>
        private static ArchiveSession OpenOrRefuse(string path)
        {
            try
            {
                return ArchiveSession.Open(path, Reporter(null));
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException(Locked(path));
            }
        }

        private static string Locked(string path) =>
            Path.GetFileName(path) + " is password-protected. Open it in the window: passwords aren't taken on a command line.";

        /// <summary>A reporter that asks nobody for passwords, answering files already there as told.</summary>
        private static ProgressReporter Reporter(Func<OverwriteQuestion, OverwriteChoice> overwrite) =>
            new ProgressReporter(null, null, CancellationToken.None, _ => null, overwrite);

        /// <summary>The problems one archive of several can have without stopping the rest.</summary>
        private static bool Expected(Exception ex) =>
            ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is InvalidDataException ||
            ex is OperationCanceledException || ex is SevenZip.SevenZipException || ex is ArgumentException || ex is NotSupportedException;

        /// <summary>"1 file", "3 files".</summary>
        private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n:N0} {what}s";

        /// <summary>A CSV field: quoted when needed; one that looks like a formula gets a ' first.</summary>
        public static string Csv(string text)
        {
            text = text ?? "";
            if (text.Length > 0 && "=+-@".IndexOf(text[0]) >= 0) text = "'" + text;
            return text.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
        }
    }
}
