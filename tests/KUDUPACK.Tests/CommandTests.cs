// Tests of the commands for scripts: the command line is checked before anything is done (anywhere), and on Windows real
// archives are made, listed, tested, extracted, looked through and repaired from the command line.
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Kudupack.Core;

namespace Kudupack.Tests
{
    public static partial class Program
    {
        /// <summary>Runs a command, keeping what it writes.</summary>
        private static (int Code, string Output) Command(params string[] args)
        {
            var output = new StringWriter();
            ScriptOutput.Capture = output;
            try
            {
                return (Commands.Run(args), output.ToString());
            }
            finally
            {
                ScriptOutput.Capture = null;
            }
        }

        /// <summary>The command line: what counts as a command, and mistakes refused (exit 2) before anything is done.</summary>
        private static void TestCommandLine()
        {
            Check(Commands.IsScript(new[] { "--list", "a.zip" }) && Commands.IsScript(new[] { "--HELP" }), "commands are noticed");
            Check(!Commands.IsScript(new[] { "a.zip" }) && !Commands.IsScript(new[] { "--extract-here", "a.zip" }) &&
                !Commands.IsScript(new[] { "--add", "x" }) && !Commands.IsScript(new string[0]), "Explorer's jobs and archives still open the window");

            var (code, output) = Command("--help");
            Equal(0, code, "help");
            Check(output.StartsWith("KUDUPACK ") && output.Contains("--extract") && output.Contains("Exit codes"), "help text");

            Equal(2, Command("--list").Code, "no archive");
            Equal(2, Command("--list", "a.zip", "b.zip").Code, "two archives to list");
            Equal(2, Command("--extract").Code, "nothing to extract");
            Equal(2, Command("--extract", "a.zip", "--existing", "sometimes").Code, "a wrong answer for files already there");
            Equal(2, Command("--create", "new.rar", "x").Code, "a kind KUDUPACK can't make");
            Equal(2, Command("--create", "new.zip").Code, "nothing to pack");
            Equal(2, Command("--create", "new.zip", "x", "--level", "9").Code, "a level out of range");
            Equal(2, Command("--find", "x").Code, "no folder to look in");
            Equal(2, Command("--test", "a.zip", "--quick").Code, "a name it doesn't know");
            Equal(3, Command("--list", Path.Combine(_root, "not-there.zip")).Code, "a missing archive");

            // Locked files (1.8) are left to the window: no passwords or keys on a command line.
            var lockedFile = Path.Combine(Folder("cmd-locked"), "photos.zip.gpg");
            File.WriteAllText(lockedFile, "-----BEGIN PGP MESSAGE-----");
            var refused = Command("--list", lockedFile);
            Equal(3, refused.Code, "a locked file isn't listed");
            Check(refused.Output.Contains("Open it in KUDUPACK's window"), "it says where to open it: " + refused.Output);
            Equal(3, Command("--extract", Path.ChangeExtension(lockedFile, ".age")).Code, "nor an age file extracted (missing)");
            File.WriteAllText(Path.ChangeExtension(lockedFile, ".age"), "age-encryption.org/v1");
            Equal(3, Command("--extract", Path.ChangeExtension(lockedFile, ".age")).Code, "nor an age file extracted");
            Equal(2, Command("--create", Path.Combine(_root, "new.zip.gpg"), lockedFile).Code, "nor made");
            Equal(2, Command("--create", Path.Combine(_root, "new.7z.age"), lockedFile).Code, "with age either");

            Equal(CreateFormat.TarGz, Commands.FormatOf("a.TAR.GZ"), ".tar.gz");
            Equal(CreateFormat.TarGz, Commands.FormatOf("a.tgz"), ".tgz");
            Equal(CreateFormat.TarXz, Commands.FormatOf("a.tar.xz"), ".tar.xz");
            Equal(CreateFormat.Tar, Commands.FormatOf("a.tar"), ".tar");
            Equal(CreateFormat.SevenZip, Commands.FormatOf("a.7z"), ".7z");
            Equal(CreateFormat.Zip, Commands.FormatOf("a.zip"), ".zip");
            Check(Commands.FormatOf("a.rar") == null && Commands.FormatOf("a") == null, "no kind");
            Equal("\"a,b\"", Commands.Csv("a,b"), "CSV comma");
            Equal("'=SUM(A1)", Commands.Csv("=SUM(A1)"), "CSV formula");
        }

