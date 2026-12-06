// Tests of repairing damaged ZIP files: real ZIPs are made, damaged in the ways downloads and disks damage them, repaired,
// and the repaired copy is read back with .NET's own ZIP reader.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Kudupack.Core;

namespace Kudupack.Tests
{
    public static partial class Program
    {
        /// <summary>Text that packs well but differs from file to file.</summary>
        private static string Words(string seed, int lines)
        {
            var sb = new StringBuilder();
            var rnd = new Random(seed.GetHashCode() & 0x7FFF);
            for (var i = 0; i < lines; i++) sb.AppendLine(seed + " line " + i + " " + rnd.Next());
            return sb.ToString();
        }

        /// <summary>A ZIP with three files (a, b in a folder, c), packed or stored.</summary>
        private static (string Path, Dictionary<string, string> Texts) ThreeFiles(string dir, bool stored = false, Stream through = null)
        {
            var texts = new Dictionary<string, string> { ["a.txt"] = Words("alpha", 400), ["docs/b.txt"] = Words("bravo", 400), ["c.txt"] = Words("charlie", 400) };
            var path = Path.Combine(dir, "three.zip");
            using (var file = File.Create(path))
            {
                var target = through == null ? (Stream)file : new OneWay(file);
                using (var zip = new ZipArchive(target, ZipArchiveMode.Create, true))
                {
                    zip.CreateEntry("docs/");
                    foreach (var t in texts)
                        using (var w = new StreamWriter(zip.CreateEntry(t.Key, stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open(), new UTF8Encoding(false)))
                            w.Write(t.Value);
                }
            }
            return (path, texts);
        }

        /// <summary>Where a file's packed data starts in a ZIP, and how long it is (from its own header).</summary>
        private static (int At, int Length) DataOf(byte[] zip, string name)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            for (var i = 0; i + 30 < zip.Length; i++)
            {
                if (BitConverter.ToUInt32(zip, i) != 0x04034b50) continue;
                var n = BitConverter.ToUInt16(zip, i + 26);
                if (n != nameBytes.Length || !zip.Skip(i + 30).Take(n).SequenceEqual(nameBytes)) continue;
                return (i + 30 + n + BitConverter.ToUInt16(zip, i + 28), (int)BitConverter.ToUInt32(zip, i + 18));
            }
            throw new Exception(name + " not found in the ZIP");
        }

        /// <summary>Where the ZIP's list of files starts.</summary>
        private static int ListOf(byte[] zip)
        {
            for (var i = zip.Length - 22; i >= 0; i--)
                if (BitConverter.ToUInt32(zip, i) == 0x06054b50) return (int)BitConverter.ToUInt32(zip, i + 16);
            throw new Exception("no end record");
        }

        /// <summary>The files in a ZIP and their text, read by .NET's own reader.</summary>
        private static Dictionary<string, string> ReadBack(string path)
        {
            var result = new Dictionary<string, string>();
            using (var zip = ZipFile.OpenRead(path))
                foreach (var e in zip.Entries)
                    using (var r = new StreamReader(e.Open())) result[e.FullName] = r.ReadToEnd();
            return result;
        }

        private static void TestRepairSavesTheWholeFilesAroundADamagedOne()
        {
            var (path, texts) = ThreeFiles(Folder("repair-middle"));
            var bytes = File.ReadAllBytes(path);
            var (at, length) = DataOf(bytes, "docs/b.txt");
            for (var i = at + length / 2; i < at + length / 2 + 40; i++) bytes[i] ^= 0x5A;
            File.WriteAllBytes(path, bytes);

            var output = ZipRepair.OutputPath(path);
            Equal(Path.Combine(Path.GetDirectoryName(path), "three (repaired).zip"), output, "the repaired copy's name");
            var report = ZipRepair.Repair(path, output);
            Check(report.HadList, "the list of files was there");
            Check(report.Saved.OrderBy(n => n).SequenceEqual(new[] { "a.txt", "c.txt" }), "a and c saved: " + string.Join(", ", report.Saved));
            Equal(1, report.Lost.Count, "one lost");
            Check(report.Lost[0].Name == "docs/b.txt", "b is the one lost: " + report.Lost[0] + " (" + report.Lost[0].Why + ")");
            Equal(1, report.Folders, "the folder kept");
            var back = ReadBack(output);
            Equal(texts["a.txt"], back["a.txt"], "a's text");
            Equal(texts["c.txt"], back["c.txt"], "c's text");
            Check(back.ContainsKey("docs/") && !back.ContainsKey("docs/b.txt"), "the folder, without b");
            Check(File.ReadAllBytes(path).SequenceEqual(bytes), "the damaged file is left as it was");
            Check(!File.Exists(output + ".unfinished"), "no unfinished file left");
            File.WriteAllText(output, "taken");
            Equal(Path.Combine(Path.GetDirectoryName(path), "three (repaired 2).zip"), ZipRepair.OutputPath(path), "a second repair's name");
        }

