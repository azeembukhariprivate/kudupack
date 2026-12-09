// Making ISO disc images with Windows' own disc image maker (IMAPI2, part of every Windows since Vista), so nothing extra
// comes with KUDUPACK. The image has the three usual disc file systems (ISO 9660, Joliet and UDF), so every PC, Mac,
// player and virtual machine reads it. When something doesn't fit the two older ones (a file of 4 GB or more, names or
// folders deeper than they allow), the image is made again with UDF only, and the person is told. Data discs only: never
// bootable. The image is written under a temporary name first and only then given its own; the files are only read.
// lang.py: only Lang.T texts
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;

namespace Kudupack.Core
{
    public static class IsoMaker
    {
        /// <summary>The most characters a disc name can have (Windows' disc image maker allows 15).</summary>
        public const int DiscNameLength = 15;

        // Windows' disc image maker's file systems (FsiFileSystems).
        private const int Iso9660 = 1, Joliet = 2, Udf = 4;

        /// <summary>The biggest file ISO 9660 and Joliet can hold (one byte under 4 GB).</summary>
        public const long OlderLimit = uint.MaxValue;

        /// <summary>How deep folders can go in ISO 9660 and Joliet (8 levels, counting the disc itself).</summary>
        private const int OlderDepth = 7;

        /// <summary>Joliet's longest name.</summary>
        private const int OlderNameLength = 64;

        /// <summary>
        /// A disc name made from any text: only the letters, digits, "_" and "." discs allow (others become "_", a run of
        /// them one), at most 15 characters, "DISC" when nothing is left. "Holiday photos 2026" -> "Holiday_photos_".
        /// </summary>
        public static string DiscName(string text)
        {
            var sb = new StringBuilder();
            foreach (var c in (text ?? string.Empty).Trim())
            {
                var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '.';
                sb.Append(ok ? c : '_');
            }
            var name = Regex.Replace(sb.ToString(), "_{2,}", "_").Trim('_', '.');
            if (name.Length > DiscNameLength) name = name.Substring(0, DiscNameLength).TrimEnd('_', '.');
            return name.Length == 0 ? "DISC" : name;
        }

        /// <summary>
        /// True when what goes in can't be on the two older disc file systems, so the image is made with UDF only: a file
        /// of 4 GB or more, folders deeper than 8 levels, or a name longer than 64 characters.
        /// </summary>
        public static bool NeedsUdfOnly(IDictionary<string, string> map, Func<string, long> sizeOf)
        {
            foreach (var pair in map)
            {
                var parts = pair.Key.Split('\\');
                if (parts.Length - 1 > OlderDepth) return true;
                if (parts.Any(p => p.Length > OlderNameLength)) return true;
                if (pair.Value != null && sizeOf(pair.Value) > OlderLimit) return true;
            }
            return false;
        }

        /// <summary>
        /// Makes the image at `output` from the entry map (names inside -> files on disk, null for an empty folder).
        /// Returns true when it was made with UDF only.
        /// </summary>
        public static bool Make(Dictionary<string, string> map, string output, string discName, ProgressReporter r,
            bool udfOnly = false)
        {
            if (!udfOnly) udfOnly = NeedsUdfOnly(map, path => new FileInfo(path).Length);
            var unfinished = Paths.UniqueFilePath(Path.GetDirectoryName(output), Path.GetFileName(output) + ".unfinished");
            try
            {
                try
                {
                    Write(map, unfinished, DiscName(discName), udfOnly ? Udf : Iso9660 | Joliet | Udf, r);
                }
                catch (Exception ex) when (!udfOnly && ComError(ex) != null)
                {
                    // Something didn't fit the older file systems after all (Windows' maker knows their rules best).
                    r.Token.ThrowIfCancellationRequested();
                    TryDelete(unfinished);
                    udfOnly = true;
                    Write(map, unfinished, DiscName(discName), Udf, r);
                }
                r.Token.ThrowIfCancellationRequested();
                File.Move(unfinished, output);
                return udfOnly;
            }
            catch (Exception ex) when (ComError(ex) != null)
            {
                throw new InvalidOperationException(Lang.T("Windows couldn't make the disc image: {0}", Reason(ComError(ex))), ex);
            }
            finally
            {
                TryDelete(unfinished);
            }
        }

