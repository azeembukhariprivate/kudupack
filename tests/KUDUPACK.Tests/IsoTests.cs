// Tests of making ISO disc images (1.9): disc names made to fit, when only UDF will do, and on Windows real images made
// with Windows' disc image maker, opened again by KUDUPACK and from the command line.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Kudupack.Core;

namespace Kudupack.Tests
{
    public static partial class Program
    {
        /// <summary>Disc names keep only what discs allow, at most 15 characters.</summary>
        private static void TestDiscNames()
        {
            Equal("Holiday_photos", IsoMaker.DiscName("Holiday photos"), "spaces become _");
            Equal("Holiday_photos", IsoMaker.DiscName("Holiday photos 2026"), "cut to 15 and the _ at the end dropped");
            Equal("a_b.c", IsoMaker.DiscName("  a -- b.c "), "a run of others is one _");
            Equal("DISC", IsoMaker.DiscName("മലയാളം"), "nothing left");
            Equal("DISC", IsoMaker.DiscName(null), "no name");
            Equal("Backup_2026", IsoMaker.DiscName("Backup_2026"), "already fine");
            Equal(15, IsoMaker.DiscName(new string('x', 40)).Length, "15 at most");

            long Size(string path) => path == "big" ? IsoMaker.OlderLimit + 1 : 10;
            Check(!IsoMaker.NeedsUdfOnly(new Dictionary<string, string> { ["a\\b\\c.txt"] = "small", ["empty"] = null }, Size), "ordinary files");
            Check(IsoMaker.NeedsUdfOnly(new Dictionary<string, string> { ["film.mkv"] = "big" }, Size), "a file over 4 GB");
            Check(!IsoMaker.NeedsUdfOnly(new Dictionary<string, string> { ["1\\2\\3\\4\\5\\6\\7\\x.txt"] = "small" }, Size), "7 folders deep");
            Check(IsoMaker.NeedsUdfOnly(new Dictionary<string, string> { ["1\\2\\3\\4\\5\\6\\7\\8\\x.txt"] = "small" }, Size), "8 folders deep");
            Check(IsoMaker.NeedsUdfOnly(new Dictionary<string, string> { [new string('n', 65) + ".txt"] = "small" }, Size), "a very long name");
            Equal<CreateFormat?>(CreateFormat.Iso, Commands.FormatOf("C:\\x\\Backup.ISO"), "the .iso ending");

            // Disc images are recognised by their own marks: UDF first when there's one, else ISO 9660.
            byte[] Disc(params (int Sector, string Mark)[] marks)
            {
                var head = new byte[32 * 2048];
                foreach (var (sector, mark) in marks) Encoding.ASCII.GetBytes(mark).CopyTo(head, sector * 2048 + 1);
                return head;
            }
            Equal<SevenZip.InArchiveFormat?>(SevenZip.InArchiveFormat.Iso, MoreFormats.Detect(Disc((16, "CD001"), (17, "CD001")), ".iso"), "ISO 9660 and Joliet");
            Equal<SevenZip.InArchiveFormat?>(SevenZip.InArchiveFormat.Udf, MoreFormats.Detect(Disc((16, "CD001"), (19, "BEA01"), (20, "NSR02"), (21, "TEA01")), ".iso"), "all three: UDF");
            Equal<SevenZip.InArchiveFormat?>(SevenZip.InArchiveFormat.Udf, MoreFormats.Detect(Disc((16, "BEA01"), (17, "NSR03"), (18, "TEA01")), ".iso"), "UDF only");
            Equal<SevenZip.InArchiveFormat?>(null, MoreFormats.Detect(Disc((16, "CD001")), ".zip"), "only trusted with a disc's ending");
            Equal(".iso", ArchiveCreator.Extension(CreateFormat.Iso), "its ending");
            Check(!ArchiveCreator.SupportsLevel(CreateFormat.Iso) && !ArchiveCreator.SupportsPassword(CreateFormat.Iso) &&
                  !ArchiveCreator.SupportsVolumes(CreateFormat.Iso), "no level, password or parts");
        }

        /// <summary>On Windows: ISO images made in all three file systems and in UDF only, then opened and taken out again.</summary>
        private static void TestWindowsIsoIsMadeAndOpens()
        {
            var dir = Folder("iso");
            var src = Path.Combine(dir, "Holiday photos");
            var files = new Dictionary<string, byte[]>
            {
                ["notes.txt"] = Encoding.UTF8.GetBytes("notes"),
                ["2026\\beach.jpg"] = Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7)).ToArray(),
                ["മലയാളം കുറിപ്പ്.txt"] = Encoding.UTF8.GetBytes("Malayalam name"),
                ["a rather long file name that is still fine on every disc.txt"] = Encoding.UTF8.GetBytes("long"),
                ["empty.txt"] = new byte[0]
            };
            foreach (var f in files)
            {
                var path = Path.Combine(src, f.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, f.Value);
            }
            Directory.CreateDirectory(Path.Combine(src, "nothing in here"));

