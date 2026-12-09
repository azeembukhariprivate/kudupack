// An archive that is open in the window: reading its list of files, extracting safely (never outside the folder chosen,
// asking before replacing), testing, adding and deleting files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SevenZip;

namespace Kudupack.Core
{
    /// <summary>What an extraction left out or changed.</summary>
    public sealed class ExtractReport
    {
        /// <summary>Entries not extracted because their names would put them outside the folder (see <see cref="Paths.EntryTarget"/>).</summary>
        public List<string> Unsafe { get; } = new List<string>();
        /// <summary>How many files already there were replaced.</summary>
        public int Replaced { get; set; }
        /// <summary>How many files were left out because something was already there.</summary>
        public int Skipped { get; set; }
        /// <summary>How many were extracted under a new name beside a file already there.</summary>
        public int KeptBoth { get; set; }

        /// <summary>Adds another extraction's counts to these.</summary>
        public void Add(ExtractReport other)
        {
            Unsafe.AddRange(other.Unsafe);
            Replaced += other.Replaced;
            Skipped += other.Skipped;
            KeptBoth += other.KeptBoth;
        }

        /// <summary>A warning about the entries that were left out, or null when there were none.</summary>
        public string UnsafeWarning()
        {
            if (Unsafe.Count == 0) return null;
            var list = string.Join("\n", Unsafe.Take(8)) + (Unsafe.Count > 8 ? "\n" + Lang.T("…and {0} more", Unsafe.Count - 8) : string.Empty);
            // Whole sentences, so they can be put into the language in use.
            return (Unsafe.Count == 1
                       ? Lang.T("1 item wasn't extracted because its name would put it outside the folder you chose, or uses a name Windows reserves. Archives made to harm a PC use names like these, so be careful with the rest of this archive.")
                       : Lang.T("{0} items weren't extracted because their names would put them outside the folder you chose, or use names Windows reserves. Archives made to harm a PC use names like these, so be careful with the rest of this archive.", Unsafe.Count)) +
                   "\n\n" + list;
        }
    }

    /// <summary>An opened archive: its file tree plus the operations that act on it.</summary>
    public sealed class ArchiveSession : IDisposable
    {
        /// <summary>A temporary folder (for the TAR inside a .tar.gz), removed when the archive is closed.</summary>
        private string _tempDir;
        /// <summary>The archive's entries as 7-Zip lists them.</summary>
        private List<ArchiveFileInfo> _entries = new List<ArchiveFileInfo>();

        /// <summary>An archive not read yet (Open reads it).</summary>
        private ArchiveSession(string path)
        {
            SourcePath = path;
            WorkingPath = path;
        }

        /// <summary>The file the user opened.</summary>
        public string SourcePath { get; }

        /// <summary>The archive actually read. Differs from SourcePath for .tar.gz and similar.</summary>
        public string WorkingPath { get; private set; }

        /// <summary>The archive's file name, for the window's title.</summary>
        public string DisplayName => Path.GetFileName(SourcePath);
        /// <summary>The password given for the archive, if any.</summary>
        public string Password { get; private set; }
        /// <summary>The kind of archive, as 7-Zip found it.</summary>
        public InArchiveFormat Format { get; private set; }
        /// <summary>The kind of archive in words ("ZIP", "7Z", "TAR.GZ"...).</summary>
        public string FormatName { get; private set; } = string.Empty;
        /// <summary>The top folder of the archive.</summary>
        public ArchiveNode Root { get; private set; }
        /// <summary>Every file in the archive.</summary>
        public List<ArchiveNode> AllFiles { get; } = new List<ArchiveNode>();
        /// <summary>How many folders the archive has.</summary>
        public int FolderCount { get; private set; }
        /// <summary>The size of all the files when unpacked.</summary>
        public ulong UnpackedSize { get; private set; }
        /// <summary>The size of the archive file itself.</summary>
        public long PackedSize { get; private set; }
        /// <summary>True when some files are locked with a password.</summary>
        public bool HasEncrypted { get; private set; }
        /// <summary>True for an archive split into parts (.001, .part1.rar...).</summary>
        public bool IsMultiVolume { get; private set; }
        /// <summary>The files of a split archive.</summary>
        public List<string> VolumeFiles { get; private set; } = new List<string>();