        /// <summary>Lays out the files with Windows' disc image maker and writes the image to `path`.</summary>
        private static void Write(Dictionary<string, string> map, string path, string discName, int fileSystems, ProgressReporter r)
        {
            r.Status(Lang.T("Collecting files…"));
            r.Percent(0);
            var type = Type.GetTypeFromProgID("IMAPI2FS.MsftFileSystemImage")
                       ?? throw new InvalidOperationException(Lang.T("Windows' disc image maker isn't on this PC, so ISO files can't be made here."));
            dynamic image = Activator.CreateInstance(type);
            var streams = new List<IStream>();
            IStream result = null;
            try
            {
                image.FileSystemsToCreate = fileSystems;
                image.FreeMediaBlocks = 0; // No limit: the image is as big as what goes in it.
                try
                {
                    image.VolumeName = discName;
                }
                catch (Exception ex) when (ComError(ex) != null)
                {
                    image.VolumeName = discName.ToUpperInvariant(); // ISO 9660 names are in capitals.
                }
                dynamic root = image.Root;

                var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var done = 0;
                foreach (var pair in map.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                {
                    r.Token.ThrowIfCancellationRequested();
                    var name = pair.Key.Replace('/', '\\').Trim('\\');
                    var parent = Path.GetDirectoryName(name);
                    AddFolders(root, folders, parent);
                    if (pair.Value == null)
                    {
                        AddFolders(root, folders, name);
                    }
                    else
                    {
                        var stream = OpenForReading(pair.Value);
                        streams.Add(stream);
                        root.AddFile("\\" + name, stream);
                    }
                    r.Percent(++done * 5 / map.Count);
                }

                r.Status(Lang.T("Making the disc image…"));
                dynamic made = image.CreateResultImage();
                result = (IStream)made.ImageStream;
                long total = (long)made.TotalBlocks * (int)made.BlockSize;
                Copy(result, path, total, r.Slice(5, 100));
            }
            finally
            {
                if (result != null) Marshal.ReleaseComObject(result);
                foreach (var s in streams) Marshal.ReleaseComObject(s);
                Marshal.FinalReleaseComObject(image);
            }
        }

        /// <summary>Adds a folder inside the image, and the folders it's in, once each.</summary>
        private static void AddFolders(dynamic root, HashSet<string> folders, string folder)
        {
            if (string.IsNullOrEmpty(folder) || folders.Contains(folder)) return;
            AddFolders(root, folders, Path.GetDirectoryName(folder));
            root.AddDirectory("\\" + folder);
            folders.Add(folder);
        }

        /// <summary>Copies the image Windows makes into the file, a megabyte at a time, stopping when Cancel is pressed.</summary>
        private static void Copy(IStream from, string path, long total, ProgressReporter r)
        {
            var buffer = new byte[1024 * 1024];
            var read = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                using (var to = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    long written = 0;
                    while (true)
                    {
                        r.Token.ThrowIfCancellationRequested();
                        Marshal.WriteInt32(read, 0);
                        from.Read(buffer, buffer.Length, read);
                        var n = Marshal.ReadInt32(read);
                        if (n <= 0) break;
                        to.Write(buffer, 0, n);
                        written += n;
                        if (total > 0) r.Percent((int)(written * 100 / total));
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(read);
            }
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
        private static extern void SHCreateStreamOnFileEx(string file, int mode, int attributes, bool create, IStream template, out IStream stream);

        /// <summary>A file opened for reading as Windows' streams, which the disc image maker reads from.</summary>
        private static IStream OpenForReading(string file)
        {
            const int read = 0, shareDenyNone = 0x40;
            SHCreateStreamOnFileEx(file, read | shareDenyNone, 0, false, null, out var stream);
            return stream;
        }

        /// <summary>What went wrong, in words, for the disc image maker's own error numbers.</summary>
        private static string Reason(COMException ex)
        {
            switch ((uint)ex.ErrorCode)
            {
                case 0xC0AAB121: return Lang.T("it's too big.");
                case 0xC0AAB130: return Lang.T("there are too many folders.");
                case 0xC0AAB110: return Lang.T("a name inside can't go on a disc.");
                default: return ex.Message;
            }
        }

        /// <summary>The disc image maker's own error inside an exception (late-bound calls may wrap it), or null.</summary>
        private static COMException ComError(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
                if (e is COMException com) return com;
            return null;
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
        }
    }
}