            // All three file systems, with the disc name given.
            var iso = Path.Combine(dir, "holiday.iso");
            var options = new CreateOptions { OutputPath = iso, Format = CreateFormat.Iso, DiscName = "Holiday photos" };
            options.Inputs.Add(src);
            ArchiveCreator.Create(options, ProgressReporter.None);
            Check(!options.UdfOnly, "ordinary files go on all three file systems");
            Equal("Holiday_photos", JolietName(iso), "the disc name as Windows shows it");
            SameFiles(iso, files, dir, "three file systems");
            Check(Directory.GetFiles(dir, "*.unfinished").Length == 0, "nothing half-made left");

            // UDF only, asked for (as when a file is 4 GB or more), opens the same way.
            var udf = Path.Combine(dir, "udf.iso");
            var map = ArchiveCreator.BuildEntryMap(new[] { src });
            Check(IsoMaker.Make(map, udf, "Only UDF", ProgressReporter.None, udfOnly: true), "made with UDF only");
            Check(JolietName(udf) == null, "no Joliet part in a UDF-only image");
            SameFiles(udf, files, dir, "UDF only");

            // Folders deeper than older discs allow: UDF only by itself.
            var deep = Path.Combine(dir, "deep");
            var deepFile = Path.Combine(deep, "1", "2", "3", "4", "5", "6", "7", "8", "9", "bottom.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(deepFile));
            File.WriteAllText(deepFile, "deep down");
            var deepIso = Path.Combine(dir, "deep.iso");
            var deepOptions = new CreateOptions { OutputPath = deepIso, Format = CreateFormat.Iso };
            deepOptions.Inputs.Add(deep);
            ArchiveCreator.Create(deepOptions, ProgressReporter.None);
            Check(deepOptions.UdfOnly, "too deep for older discs: UDF only");
            using (var s = ArchiveSession.Open(deepIso, ProgressReporter.None))
                Check(s.AllFiles.Any(f => f.FullPath.Replace('/', '\\') == "deep\\1\\2\\3\\4\\5\\6\\7\\8\\9\\bottom.txt"), "the deepest file is there");

            // From the command line.
            var cli = Path.Combine(dir, "cli.iso");
            var (code, output) = Command("--create", cli, src, "--disc-name", "Family");
            Equal(0, code, "made from the command line: " + output);
            Check(output.Contains("Disc name: Family"), "says the disc name: " + output);
            Equal("Family", JolietName(cli), "the disc name given");
            Equal(3, Command("--create", cli, src).Code, "an image already there is never replaced");
            (code, output) = Command("--list", cli);
            Equal(0, code, "listed");
            Check(output.Contains("notes.txt") && output.Contains("beach.jpg"), "its files: " + output);
            Equal(0, Command("--test", cli).Code, "it's whole");
            Equal(3, Command("--create", Path.Combine(src, "inside.iso"), src).Code, "never inside what's being packed");
            Equal(2, Command("--create", Path.Combine(dir, "x.zip"), src, "--disc-name", "X").Code, "--disc-name is for .iso only");
        }

        /// <summary>Opens the image and checks every file comes out the same.</summary>
        private static void SameFiles(string iso, Dictionary<string, byte[]> files, string dir, string what)
        {
            var dest = Path.Combine(dir, "out-" + Path.GetFileNameWithoutExtension(iso));
            using (var session = ArchiveSession.Open(iso, ProgressReporter.None))
            {
                Equal(files.Count, session.AllFiles.Count, what + ": files listed (" + string.Join(", ", session.AllFiles.Select(f => f.FullPath)) + ")");
                var report = session.ExtractAll(dest, Answer(OverwriteChoice.Replace));
                Equal(0, report.Unsafe.Count, what + ": nothing refused");
            }
            foreach (var f in files)
            {
                var path = Path.Combine(dest, "Holiday photos", f.Key);
                Check(File.Exists(path), what + ": " + f.Key + " came out");
                Check(File.ReadAllBytes(path).SequenceEqual(f.Value), what + ": " + f.Key + " is the same");
            }
            Check(Directory.Exists(Path.Combine(dest, "Holiday photos", "nothing in here")), what + ": the empty folder");
        }

        /// <summary>The disc name in an image's Joliet part (what Windows shows), or null when it has none.</summary>
        private static string JolietName(string iso)
        {
            using (var f = File.OpenRead(iso))
            {
                var sector = new byte[2048];
                for (var n = 16; n < 32; n++)
                {
                    f.Position = n * 2048L;
                    if (f.Read(sector, 0, sector.Length) < sector.Length) return null;
                    if (sector[0] == 255 || Encoding.ASCII.GetString(sector, 1, 5) != "CD001") return null;
                    if (sector[0] == 2 && sector[88] == 0x25 && sector[89] == 0x2F)
                        return Encoding.BigEndianUnicode.GetString(sector, 40, 32).TrimEnd(' ', '\0');
                }
            }
            return null;
        }
    }
}