        private static void TestRepairFindsADamagedStoredFileByItsChecksum()
        {
            var (path, texts) = ThreeFiles(Folder("repair-stored"), stored: true);
            var bytes = File.ReadAllBytes(path);
            var (at, _) = DataOf(bytes, "a.txt");
            bytes[at + 10] ^= 1;
            File.WriteAllBytes(path, bytes);
            var report = ZipRepair.Repair(path, ZipRepair.OutputPath(path));
            Check(report.Lost.Count == 1 && report.Lost[0].Name == "a.txt", "a lost: " + string.Join(" | ", report.Lost));
            Equal(texts["c.txt"], ReadBack(report.Output)["c.txt"], "c's text");
        }

        private static void TestRepairADownloadCutShort()
        {
            var (path, texts) = ThreeFiles(Folder("repair-cut"));
            var bytes = File.ReadAllBytes(path);
            var (at, length) = DataOf(bytes, "c.txt");
            File.WriteAllBytes(path, bytes.Take(at + length / 2).ToArray());
            var report = ZipRepair.Repair(path, ZipRepair.OutputPath(path));
            Check(!report.HadList, "no list of files");
            Check(report.Saved.OrderBy(n => n).SequenceEqual(new[] { "a.txt", "docs/b.txt" }), "a and b saved: " + string.Join(", ", report.Saved));
            Check(report.Lost.Count == 1 && report.Lost[0].ToString() == "c.txt: the ZIP ends before it does", "c lost: " + string.Join(" | ", report.Lost));
            var back = ReadBack(report.Output);
            Equal(texts["docs/b.txt"], back["docs/b.txt"], "b's text");
            Equal(3, back.Count, "a, b and the folder");
        }

        private static void TestRepairAZipWhoseListIsWipedOut()
        {
            var (path, texts) = ThreeFiles(Folder("repair-list"));
            var bytes = File.ReadAllBytes(path);
            for (var i = ListOf(bytes); i < bytes.Length; i++) bytes[i] = 0;
            File.WriteAllBytes(path, bytes);
            var report = ZipRepair.Repair(path, ZipRepair.OutputPath(path));
            Check(!report.HadList, "no list of files");
            Equal(3, report.Saved.Count, "all three saved");
            Equal(0, report.Lost.Count, "nothing lost");
            var back = ReadBack(report.Output);
            foreach (var t in texts) Equal(t.Value, back[t.Key], t.Key);
        }

        private static void TestRepairFilesWhoseSizesComeAfterThem()
        {
            // Written to something that can't go back: each file's sizes come after its data, as many programs write them.
            var (path, texts) = ThreeFiles(Folder("repair-later"), through: Stream.Null);
            var bytes = File.ReadAllBytes(path);
            var (aAt, _) = DataOf(bytes, "a.txt");
            Check(BitConverter.ToUInt32(bytes, aAt - 35) == 0x04034b50 && (BitConverter.ToUInt16(bytes, aAt - 35 + 6) & 8) != 0, "sizes after the data");
            File.WriteAllBytes(path, bytes.Take(ListOf(bytes) - 5).ToArray());
            var report = ZipRepair.Repair(path, ZipRepair.OutputPath(path));
            Check(report.Saved.OrderBy(n => n).SequenceEqual(new[] { "a.txt", "docs/b.txt" }), "a and b saved: " + string.Join(", ", report.Saved) + " / " + string.Join(" | ", report.Lost));
            Check(report.Lost.Count == 1 && report.Lost[0].Name == "c.txt", "c, cut short, lost: " + string.Join(" | ", report.Lost));
            var back = ReadBack(report.Output);
            Equal(texts["a.txt"], back["a.txt"], "a's text");
            Equal(texts["docs/b.txt"], back["docs/b.txt"], "b's text");
        }

        private static void TestRepairAZipWithAProgramBeforeIt()
        {
            var (path, texts) = ThreeFiles(Folder("repair-sfx"));
            var bytes = File.ReadAllBytes(path);
            var (at, length) = DataOf(bytes, "a.txt");
            bytes[at + length / 2] ^= 0xFF;
            File.WriteAllBytes(path, Enumerable.Repeat((byte)0x90, 1000).Concat(bytes).ToArray());
            var report = ZipRepair.Repair(path, ZipRepair.OutputPath(path));
            Check(report.HadList, "its list was found");
            Check(report.Saved.OrderBy(n => n).SequenceEqual(new[] { "c.txt", "docs/b.txt" }), "b and c saved: " + string.Join(", ", report.Saved));
            Equal(texts["c.txt"], ReadBack(report.Output)["c.txt"], "c's text");
        }

