// Repairing damaged ZIP files: every file whose contents still check out is saved into a new ZIP next to the damaged one
// ("name (repaired).zip"); the damaged file itself is never changed. Works without the list of files at the end of a ZIP
// (a download cut short), by finding each file's own header; packed data is copied as it is, never packed again.
// lang.py: only Lang.T texts
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Kudupack.Core
{
    /// <summary>What a repair saved and what it couldn't.</summary>
    public sealed class ZipRepairReport
    {
        /// <summary>The repaired ZIP.</summary>
        public string Output { get; set; }
        /// <summary>The files saved whole (their contents checked).</summary>
        public List<string> Saved { get; } = new List<string>();
        /// <summary>Files kept as they were without being checked (locked with a password, or packed in a way only 7-Zip reads).</summary>
        public List<string> Unchecked { get; } = new List<string>();
        /// <summary>Files that couldn't be saved, each with why.</summary>
        public List<LostFile> Lost { get; } = new List<LostFile>();
        /// <summary>Folders kept.</summary>
        public int Folders { get; set; }
        /// <summary>True when the ZIP's list of files (at its end) was there to help.</summary>
        public bool HadList { get; set; }
    }

    /// <summary>A file a repair couldn't save.</summary>
    public sealed class LostFile
    {
        /// <summary>Its name in the ZIP.</summary>
        public string Name { get; set; }
        /// <summary>Why, in words (in English; put into the language when shown).</summary>
        public string Why { get; set; }
        public override string ToString() => Name + ": " + Why;
    }

    /// <summary>Finds what can be saved in a damaged ZIP and writes it into a new one.</summary>
    public static class ZipRepair
    {
        private const uint LocalSig = 0x04034b50, CentralSig = 0x02014b50, EndSig = 0x06054b50, Zip64EndSig = 0x06064b50,
            Zip64LocatorSig = 0x07064b50, DescriptorSig = 0x08074b50;

        /// <summary>True when a file looks like a ZIP (by its name, or by starting like one).</summary>
        public static bool LooksLikeZip(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".zip" || ext == ".zipx" || ext == ".jar" || ext == ".apk" || ext == ".docx" || ext == ".xlsx" || ext == ".pptx" ||
                ext == ".odt" || ext == ".ods" || ext == ".odp" || ext == ".epub") return true;
            try
            {
                using (var f = File.OpenRead(path))
                {
                    var b = new byte[4];
                    return f.Read(b, 0, 4) == 4 && BitConverter.ToUInt32(b, 0) == LocalSig;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        /// <summary>Where the repaired copy goes: "name (repaired).zip" beside it, or "(repaired 2)" and so on when taken.</summary>
        public static string OutputPath(string source)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(source));
            var name = Path.GetFileNameWithoutExtension(source);
            var ext = Path.GetExtension(source);
            if (string.IsNullOrEmpty(ext)) ext = ".zip";
            for (var i = 1; ; i++)
            {
                var path = Path.Combine(folder, name + (i == 1 ? " (repaired)" : $" (repaired {i})") + ext);
                if (!File.Exists(path) && !File.Exists(path + ".unfinished")) return path;
            }
        }

        /// <summary>One file as found in the damaged ZIP.</summary>
        private sealed class Entry
        {
            public long HeaderAt, DataAt, Packed, Size;
            public ushort Version = 20, Flags, Method, Time, Date, MadeBy = 20;
            public uint Crc, Attributes;
            public byte[] NameBytes, Extra = new byte[0];
            public string Name;
            public bool IsFolder => Name.EndsWith("/", StringComparison.Ordinal) || Name.EndsWith("\\", StringComparison.Ordinal);
            public bool Encrypted => (Flags & 1) != 0;
            public bool HasDescriptor => (Flags & 8) != 0;
            public bool Checked;
            public long NewOffset;
        }

        /// <summary>
        /// Repairs <paramref name="source"/> into <paramref name="target"/> (written as "target.unfinished" first, then
        /// renamed). Throws InvalidDataException when nothing at all can be saved.
        /// </summary>
        public static ZipRepairReport Repair(string source, string target, ProgressReporter r = null)
        {
            r = r ?? ProgressReporter.None;
            var report = new ZipRepairReport { Output = target };
            var kept = new List<Entry>();
            HashSet<string> listedNames;
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess))
            {
                var listed = ReadList(input);
                report.HadList = listed != null;
                var byName = new Dictionary<string, int>(StringComparer.Ordinal);
                listedNames = new HashSet<string>(listed?.Values.Select(k => k.Name) ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
                long position = 0;
                while (true)
                {
                    r.Token.ThrowIfCancellationRequested();
                    var at = Find(input, position, LocalSig);
                    if (at < 0) break;
                    r.Percent((int)(at * 90 / Math.Max(1, input.Length)));
                    var entry = ReadLocal(input, at);
                    if (entry == null) { position = at + 4; continue; }
                    if (listed != null && listed.TryGetValue(at, out var known)) Merge(entry, known);
                    else if (listed != null && !listedNames.Contains(entry.Name))
                    {
                        // Not in the list of files: something inside a file (a ZIP kept in the ZIP), not a file of its own.
                        position = at + 4;
                        continue;
                    }

                    string why = null;
                    if (entry.IsFolder)
                    {
                        entry.Packed = 0;
                        entry.Checked = true;
                    }
                    else if (entry.HasDescriptor && (listed == null || !listed.ContainsKey(at)) && !FindDescriptor(input, entry))
                        why = Shown("its end couldn't be found");
                    else if (entry.DataAt + entry.Packed > input.Length)
                        why = Shown("the ZIP ends before it does");
                    else if (entry.Encrypted || (entry.Method != 0 && entry.Method != 8))
                        entry.Checked = false;
                    else
                    {
                        why = Check(input, entry, r);
                        entry.Checked = why == null;
                    }

                    if (why != null)
                    {
                        report.Lost.Add(new LostFile { Name = entry.Name, Why = why });
                        position = at + 4; // its size can't be trusted: look for the next file right after its header
                        continue;
                    }
                    // A name seen before (a file added again later): the later one wins, where the earlier one was.
                    if (byName.TryGetValue(entry.Name, out var i)) kept[i] = entry;
                    else
                    {
                        byName[entry.Name] = kept.Count;
                        kept.Add(entry);
                    }
                    position = entry.DataAt + entry.Packed;
                }

                if (kept.Count == 0)
                    throw new InvalidDataException(Shown("Nothing in this file could be saved: no file in it is whole."));

                var unfinished = target + ".unfinished";
                try
                {
                    using (var output = new FileStream(unfinished, FileMode.Create, FileAccess.Write, FileShare.None))
                        Write(input, output, kept, r);
                    if (File.Exists(target)) File.Delete(target);
                    File.Move(unfinished, target);
                }
                catch
                {
                    try { File.Delete(unfinished); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
                    throw;
                }
            }

            foreach (var e in kept)
            {
                if (e.IsFolder) report.Folders++;
                else if (e.Checked) report.Saved.Add(e.Name);
                else report.Unchecked.Add(e.Name);
            }
            // A file lost once but found whole later (added again) isn't lost.
            report.Lost.RemoveAll(l => kept.Any(k => k.Name == l.Name));
            // Files the list names whose own header was too damaged to be found.
            foreach (var name in listedNames.Where(n => !kept.Any(k => k.Name == n) && !report.Lost.Any(l => l.Name == n)).OrderBy(n => n, StringComparer.Ordinal))
                report.Lost.Add(new LostFile { Name = name, Why = Shown("its start is damaged") });
            r.Percent(100);
            return report;
        }

        // ------------------------------------------------------------------ reading

        /// <summary>A file's header where a ZIP file begins (null when it doesn't look like one).</summary>
        private static Entry ReadLocal(FileStream input, long at)
        {
            var h = ReadAt(input, at, 30);
            if (h.Length < 30) return null;
            var e = new Entry
            {
                HeaderAt = at,
                Version = U16(h, 4),
                Flags = U16(h, 6),
                Method = U16(h, 8),
                Time = U16(h, 10),
                Date = U16(h, 12),
                Crc = U32(h, 14),
                Packed = U32(h, 18),
                Size = U32(h, 22)
            };
            var nameLength = U16(h, 26);
            var extraLength = U16(h, 28);
            if (nameLength == 0 || nameLength > 4096 || e.Version > 100 || !KnownMethod(e.Method)) return null;
            e.NameBytes = ReadAt(input, at + 30, nameLength);
            if (e.NameBytes.Length < nameLength || e.NameBytes.Any(b => b == 0)) return null;
            var extra = ReadAt(input, at + 30 + nameLength, extraLength);
            if (extra.Length < extraLength) return null;
            e.DataAt = at + 30 + nameLength + extraLength;
            e.Name = NameOf(e.NameBytes, e.Flags);
            ApplyZip64(extra, e, false);
            e.Extra = WithoutZip64(extra);
            return e;
        }

        /// <summary>The ways of packing a ZIP may use (stored, deflate, deflate64, bzip2, LZMA, zstd, xz, PPMd, encrypted with AES...).</summary>
        private static bool KnownMethod(ushort m) => m == 0 || m == 8 || m == 9 || m == 12 || m == 14 || m == 93 || m == 95 || m == 98 || m == 99;

        /// <summary>The ZIP's own list of files at its end, by where each file's header is; null when it's missing or damaged.</summary>
        private static Dictionary<long, Entry> ReadList(FileStream input)
        {
            try
            {
                var tailLength = (int)Math.Min(input.Length, 65536 + 22);
                var tail = ReadAt(input, input.Length - tailLength, tailLength);
                var end = -1;
                for (var i = tail.Length - 22; i >= 0; i--)
                    if (U32(tail, i) == EndSig) { end = i; break; }
                if (end < 0) return null;
                long count = U16(tail, end + 10);
                long listAt = U32(tail, end + 16);
                long listSize = U32(tail, end + 12);
                var endAt = input.Length - tailLength + end;
                if (endAt >= 20 && (count == 0xFFFF || listAt == 0xFFFFFFFF || listSize == 0xFFFFFFFF))
                {
                    var locator = ReadAt(input, endAt - 20, 20);
                    if (U32(locator, 0) == Zip64LocatorSig)
                    {
                        var z = ReadAt(input, (long)U64(locator, 8), 56);
                        if (z.Length == 56 && U32(z, 0) == Zip64EndSig)
                        {
                            count = (long)U64(z, 32);
                            listSize = (long)U64(z, 40);
                            listAt = (long)U64(z, 48);
                        }
                    }
                }
                // Data put before the ZIP (a self-extracting program) moves everything along by the same amount.
                var shift = endAt - listSize - listAt;
                if (listSize <= 0 || count <= 0 || listAt + shift < 0) return null;
                var list = ReadAt(input, listAt + shift, (int)Math.Min(listSize, int.MaxValue));
                var result = new Dictionary<long, Entry>();
                var p = 0;
                for (long n = 0; n < count && p + 46 <= list.Length; n++)
                {
                    if (U32(list, p) != CentralSig) return result.Count > 0 ? result : null;
                    var e = new Entry
                    {
                        MadeBy = U16(list, p + 4),
                        Version = U16(list, p + 6),
                        Flags = U16(list, p + 8),
                        Method = U16(list, p + 10),
                        Time = U16(list, p + 12),
                        Date = U16(list, p + 14),
                        Crc = U32(list, p + 16),
                        Packed = U32(list, p + 20),
                        Size = U32(list, p + 24),
                        Attributes = U32(list, p + 38),
                        HeaderAt = U32(list, p + 42)
                    };
                    int nameLength = U16(list, p + 28), extraLength = U16(list, p + 30), commentLength = U16(list, p + 32);
                    if (p + 46 + nameLength + extraLength > list.Length) break;
                    e.NameBytes = list.Skip(p + 46).Take(nameLength).ToArray();
                    e.Name = NameOf(e.NameBytes, e.Flags);
                    ApplyZip64(list.Skip(p + 46 + nameLength).Take(extraLength).ToArray(), e, true);
                    e.HeaderAt += shift;
                    result[e.HeaderAt] = e;
                    p += 46 + nameLength + extraLength + commentLength;
                }
                return result.Count > 0 ? result : null;
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is OverflowException)
            {
                return null;
            }
        }

        /// <summary>Takes what the list of files says (it knows sizes a file's own header may leave out).</summary>
        private static void Merge(Entry e, Entry known)
        {
            e.Crc = known.Crc;
            e.Packed = known.Packed;
            e.Size = known.Size;
            e.Attributes = known.Attributes;
            e.MadeBy = known.MadeBy;
        }

        /// <summary>
        /// For a file whose sizes come after its data: finds that note ("data descriptor") by its mark and a packed size
        /// that fits, or just before the next file's header.
        /// </summary>
        private static bool FindDescriptor(FileStream input, Entry e)
        {
            var from = e.DataAt;
            while (true)
            {
                var at = Find(input, from, DescriptorSig);
                if (at < 0) break;
                var d = ReadAt(input, at, 24);
                if (d.Length >= 16 && U32(d, 8) == at - e.DataAt)
                {
                    e.Crc = U32(d, 4);
                    e.Packed = U32(d, 8);
                    e.Size = U32(d, 12);
                    return true;
                }
                if (d.Length >= 24 && (long)U64(d, 8) == at - e.DataAt)
                {
                    e.Crc = U32(d, 4);
                    e.Packed = (long)U64(d, 8);
                    e.Size = (long)U64(d, 16);
                    return true;
                }
                from = at + 4;
            }
            // Without its mark: the 12 bytes before the next header (or the list of files).
            var next = Find(input, e.DataAt, LocalSig);
            var list = Find(input, e.DataAt, CentralSig);
            var boundary = next < 0 ? list : list < 0 ? next : Math.Min(next, list);
            if (boundary >= e.DataAt + 12)
            {
                var d = ReadAt(input, boundary - 12, 12);
                if (U32(d, 4) == boundary - 12 - e.DataAt)
                {
                    e.Crc = U32(d, 0);
                    e.Packed = U32(d, 4);
                    e.Size = U32(d, 8);
                    return true;
                }
            }
            return false;
        }

        /// <summary>Unpacks a file and checks its checksum and size. Null when it's whole, otherwise why not.</summary>
        private static string Check(FileStream input, Entry e, ProgressReporter r)
        {
            try
            {
                var crc = 0xFFFFFFFFu;
                long size = 0;
                using (var part = new Part(input, e.DataAt, e.Packed))
                using (var data = e.Method == 8 ? (Stream)new DeflateStream(part, CompressionMode.Decompress, true) : part)
                {
                    var buffer = new byte[1 << 16];
                    int n;
                    while ((n = data.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        r.Token.ThrowIfCancellationRequested();
                        crc = Crc32.Update(crc, buffer, 0, n);
                        size += n;
                        if (size > e.Size) return Shown("its contents are damaged");
                    }
                }
                if (size != e.Size || (crc ^ 0xFFFFFFFFu) != e.Crc) return Shown("its contents are damaged");
                return null;
            }
            catch (InvalidDataException)
            {
                return Shown("its contents are damaged");
            }
            catch (IOException)
            {
                return Shown("its contents couldn't be read");
            }
        }

        // ------------------------------------------------------------------ writing

        /// <summary>Writes the files kept, their packed data copied as it is, then a new list of files.</summary>
        private static void Write(FileStream input, Stream output, List<Entry> entries, ProgressReporter r)
        {
            var w = new BinaryWriter(output);
            var buffer = new byte[1 << 16];
            foreach (var e in entries)
            {
                r.Token.ThrowIfCancellationRequested();
                e.NewOffset = output.Position;
                var big = e.Packed >= 0xFFFFFFFF || e.Size >= 0xFFFFFFFF;
                var later = e.HasDescriptor; // kept for files locked with a password: their check uses it
                var extra = big ? Concat(Zip64Extra(e.Size, e.Packed, null), e.Extra) : e.Extra;
                w.Write(LocalSig);
                w.Write((ushort)(big ? Math.Max(e.Version, (ushort)45) : e.Version));
                w.Write(e.Flags);
                w.Write(e.Method);
                w.Write(e.Time);
                w.Write(e.Date);
                w.Write(later ? 0u : e.Crc);
                w.Write(big ? 0xFFFFFFFFu : later ? 0u : (uint)e.Packed);
                w.Write(big ? 0xFFFFFFFFu : later ? 0u : (uint)e.Size);
                w.Write((ushort)e.NameBytes.Length);
                w.Write((ushort)extra.Length);
                w.Write(e.NameBytes);
                w.Write(extra);
                input.Position = e.DataAt;
                var left = e.Packed;
                while (left > 0)
                {
                    var n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                    if (n <= 0) throw new IOException(Lang.T("The damaged ZIP couldn't be read to the end of {0}.", e.Name));
                    w.Write(buffer, 0, n);
                    left -= n;
                }
                if (later)
                {
                    w.Write(DescriptorSig);
                    w.Write(e.Crc);
                    if (big) { w.Write((ulong)e.Packed); w.Write((ulong)e.Size); }
                    else { w.Write((uint)e.Packed); w.Write((uint)e.Size); }
                }
                r.Percent(90 + (int)(10L * output.Position / Math.Max(1, input.Length)));
            }

            var listAt = output.Position;
            foreach (var e in entries)
            {
                var bigSizes = e.Packed >= 0xFFFFFFFF || e.Size >= 0xFFFFFFFF;
                var bigOffset = e.NewOffset >= 0xFFFFFFFF;
                var extra = bigSizes || bigOffset
                    ? Concat(Zip64Extra(bigSizes ? e.Size : (long?)null, bigSizes ? e.Packed : (long?)null, bigOffset ? e.NewOffset : (long?)null), e.Extra)
                    : e.Extra;
                w.Write(CentralSig);
                w.Write(e.MadeBy);
                w.Write((ushort)(bigSizes || bigOffset ? Math.Max(e.Version, (ushort)45) : e.Version));
                w.Write(e.Flags);
                w.Write(e.Method);
                w.Write(e.Time);
                w.Write(e.Date);
                w.Write(e.Crc);
                w.Write(bigSizes ? 0xFFFFFFFFu : (uint)e.Packed);
                w.Write(bigSizes ? 0xFFFFFFFFu : (uint)e.Size);
                w.Write((ushort)e.NameBytes.Length);
                w.Write((ushort)extra.Length);
                w.Write((ushort)0); // no comment
                w.Write((ushort)0); // disk
                w.Write((ushort)0); // internal attributes
                w.Write(e.Attributes != 0 ? e.Attributes : e.IsFolder ? 0x10u : 0u);
                w.Write(bigOffset ? 0xFFFFFFFFu : (uint)e.NewOffset);
                w.Write(e.NameBytes);
                w.Write(extra);
            }
            var listSize = output.Position - listAt;
            var count = entries.Count;
            if (count >= 0xFFFF || listAt >= 0xFFFFFFFF || listSize >= 0xFFFFFFFF)
            {
                var zip64End = output.Position;
                w.Write(Zip64EndSig);
                w.Write(44UL);
                w.Write((ushort)45);
                w.Write((ushort)45);
                w.Write(0u);
                w.Write(0u);
                w.Write((ulong)count);
                w.Write((ulong)count);
                w.Write((ulong)listSize);
                w.Write((ulong)listAt);
                w.Write(Zip64LocatorSig);
                w.Write(0u);
                w.Write((ulong)zip64End);
                w.Write(1u);
            }
            w.Write(EndSig);
            w.Write((ushort)0);
            w.Write((ushort)0);
            w.Write((ushort)Math.Min(count, 0xFFFF));
            w.Write((ushort)Math.Min(count, 0xFFFF));
            w.Write(listSize >= 0xFFFFFFFF ? 0xFFFFFFFFu : (uint)listSize);
            w.Write(listAt >= 0xFFFFFFFF ? 0xFFFFFFFFu : (uint)listAt);
            w.Write((ushort)0);
            w.Flush();
        }

        /// <summary>The extra field for sizes and places too big for 4 bytes (in the order the ZIP format wants).</summary>
        private static byte[] Zip64Extra(long? size, long? packed, long? offset)
        {
            var values = new[] { size, packed, offset }.Where(v => v.HasValue).Select(v => v.Value).ToList();
            var b = new byte[4 + 8 * values.Count];
            BitConverter.GetBytes((ushort)1).CopyTo(b, 0);
            BitConverter.GetBytes((ushort)(8 * values.Count)).CopyTo(b, 2);
            for (var i = 0; i < values.Count; i++) BitConverter.GetBytes(values[i]).CopyTo(b, 4 + 8 * i);
            return b;
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>Marks a text people read (put into their language where it's shown).</summary>
        private static string Shown(string text) => text;

        /// <summary>Takes sizes (and the header's place) from a ZIP64 extra field, for those marked 0xFFFFFFFF.</summary>
        private static void ApplyZip64(byte[] extra, Entry e, bool central)
        {
            for (var p = 0; p + 4 <= extra.Length;)
            {
                var id = U16(extra, p);
                var length = U16(extra, p + 2);
                if (p + 4 + length > extra.Length) return;
                if (id == 1)
                {
                    var q = p + 4;
                    if (e.Size == 0xFFFFFFFF && q + 8 <= p + 4 + length) { e.Size = (long)U64(extra, q); q += 8; }
                    if (e.Packed == 0xFFFFFFFF && q + 8 <= p + 4 + length) { e.Packed = (long)U64(extra, q); q += 8; }
                    if (central && e.HeaderAt == 0xFFFFFFFF && q + 8 <= p + 4 + length) e.HeaderAt = (long)U64(extra, q);
                }
                p += 4 + length;
            }
        }

        /// <summary>The extra fields without the ZIP64 one (it's written again as needed).</summary>
        private static byte[] WithoutZip64(byte[] extra)
        {
            var kept = new List<byte>();
            for (var p = 0; p + 4 <= extra.Length;)
            {
                var length = U16(extra, p + 2);
                if (p + 4 + length > extra.Length) break;
                if (U16(extra, p) != 1) kept.AddRange(extra.Skip(p).Take(4 + length));
                p += 4 + length;
            }
            return kept.ToArray();
        }

        /// <summary>A name as written: UTF-8 when the ZIP says so, otherwise the old DOS letters.</summary>
        private static string NameOf(byte[] bytes, ushort flags)
        {
            if ((flags & 0x800) != 0) return Encoding.UTF8.GetString(bytes);
            try { return Encoding.GetEncoding(437).GetString(bytes); }
            catch (Exception ex) when (ex is NotSupportedException || ex is ArgumentException) { return Encoding.GetEncoding("ISO-8859-1").GetString(bytes); }
        }

        /// <summary>Finds a 4-byte mark from a place on, or -1.</summary>
        private static long Find(FileStream input, long from, uint signature)
        {
            var buffer = new byte[1 << 20];
            var pattern = BitConverter.GetBytes(signature);
            for (var start = from; start < input.Length - 3; start += buffer.Length - 3)
            {
                input.Position = start;
                var n = ReadFully(input, buffer, (int)Math.Min(buffer.Length, input.Length - start));
                for (var i = 0; i + 3 < n; i++)
                    if (buffer[i] == pattern[0] && buffer[i + 1] == pattern[1] && buffer[i + 2] == pattern[2] && buffer[i + 3] == pattern[3])
                        return start + i;
                if (n < buffer.Length) break;
            }
            return -1;
        }

        /// <summary>Reads up to count bytes at a place (fewer at the end of the file).</summary>
        private static byte[] ReadAt(FileStream input, long at, int count)
        {
            if (at < 0 || at >= input.Length || count <= 0) return new byte[0];
            count = (int)Math.Min(count, input.Length - at);
            var b = new byte[count];
            input.Position = at;
            var n = ReadFully(input, b, count);
            return n == count ? b : b.Take(n).ToArray();
        }

        /// <summary>Reads until count bytes or the end.</summary>
        private static int ReadFully(Stream s, byte[] b, int count)
        {
            var done = 0;
            while (done < count)
            {
                var n = s.Read(b, done, count - done);
                if (n <= 0) break;
                done += n;
            }
            return done;
        }

        private static ushort U16(byte[] b, int p) => BitConverter.ToUInt16(b, p);
        private static uint U32(byte[] b, int p) => BitConverter.ToUInt32(b, p);
        private static ulong U64(byte[] b, int p) => BitConverter.ToUInt64(b, p);
        private static byte[] Concat(byte[] a, byte[] b) => a.Concat(b).ToArray();

        /// <summary>A part of the damaged file read as a stream of its own.</summary>
        private sealed class Part : Stream
        {
            private readonly Stream _inner;
            private readonly long _start, _length;
            private long _position;

            public Part(Stream inner, long start, long length)
            {
                _inner = inner;
                _start = start;
                _length = length;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                var n = (int)Math.Min(count, _length - _position);
                if (n <= 0) return 0;
                _inner.Position = _start + _position;
                n = _inner.Read(buffer, offset, n);
                _position += n;
                return n;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _length;
            public override long Position { get => _position; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }

    /// <summary>The checksum ZIP files use for each file's contents (CRC-32).</summary>
    public static class Crc32
    {
        private static readonly uint[] Table = Enumerable.Range(0, 256).Select(i =>
        {
            var c = (uint)i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            return c;
        }).ToArray();

        /// <summary>Adds bytes to a running checksum (start with 0xFFFFFFFF; the result is the value xor 0xFFFFFFFF).</summary>
        public static uint Update(uint crc, byte[] b, int offset, int count)
        {
            for (var i = offset; i < offset + count; i++) crc = Table[(crc ^ b[i]) & 0xFF] ^ (crc >> 8);
            return crc;
        }
    }
}