        /// <summary>Repairing from the command line (KUDUPACK's own code, so anywhere).</summary>
        private static void TestRepairCommand()
        {
            var dir = Folder("repair-cmd");
            var (zip, _) = ThreeFiles(dir);
            var bytes = File.ReadAllBytes(zip);
            File.WriteAllBytes(zip, bytes.Take(ListOf(bytes)).ToArray()); // its list of files cut off
            var (code, output) = Command("--repair", zip);
            Equal(0, code, "every file saved");
            var repaired = Path.Combine(dir, "three (repaired).zip");
            Check(output.Contains("Saved 3 files") && File.Exists(repaired), "repaired copy: " + output);
            using (var z = ZipFile.OpenRead(repaired))
                Equal(3, z.Entries.Count(e => !e.FullName.EndsWith("/")), "files in the repaired copy");
            Equal(3, Command("--repair", zip, "--to", repaired).Code, "never replaces a file");
            Equal(3, Command("--repair", zip, "--to", zip).Code, "never writes to the damaged ZIP");
        }

        /// <summary>On Windows: real archives made, listed, tested, extracted and looked through from the command line.</summary>
        private static void TestWindowsCommands()
        {
            var dir = Folder("commands");
            var src = Path.Combine(dir, "photos");
            Directory.CreateDirectory(Path.Combine(src, "2026"));
            File.WriteAllText(Path.Combine(src, "notes.txt"), "notes");
            File.WriteAllText(Path.Combine(src, "2026", "beach.jpg"), "not really a photo");

            foreach (var ending in new[] { ".zip", ".7z", ".tar.gz" })
            {
                var archive = Path.Combine(dir, "photos" + ending);
                var (code, output) = Command("--create", archive, src);
                Equal(0, code, "made " + ending + ": " + output);
                Equal(3, Command("--create", archive, src).Code, "an archive already there is never replaced");

                (code, output) = Command("--list", archive);
                Equal(0, code, "listed " + ending);
                Check(output.Contains("photos\\notes.txt") && output.Contains("photos\\2026\\beach.jpg") && output.Contains("2 files"), "the list: " + output);
                Equal(0, Command("--test", archive).Code, ending + " is whole");
            }

            var zip = Path.Combine(dir, "photos.zip");
            var csv = Command("--list", zip, "--csv").Output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            Check(csv[0] == "Path,Size,Modified" && csv.Count == 3, "CSV list");

            // Extracting: into its own folder beside it, then into a chosen one twice.
            var (c, o) = Command("--extract", zip);
            Equal(0, c, "extracted beside it: " + o);
            Check(Directory.GetDirectories(dir).Any(d => d != src && Path.GetFileName(d).StartsWith("photos") && File.Exists(Path.Combine(d, "photos", "notes.txt"))),
                "its own folder named after it, the photos folder already there left alone: " + o);
            var to = Path.Combine(dir, "out");
            Equal(0, Command("--extract", zip, "--to", to).Code, "extracted");
            File.WriteAllText(Path.Combine(to, "photos", "notes.txt"), "changed");
            Equal(0, Command("--extract", zip, "--to", to).Code, "again: both kept");
            Equal("changed", File.ReadAllText(Path.Combine(to, "photos", "notes.txt")), "the file already there is kept");
            Check(Directory.GetFiles(Path.Combine(to, "photos"), "notes*.txt").Length == 2, "and the new one beside it");
            Equal(1, Command("--extract", zip, "--to", to, "--existing", "skip").Code, "files left out");
            Equal("changed", File.ReadAllText(Path.Combine(to, "photos", "notes.txt")), "left as it was");
            Equal(0, Command("--extract", zip, "--to", to, "--existing", "replace").Code, "replaced");
            Equal("notes", File.ReadAllText(Path.Combine(to, "photos", "notes.txt")), "replaced when asked");

            // A harmful name is never written, and says so.
            var evil = MakeZip(Path.Combine(dir, "evil.zip"), ("good.txt", "good"), ("../evil.txt", "evil"));
            (c, o) = Command("--extract", evil, "--to", Path.Combine(dir, "evil-out"));
            Equal(1, c, "a name left out");
            Check(!File.Exists(Path.Combine(dir, "evil.txt")) && File.Exists(Path.Combine(dir, "evil-out", "good.txt")), "nothing outside the folder");

            // A damaged archive is found by --test, and named by --find.
            var brokenDir = Folder("commands-broken");
            var (broken, _) = ThreeFiles(brokenDir);
            var bytes = File.ReadAllBytes(broken);
            var (at, length) = DataOf(bytes, "a.txt");
            for (var i = at + length / 3; i < at + length / 2; i++) bytes[i] ^= 0x5A;
            File.WriteAllBytes(broken, bytes);
            Equal(1, Command("--test", zip, broken).Code, "one damaged");

            (c, o) = Command("--find", "beach", "--in", dir);
            Check(o.Contains("photos.zip") && o.Contains("photos.7z") && o.Contains("beach.jpg"), "found: " + o);
            Equal(1, Command("--find", "*.mp4", "--in", dir).Code, "nothing found");
        }
    }
}