        private static void TestRepairKeepsAZipInsideAZipAsOneFile()
        {
            var dir = Folder("repair-inner");
            var inner = MakeZip(Path.Combine(dir, "inner.zip"), ("x.txt", "x"), ("y.txt", "y"));
            var outer = Path.Combine(dir, "outer.zip");
            using (var zip = ZipFile.Open(outer, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(inner, "inner.zip", CompressionLevel.NoCompression);
                using (var w = new StreamWriter(zip.CreateEntry("note.txt").Open())) w.Write(Words("note", 50));
            }
            var bytes = File.ReadAllBytes(outer);
            var (at, length) = DataOf(bytes, "note.txt");
            bytes[at + length / 2] ^= 0xFF;
            File.WriteAllBytes(outer, bytes);
            var report = ZipRepair.Repair(outer, ZipRepair.OutputPath(outer));
            Check(report.Saved.SequenceEqual(new[] { "inner.zip" }), "only the inner ZIP, as one file: " + string.Join(", ", report.Saved));
            using (var zip = ZipFile.OpenRead(report.Output))
            using (var copy = new ZipArchive(zip.GetEntry("inner.zip").Open()))
                Equal(2, copy.Entries.Count, "the inner ZIP is whole");
        }

        private static void TestRepairNamesAFileWhoseStartIsDamaged()
        {
            var (path, _) = ThreeFiles(Folder("repair-start"));
            var bytes = File.ReadAllBytes(path);
            var (at, _) = DataOf(bytes, "c.txt");
            for (var i = at - 35; i < at - 25; i++) bytes[i] = 0;
            File.WriteAllBytes(path, bytes);
            var report = ZipRepair.Repair(path, ZipRepair.OutputPath(path));
            Equal(2, report.Saved.Count, "a and b saved");
            Check(report.Lost.Count == 1 && report.Lost[0].ToString() == "c.txt: its start is damaged", "c named: " + string.Join(" | ", report.Lost));
        }

        private static void TestRepairALaterCopyOfAFileWins()
        {
            var dir = Folder("repair-twice");
            var path = Path.Combine(dir, "twice.zip");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (var text in new[] { "first", "second" })
                    using (var w = new StreamWriter(zip.CreateEntry("same.txt").Open())) w.Write(text);
            }
            var report = ZipRepair.Repair(path, ZipRepair.OutputPath(path));
            Check(report.Saved.SequenceEqual(new[] { "same.txt" }), "one file");
            Equal("second", ReadBack(report.Output)["same.txt"], "the later copy");
        }

        private static void TestRepairSaysWhenNothingCanBeSaved()
        {
            var dir = Folder("repair-nothing");
            var path = Path.Combine(dir, "junk.zip");
            File.WriteAllBytes(path, Encoding.ASCII.GetBytes("this was never a ZIP file, only words"));
            var output = ZipRepair.OutputPath(path);
            try
            {
                ZipRepair.Repair(path, output);
                throw new Exception("should have said nothing could be saved");
            }
            catch (InvalidDataException) { }
            Check(!File.Exists(output) && !File.Exists(output + ".unfinished"), "nothing written");
            Check(ZipRepair.LooksLikeZip(path), "a .zip looks like a ZIP");
        }

        /// <summary>On Windows: 7-Zip finds the repaired copy whole.</summary>
        private static void TestWindowsRepairedZipPassesTheTest()
        {
            var (path, _) = ThreeFiles(Folder("repair-7z"));
            var bytes = File.ReadAllBytes(path);
            var (at, length) = DataOf(bytes, "docs/b.txt");
            bytes[at + length / 2] ^= 0xFF;
            File.WriteAllBytes(path, bytes.Take(bytes.Length - 30).ToArray());
            var report = ZipRepair.Repair(path, ZipRepair.OutputPath(path));
            using (var session = ArchiveSession.Open(report.Output, ProgressReporter.None))
                Check(session.Test(ProgressReporter.None), "7-Zip finds no errors in the repaired copy");
        }

        /// <summary>A stream that can only be written forward (so ZIP writers put each file's sizes after it).</summary>
        private sealed class OneWay : Stream
        {
            private readonly Stream _inner;
            public OneWay(Stream inner) { _inner = inner; }
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => _inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        }
    }
}
