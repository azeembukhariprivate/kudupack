// Tests of opening an archive kept inside another one in one step.
using System.IO;
using System.IO.Compression;
using System.Linq;
using Kudupack.Core;

namespace Kudupack.Tests
{
    public static partial class Program
    {
        private static void TestArchiveNamesAreKnownWithoutTheFile()
        {
            Check(ArchiveEngine.LooksLikeArchiveName("photos/inner.zip"), "a ZIP");
            Check(ArchiveEngine.LooksLikeArchiveName("BACKUP.TAR.GZ"), "a .tar.gz, in capitals");
            Check(ArchiveEngine.LooksLikeArchiveName("film.part1.rar"), "the first part of a split RAR");
            Check(!ArchiveEngine.LooksLikeArchiveName("notes.txt"), "not a text file");
            Check(!ArchiveEngine.LooksLikeArchive("missing.zip"), "a file that isn't there isn't opened");
        }

        /// <summary>On Windows: a ZIP inside a ZIP opens in one step, and its temporary copy goes when it's closed.</summary>
        private static void TestWindowsArchiveInsideAnArchiveOpensInOneStep()
        {
            var dir = Folder("inside");
            var innermost = MakeZip(Path.Combine(dir, "inner.zip"), ("deep/a.txt", "found me"), ("b.txt", "b"));
            var outer = Path.Combine(dir, "outer.zip");
            using (var zip = ZipFile.Open(outer, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(innermost, "stuff/inner.zip");
                zip.CreateEntry("readme.txt");
            }
            File.Delete(innermost);

            using (var first = ArchiveSession.Open(outer, ProgressReporter.None))
            {
                var node = first.AllFiles.Single(f => f.Name == "inner.zip");
                ArchiveSession second;
                using (second = first.OpenInside(node, ProgressReporter.None))
                {
                    Equal("outer.zip › inner.zip", second.ShownName, "its name shows where it is");
                    Check(!second.CanModify, "an archive inside another can't be changed");
                    Check(second.AllFiles.Any(f => f.Name == "a.txt") && second.AllFiles.Count == 2, "its own files are listed");
                    var temp = Path.GetDirectoryName(second.SourcePath);
                    var into = Folder("inside-out");
                    second.ExtractAll(into, ProgressReporter.None);
                    Equal("found me", File.ReadAllText(Path.Combine(into, "deep", "a.txt")), "extracted from the inner archive");
                    second.Dispose();
                    Check(!Directory.Exists(temp), "the temporary copy is removed when it's closed");
                }
                Check(first.AllFiles.Count == 2, "the outer archive is still open");
            }
        }
    }
}