        /// <summary>True when the archive read is inside the file opened (the TAR inside a .tar.gz).</summary>
        public bool IsNested => !string.Equals(WorkingPath, SourcePath, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// For an archive opened from inside another one: that archive's name (with the ones it's inside, "a.zip › b.zip"),
        /// otherwise null.
        /// </summary>
        public string InsideOf { get; private set; }

        /// <summary>Its name as shown: "a.zip › b.zip" for one inside another.</summary>
        public string ShownName => InsideOf == null ? DisplayName : InsideOf + " › " + DisplayName;

        /// <summary>The temporary folder holding an archive taken out of another one (removed when it's closed).</summary>
        private string _takenOutTo;

        /// <summary>
        /// Adding and deleting files works for single-volume ZIP and 7Z archives (not for one inside another: the change
        /// would only go into a temporary copy).
        /// </summary>
        public bool CanModify =>
            !IsNested && !IsMultiVolume && InsideOf == null &&
            (Format == InArchiveFormat.Zip || Format == InArchiveFormat.SevenZip);

        /// <summary>True when files are locked and no password has been given yet.</summary>
        public bool NeedsPassword => HasEncrypted && string.IsNullOrEmpty(Password);

        /// <summary>
        /// Opens and reads an archive (a known password can be given). Throws when it isn't one or can't be read.
        /// </summary>
        public static ArchiveSession Open(string path, ProgressReporter reporter, string knownPassword = null)
        {
            // A locked file (.gpg, .age) is unlocked first, by the window only (OpenUnlocked).
            if (LockedFiles.IsLocked(path)) throw new InvalidOperationException(LockedFiles.OpenInWindow(path));
            ArchiveEngine.Init();
            var session = new ArchiveSession(Path.GetFullPath(path)) { Password = knownPassword };
            try
            {
                session.Load(reporter);
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Opens the archive unlocked from a locked file (photos.zip from photos.zip.gpg). The unlocked copy's folder is
        /// removed when it's closed. Throws when it isn't an archive (the unlocked copy is then left to the caller).
        /// </summary>
        public static ArchiveSession OpenUnlocked(UnlockedFile unlocked, ProgressReporter r)
        {
            ArchiveEngine.Init();
            var session = new ArchiveSession(unlocked.FilePath);
            try
            {
                session.Load(r);
            }
            catch
            {
                session.Dispose();
                throw;
            }
            session.InsideOf = Path.GetFileName(unlocked.LockedPath);
            session.Unlocked = unlocked;
            session._takenOutTo = unlocked.Folder;
            return session;
        }

        /// <summary>For an archive unlocked from a locked file: that file, how it was locked and its signature; else null.</summary>
        public UnlockedFile Unlocked { get; private set; }

        /// <summary>The file the person opened: the locked file for an unlocked archive, else the archive itself.</summary>
        public string OutsidePath => Unlocked?.LockedPath ?? SourcePath;

        /// <summary>
        /// Opens an archive kept inside this one (a ZIP in a ZIP) in one step: it's taken out into a temporary folder,
        /// removed again when the archive is closed. Its own password is asked for when it has one.
        /// </summary>
        public ArchiveSession OpenInside(ArchiveNode node, ProgressReporter r)
        {
            if (node == null || node.IsFolder) throw new ArgumentException("Only a file can be opened as an archive.");
            var temp = Paths.NewTempFolder("inside");
            try
            {
                r.Status(Lang.T("Taking {0} out of {1}…", node.Name, DisplayName));
                var report = ExtractIndexes(temp, new[] { node.Index }, r);
                r.Token.ThrowIfCancellationRequested();
                var path = Paths.EntryTarget(temp, node.FullPath);
                if (path == null || !File.Exists(path)) path = Directory.GetFiles(temp, "*", SearchOption.AllDirectories).FirstOrDefault();
                if (report.Unsafe.Count > 0 || path == null || !File.Exists(path))
                    throw new IOException(Lang.T("{0} couldn't be taken out of {1}.", node.Name, DisplayName));
                var inner = Open(path, r);
                inner.InsideOf = ShownName;
                inner._takenOutTo = temp;
                return inner;
            }
            catch
            {
                Paths.TryDeleteFolder(temp);
                throw;
            }
        }

        /// <summary>Reads the list of files, unpacking the TAR first for a .tar.gz and the like.</summary>
        private void Load(ProgressReporter r)
        {
            r.Status("Reading " + DisplayName + "…");
            ReadIndex(SourcePath, r, out var data, out var format, out var volumes);
            Format = format;
            VolumeFiles = volumes;
            IsMultiVolume = volumes.Count > 1;
            PackedSize = volumes.Where(File.Exists).Sum(v => new FileInfo(v).Length);
            if (PackedSize == 0 && File.Exists(SourcePath)) PackedSize = new FileInfo(SourcePath).Length;
            FormatName = Label(format);

            // .tar.gz, .tgz, .tar.bz2, .tar.xz: open the TAR inside so the user sees the real files.
            if (IsSingleFileWrapper(format) && data.Count == 1 && !data[0].IsDirectory && InnerLooksLikeTar(data[0].FileName))
            {
                r.Status("Unpacking the TAR inside " + DisplayName + "…");
                _tempDir = Paths.NewTempFolder("open");
                var innerName = NameOf(Normalize(data[0].FileName));
                if (!innerName.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
                    innerName = Paths.ArchiveBaseName(SourcePath) + ".tar";
                // The name comes from inside the archive: keep it a plain file name (a name like "C:x.tar" would point
                // somewhere else on the disk).
                innerName = new string(innerName.Select(c => c < 32 || Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
                var tarPath = Path.Combine(_tempDir, innerName);

                using (var ex = NewExtractor(SourcePath))
                using (var fs = File.Create(tarPath))
                {
                    Hook(ex, r, null);
                    ex.ExtractFile(data[0].Index, fs);
                }
                r.Token.ThrowIfCancellationRequested();

                WorkingPath = tarPath;
                ReadIndex(WorkingPath, r, out data, out _, out _);
                FormatName = "TAR." + Label(format);
            }

            BuildTree(data);
        }

        /// <summary>Reads an archive's list of files, its kind and, when split, its parts.</summary>
        private void ReadIndex(string path, ProgressReporter r, out List<ArchiveFileInfo> data,
            out InArchiveFormat format, out List<string> volumes)
        {
            for (var attempt = 0; ; attempt++)
            {
                r.Token.ThrowIfCancellationRequested();
                try
                {
                    using (var ex = NewExtractor(path))
                    {
                        data = ex.ArchiveFileData.ToList();
                        format = ex.Format;
                        volumes = ex.VolumeFileNames?.ToList() ?? new List<string>();
                        if (volumes.Count == 0) volumes.Add(path);
                        return;
                    }
                }
                catch (SevenZipException) when (attempt < 3 && MayHaveEncryptedNames(SourcePath))
                {
                    var hint = attempt == 0
                        ? DisplayName + " may be password-protected."
                        : "That password didn't work for " + DisplayName + ". Try again.";
                    var pw = r.AskPassword(hint);
                    if (pw == null) throw new OperationCanceledException();
                    Password = pw;
                }
            }
        }

        /// <summary>Builds the folder tree from the list of files.</summary>
        private void BuildTree(List<ArchiveFileInfo> data)
        {
            _entries = data;
            Root = new ArchiveNode { Name = DisplayName, IsFolder = true, FullPath = string.Empty, IsExpanded = true };
            var folders = new Dictionary<string, ArchiveNode>(StringComparer.OrdinalIgnoreCase) { [string.Empty] = Root };

            foreach (var e in data)
            {
                var p = Normalize(e.FileName);
                if (p.Length == 0)
                {
                    // A single compressed file (e.g. notes.txt.gz) can have no stored name.
                    if (e.IsDirectory || data.Count != 1) continue;
                    p = Paths.ArchiveBaseName(SourcePath);
                }

                if (e.IsDirectory)
                {
                    var folder = GetFolder(folders, p);
                    folder.Index = e.Index;
                    folder.Modified = e.LastWriteTime;
                    continue;
                }

                var parent = GetFolder(folders, ParentOf(p));
                var node = new ArchiveNode
                {
                    Name = NameOf(p),
                    FullPath = p,
                    IsFolder = false,
                    Size = e.Size,
                    Modified = e.LastWriteTime,
                    Encrypted = e.Encrypted,
                    Index = e.Index,
                    Parent = parent
                };
                parent.Children.Add(node);
                AllFiles.Add(node);
                UnpackedSize += e.Size;
                if (e.Encrypted) HasEncrypted = true;
            }

            FolderCount = folders.Count - 1;
            Root.SortChildren();
        }

        /// <summary>
        /// The folder at a path inside the archive, made (with the folders above it) when it isn't there yet.
        /// </summary>
        private static ArchiveNode GetFolder(Dictionary<string, ArchiveNode> folders, string path)
        {
            if (folders.TryGetValue(path, out var existing)) return existing;
            var parent = GetFolder(folders, ParentOf(path));
            var node = new ArchiveNode { Name = NameOf(path), FullPath = path, IsFolder = true, Parent = parent };
            parent.Children.Add(node);
            parent.SubFolders.Add(node);
            folders[path] = node;
            return node;
        }

        // ---------- Operations ----------

        /// <summary>Extracts everything into a folder.</summary>
        public ExtractReport ExtractAll(string destination, ProgressReporter r) => Extract(destination, null, r);

        /// <summary>
        /// Extracts the entries given into a folder: never outside it, asking before replacing what's there, and
        /// keeping the "downloaded from the internet" mark.
        /// </summary>
        public ExtractReport ExtractIndexes(string destination, IEnumerable<int> indexes, ProgressReporter r)
        {
            var list = indexes.Distinct().OrderBy(i => i).ToArray();
            return list.Length == 0 ? new ExtractReport() : Extract(destination, list, r);
        }

        /// <summary>
        /// Extracts everything (indexes null) or some entries into a folder. Entries whose names would land outside the
        /// folder are never written, and when files already exist the user chooses to replace, keep both or skip them.
        /// </summary>
        private ExtractReport Extract(string destination, int[] indexes, ProgressReporter r)
        {
            Paths.EnsureWritable(destination);
            var report = new ExtractReport();
            var wanted = indexes == null ? null : new HashSet<int>(indexes);
            var skip = new HashSet<int>();
            var existing = new List<(int Index, string Name, string Target)>();
            var written = new List<(int Index, string Target)>();

            foreach (var e in _entries)
            {
                if (wanted != null && !wanted.Contains(e.Index)) continue;
                var name = EngineName(e);
                var target = Paths.EntryTarget(destination, name);
                if (target == null)
                {
                    skip.Add(e.Index);
                    report.Unsafe.Add(name);
                }
                else if (!e.IsDirectory)
                {
                    if (File.Exists(target)) existing.Add((e.Index, name, target));
                    written.Add((e.Index, target));
                }
            }

            var choice = OverwriteChoice.Replace;
            if (existing.Count > 0)
            {
                choice = r.AskOverwrite(new OverwriteQuestion
                {
                    Folder = destination,
                    Names = existing.Select(x => x.Target.Substring(destination.TrimEnd('\\', '/').Length).TrimStart('\\', '/')).ToList()
                });
                if (choice == OverwriteChoice.Cancel) throw new OperationCanceledException();
                if (choice == OverwriteChoice.Replace) report.Replaced = existing.Count;
                else
                {
                    // Skipped here; "keep both" extracts them again below, under new names.
                    foreach (var x in existing) skip.Add(x.Index);
                    if (choice == OverwriteChoice.Skip) report.Skipped = existing.Count;
                }
            }

            WithPassword(r, () =>
            {
                using (var ex = NewExtractor(WorkingPath))
                {
                    Hook(ex, r, skip);
                    if (indexes == null) ex.ExtractArchive(destination);
                    else ex.ExtractFiles(destination, indexes);
                }
            });

            var marked = new List<string>();
            foreach (var w in written)
                if (!skip.Contains(w.Index)) marked.Add(w.Target);

            if (choice == OverwriteChoice.KeepBoth)
            {
                // Extract the clashing files on their own, then move each one in beside the file it would have replaced.
                var temp = Paths.NewTempFolder("keep");
                try
                {
                    var list = existing.Select(x => x.Index).Distinct().OrderBy(i => i).ToArray();
                    WithPassword(r, () =>
                    {
                        using (var ex = NewExtractor(WorkingPath))
                        {
                            Hook(ex, r, null);
                            ex.ExtractFiles(temp, list);
                        }
                    });
                    foreach (var x in existing)
                    {
                        var extracted = Paths.EntryTarget(temp, x.Name);
                        if (extracted == null || !File.Exists(extracted)) continue;
                        var moved = Paths.UniqueFilePath(Path.GetDirectoryName(x.Target), Path.GetFileName(x.Target));
                        File.Move(extracted, moved);
                        marked.Add(moved);
                        report.KeptBoth++;
                    }
                }
                finally
                {
                    Paths.TryDeleteFolder(temp);
                }
            }

            // Files from a downloaded archive keep the "downloaded from the internet" mark, so Windows still warns about them.
            ZoneMark.Apply(marked, ZoneMark.Read(SourcePath));
            return report;
        }

        /// <summary>The name the archive engine extracts an entry under (it makes one up for entries without a name).</summary>
        private string EngineName(ArchiveFileInfo e)
        {
            if (!string.IsNullOrEmpty(e.FileName)) return e.FileName;
            if (_entries.Count != 1) return "[no name] " + e.Index;
            var name = Path.GetFileName(WorkingPath);
            var dot = name.LastIndexOf('.');
            if (dot > 0) name = name.Substring(0, dot);
            return name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ? name : name + ".tar";
        }

        /// <summary>Checks every file can be unpacked and matches its checksum. True when all are whole.</summary>
        public bool Test(ProgressReporter r)
        {
            var ok = false;
            WithPassword(r, () =>
            {
                using (var ex = NewExtractor(WorkingPath))
                {
                    Hook(ex, r, null);
                    ok = ex.Check();
                }
            });
            return ok;
        }

        /// <summary>A file's contents in memory (for the preview).</summary>
        public byte[] ReadFile(ArchiveNode node, ProgressReporter r)
        {
            byte[] result = null;
            WithPassword(r, () =>
            {
                using (var ex = NewExtractor(WorkingPath))
                using (var ms = new MemoryStream())
                {
                    ex.ExtractFile(node.Index, ms);
                    result = ms.ToArray();
                }
            });
            return result;
        }

        /// <summary>Adds files and folders to the archive (ZIP and 7Z only), inside a folder of it.</summary>
        public void AddFiles(IEnumerable<string> paths, string intoFolder, ProgressReporter r)
        {
            if (!CanModify) throw new InvalidOperationException("Files can only be added to ZIP and 7Z archives.");
            var map = ArchiveCreator.BuildEntryMap(paths, intoFolder);
            if (map.Count == 0) return;

            WithPassword(r, () =>
            {
                var c = new SevenZipCompressor
                {
                    ArchiveFormat = Format == InArchiveFormat.Zip ? OutArchiveFormat.Zip : OutArchiveFormat.SevenZip,
                    CompressionMode = CompressionMode.Append,
                    CompressionLevel = CompressionLevel.Normal,
                    DirectoryStructure = true,
                    IncludeEmptyDirectories = true
                };
                if (Format == InArchiveFormat.Zip && !string.IsNullOrEmpty(Password))
                    c.ZipEncryptionMethod = ZipEncryptionMethod.Aes256;
                ArchiveCreator.Hook(c, r);
                c.CompressFileDictionary(map, SourcePath, Password ?? string.Empty);
            });
        }

        /// <summary>Deletes entries from the archive (ZIP and 7Z only).</summary>
        public void Delete(IEnumerable<int> indexes, ProgressReporter r)
        {
            if (!CanModify) throw new InvalidOperationException("Files can only be deleted from ZIP and 7Z archives.");
            var map = indexes.Distinct().ToDictionary(i => i, i => (string)null);
            if (map.Count == 0) return;

            WithPassword(r, () =>
            {
                var c = new SevenZipCompressor
                {
                    ArchiveFormat = Format == InArchiveFormat.Zip ? OutArchiveFormat.Zip : OutArchiveFormat.SevenZip
                };
                c.ModifyArchive(SourcePath, map, Password ?? string.Empty);
            });
        }

        /// <summary>
        /// A few lines about the archive for the Info window: its kind, size, number of files and folders, and whether
        /// it's locked.
        /// </summary>
        public string Describe()
        {
            var ratio = UnpackedSize > 0 && PackedSize > 0
                ? Lang.T(" ({0}% smaller)", Math.Max(0, 100 - (int)(PackedSize * 100.0 / UnpackedSize)))
                : string.Empty;
            var lines = new List<string>
            {
                Lang.T("File: {0}", SourcePath),
                Lang.T("Format: {0}", FormatName),
                Lang.T("Contents: {0} files, {1} folders", AllFiles.Count, FolderCount),
                Lang.T("Original size: {0}", Paths.FormatSize(UnpackedSize)),
                Lang.T("Archive size: {0}", Paths.FormatSize(PackedSize) + ratio),
                Lang.T("Password protected: {0}", Lang.T(HasEncrypted || !string.IsNullOrEmpty(Password) ? "Yes" : "No"))
            };
            if (IsMultiVolume) lines.Add(Lang.T("Parts: {0}", VolumeFiles.Count));
            return string.Join(Environment.NewLine, lines);
        }

        // ---------- Helpers ----------

        /// <summary>Runs an action, asking for the password first or again when needed.</summary>
        private void WithPassword(ProgressReporter r, Action action)
        {
            if (HasEncrypted && string.IsNullOrEmpty(Password))
            {
                var first = r.AskPassword(DisplayName + " is password-protected.");
                if (first == null) throw new OperationCanceledException();
                Password = first;
            }

            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    action();
                    r.Token.ThrowIfCancellationRequested();
                    return;
                }
                catch (Exception) when (r.Token.IsCancellationRequested)
                {
                    throw new OperationCanceledException();
                }
                catch (SevenZipException) when (HasEncrypted && attempt < 3)
                {
                    var pw = r.AskPassword("That password didn't work for " + DisplayName + ". Try again.");
                    if (pw == null) throw new OperationCanceledException();
                    Password = pw;
                }
            }
        }

        /// <summary>7-Zip's reader for a file, with the password when there is one.</summary>
        private SevenZipExtractor NewExtractor(string path)
        {
            // Kinds the library's own check misses (Zstandard, virtual disks...) are named to it.
            var kind = MoreFormats.Detect(path);
            if (kind != null)
                return string.IsNullOrEmpty(Password) ? new SevenZipExtractor(path, kind.Value) : new SevenZipExtractor(path, Password, kind.Value);
            return string.IsNullOrEmpty(Password) ? new SevenZipExtractor(path) : new SevenZipExtractor(path, Password);
        }

        /// <summary>
        /// Connects the reader's progress to the progress bar, stops it on Cancel, and leaves out the entries in
        /// `skip`.
        /// </summary>
        private static void Hook(SevenZipExtractor ex, ProgressReporter r, HashSet<int> skip)
        {
            ex.Extracting += (s, e) => r.Percent(e.PercentDone);
            // The engine raises this before it creates the file or folder, so skipped entries are never written.
            ex.FileExtractionStarted += (s, e) =>
            {
                if (r.Token.IsCancellationRequested) e.Cancel = true;
                else if (skip != null && skip.Contains(e.FileInfo.Index)) e.Skip = true;
            };
        }

        /// <summary>True for the kinds that hold just one packed file (GZ, BZ2, XZ...), often a TAR.</summary>
        private static bool IsSingleFileWrapper(InArchiveFormat f) =>
            f == InArchiveFormat.GZip || f == InArchiveFormat.BZip2 || f == InArchiveFormat.XZ ||
            f == InArchiveFormat.Lzma || f == InArchiveFormat.Lzw || f == MoreFormats.Zstd;

        /// <summary>True when the file inside looks like a TAR (by its name).</summary>
        private bool InnerLooksLikeTar(string innerName)
        {
            if (Normalize(innerName).EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) return true;
            var src = SourcePath.ToLowerInvariant();
            return src.EndsWith(".tgz") || src.EndsWith(".tbz") || src.EndsWith(".tbz2") ||
                   src.EndsWith(".txz") || src.EndsWith(".taz") || src.EndsWith(".tzst") || src.Contains(".tar.");
        }

        /// <summary>
        /// True for kinds that can hide their files' names behind the password (7Z), so a password may be needed just
        /// to list them.
        /// </summary>
        private static bool MayHaveEncryptedNames(string path)
        {
            var p = path.ToLowerInvariant();
            return p.EndsWith(".7z") || p.EndsWith(".rar") || p.EndsWith(".001") || p.EndsWith(".zip");
        }

        /// <summary>The kind of archive in words.</summary>
        private static string Label(InArchiveFormat f)
        {
            switch (f)
            {
                case InArchiveFormat.SevenZip: return "7Z";
                case InArchiveFormat.Zip: return "ZIP";
                case InArchiveFormat.Rar: return "RAR";
                case InArchiveFormat.Rar4: return "RAR";
                case InArchiveFormat.Tar: return "TAR";
                case InArchiveFormat.GZip: return "GZ";
                case InArchiveFormat.BZip2: return "BZ2";
                case InArchiveFormat.XZ: return "XZ";
                case InArchiveFormat.Iso: return "ISO";
                case InArchiveFormat.Udf: return "UDF";
                case InArchiveFormat.Cab: return "CAB";
                default: return MoreFormats.Label(f) ?? f.ToString().ToUpperInvariant();
            }
        }

        /// <summary>A path inside the archive with backslashes, and none at the start or end.</summary>
        private static string Normalize(string s) => (s ?? string.Empty).Replace('/', '\\').Trim('\\');

        /// <summary>The folder part of a path inside the archive.</summary>
        private static string ParentOf(string p)
        {
            var i = p.LastIndexOf('\\');
            return i < 0 ? string.Empty : p.Substring(0, i);
        }

        /// <summary>The last part of a path inside the archive.</summary>
        private static string NameOf(string p)
        {
            var i = p.LastIndexOf('\\');
            return i < 0 ? p : p.Substring(i + 1);
        }

        /// <summary>Removes the temporary folder, if any.</summary>
        public void Dispose()
        {
            if (_tempDir != null) Paths.TryDeleteFolder(_tempDir);
            _tempDir = null;
            if (_takenOutTo != null) Paths.TryDeleteFolder(_takenOutTo);
            _takenOutTo = null;
        }
    }
}
