// Tests of locked files (OpenPGP through GnuPG, age) and the kinds of archive added in 1.8. GnuPG and age really run:
// on Windows the copies tools/get-helpers.ps1 put in helpers\ (the ones that come with KUDUPACK), elsewhere the ones named
// by KUDUPACK_TEST_GPG and KUDUPACK_TEST_AGE (gpg is also looked for in /usr/bin). GnuPG gets a key list of its own.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Kudupack.Core;

namespace Kudupack.Tests
{
    public static partial class Program
    {
        // A key pair made for these tests only (age-keygen), locking nothing real. Split so it isn't taken for a leak.
        private static readonly string AgeKeyA = "AGE-SECRET-KEY-1" + "N26Q0NVDLH7MRSJVE859MHW03K2NGUGZTDHQZEV5XAGWAYTJA2GS8TUQEX";
        private const string AgePublicA = "age19yndz8awvc6sa0mpdsuxfzwu5zz8dgtmwd8vauatsdwjsh39z98szw8wvl";
        private static readonly string AgeKeyB = "AGE-SECRET-KEY-1" + "2ETSF3HGJ42GJDK4PU8Y7NVCCYATRDZ0DEM2TAACT7CMHM7CN3LQUTZEV6";
        private const string AgePublicB = "age1tcrxzj67u43y7a0qj866l7sx8sj47dwh72s3r5atvzv3myccgp9sccle2u";

        private static bool OnWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        /// <summary>The folder holding src\KUDUPACK.</summary>
        private static string RepoRoot()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "src", "KUDUPACK"))) dir = Path.GetDirectoryName(dir);
            return dir ?? throw new Exception("The KUDUPACK folder wasn't found.");
        }

        /// <summary>The gpg program for the tests.</summary>
        private static string TestGpg()
        {
            var given = Environment.GetEnvironmentVariable("KUDUPACK_TEST_GPG");
            if (!string.IsNullOrEmpty(given)) return given;
            var bundled = Path.Combine(RepoRoot(), "helpers", "gnupg", "bin", "gpg.exe");
            if (OnWindows && File.Exists(bundled)) return bundled;
            if (!OnWindows && File.Exists("/usr/bin/gpg")) return "/usr/bin/gpg";
            throw new Exception("GnuPG for the tests wasn't found: run tools/get-helpers.ps1 first (or set KUDUPACK_TEST_GPG).");
        }

        /// <summary>The age program for the tests.</summary>
        private static string TestAge()
        {
            var given = Environment.GetEnvironmentVariable("KUDUPACK_TEST_AGE");
            if (!string.IsNullOrEmpty(given)) return given;
            var bundled = Path.Combine(RepoRoot(), "helpers", "age", "age.exe");
            if (OnWindows && File.Exists(bundled)) return bundled;
            throw new Exception("age for the tests wasn't found: run tools/get-helpers.ps1 first (or set KUDUPACK_TEST_AGE).");
        }

        /// <summary>Fails unless `act` throws an UnlockException whose message holds `words`; returns it.</summary>
        private static UnlockException Refused(Action act, string words, string what)
        {
            try
            {
                act();
            }
            catch (UnlockException ex)
            {
                Check(ex.Message.IndexOf(words, StringComparison.OrdinalIgnoreCase) >= 0, what + ": " + ex.Message);
                return ex;
            }
            throw new Exception(what + ": it wasn't refused");
        }

        // ================================================================== names and kinds (any OS)

        private static void TestLockedFileNames()
        {
            Equal(LockKind.OpenPgp, LockedFiles.KindOf(@"C:\x\Photos.ZIP.GPG"), ".gpg");
            Equal(LockKind.OpenPgp, LockedFiles.KindOf("a.pgp"), ".pgp");
            Equal(LockKind.OpenPgp, LockedFiles.KindOf("a.asc"), ".asc");
            Equal(LockKind.Age, LockedFiles.KindOf("a.tar.gz.age"), ".age");
            Equal(LockKind.None, LockedFiles.KindOf("a.zip"), "a ZIP isn't locked");
            Check(!ArchiveEngine.LooksLikeArchiveName("a.zip.gpg"), "a locked file isn't taken for an archive by its name");

            Equal("photos.zip", LockedFiles.NameBefore(Sep(@"C:\x\photos.zip.gpg")), "the ending comes off");
            Equal("backup.tar.gz", LockedFiles.NameBefore("backup.tar.gz.age"), "for age too");
            Equal("report.pdf", LockedFiles.NameBefore("x.gpg", "report.pdf"), "the name kept inside wins");
            Equal("evil.exe", LockedFiles.NameBefore("x.gpg", @"..\..\Windows\evil.exe"), "a name inside can't climb out");
            Equal("evil.exe", LockedFiles.NameBefore("x.gpg", "/etc/evil.exe"), "nor start at the top");
            Equal("C_x.txt", LockedFiles.NameBefore("x.gpg", "C:x.txt"), "nor name a drive");
            Equal("_CON.txt", LockedFiles.NameBefore("x.gpg", "CON.txt"), "nor be a device");
            Equal("x", LockedFiles.NameBefore("x.gpg", "_CONSOLE"), "GnuPG's name for 'no file' isn't used");
            Equal("unlocked", LockedFiles.NameBefore(".gpg", "..."), "something is always left");
        }

        private static void TestMoreFormatsAreRecognised()
        {
            byte[] Head(int size, params (int At, byte[] Bytes)[] marks)
            {
                var b = new byte[size];
                foreach (var (at, bytes) in marks) Array.Copy(bytes, 0, b, at, bytes.Length);
                return b;
            }
            byte[] A(string s) => Encoding.ASCII.GetBytes(s);

            Equal(MoreFormats.Zstd, MoreFormats.Detect(Head(64, (0, new byte[] { 0x28, 0xB5, 0x2F, 0xFD })), ".zst"), "Zstandard");
            Equal(MoreFormats.Zstd, MoreFormats.Detect(Head(64, (0, new byte[] { 0x5E, 0x2A, 0x4D, 0x18 })), ".bin"), "Zstandard after a skippable frame");
            Equal(MoreFormats.Vhdx, MoreFormats.Detect(Head(64, (0, A("vhdxfile"))), ".vhdx"), "VHDX");
            Equal(MoreFormats.Vmdk, MoreFormats.Detect(Head(64, (0, A("KDMV"))), ".vmdk"), "VMDK");
            Equal(MoreFormats.Qcow, MoreFormats.Detect(Head(64, (0, new byte[] { 0x51, 0x46, 0x49, 0xFB })), ".qcow2"), "QCOW");
            Equal((SevenZip.InArchiveFormat?)SevenZip.InArchiveFormat.SquashFS, MoreFormats.Detect(Head(64, (0, A("hsqs"))), ".squashfs"), "SquashFS");
            var compound = Head(64, (0, new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }));
            Equal((SevenZip.InArchiveFormat?)SevenZip.InArchiveFormat.Compound, MoreFormats.Detect(compound, ".msi"), "a Windows Installer file");
            Check(MoreFormats.Detect(compound, ".doc") == null, "an old Word file is left to the library");

            var ext4 = Head(4096, (1080, new byte[] { 0x53, 0xEF }));
            Equal(MoreFormats.Ext, MoreFormats.Detect(ext4, ".img"), "an ext4 disk image");
            Check(MoreFormats.Detect(ext4, ".bin") == null, "two bytes aren't trusted without the ending");
            Equal((SevenZip.InArchiveFormat?)SevenZip.InArchiveFormat.Ntfs, MoreFormats.Detect(Head(4096, (3, A("NTFS    ")), (510, new byte[] { 0x55, 0xAA })), ".img"), "NTFS");
            Equal((SevenZip.InArchiveFormat?)SevenZip.InArchiveFormat.Fat, MoreFormats.Detect(Head(4096, (54, A("FAT16   ")), (510, new byte[] { 0x55, 0xAA })), ".img"), "FAT");
            Equal((SevenZip.InArchiveFormat?)SevenZip.InArchiveFormat.Mbr, MoreFormats.Detect(Head(4096, (510, new byte[] { 0x55, 0xAA })), ".img"), "a whole disk");
            Check(MoreFormats.Detect(Head(40960, (510, new byte[] { 0x55, 0xAA }), (0x8001, A("CD001"))), ".img") == SevenZip.InArchiveFormat.Iso, "an ISO named .img is an ISO");
            Check(MoreFormats.Detect(Head(64, (0, A("PK\x03\x04"))), ".zip") == null, "a ZIP is the library's");
            Check(MoreFormats.Detect(new byte[0], ".img") == null, "an empty file");

            foreach (var ext in new[] { ".zst", ".tzst", ".vhdx", ".vmdk", ".qcow2", ".msi", ".esd", ".pkg", ".msix", ".squashfs", ".img" })
                Check(ArchiveEngine.LooksLikeArchiveName("x" + ext), "offered: " + ext);
            Equal("backup", Paths.ArchiveBaseName("backup.tar.zst"), "a .tar.zst's name");
        }

        private static void TestAgeFileKinds()
        {
            byte[] T(string s) => Encoding.ASCII.GetBytes(s);
            var password = "age-encryption.org/v1\n-> scrypt c2FsdHNhbHRzYWx0c2FsdA 18\nYWJj\n--- bWFj\n";
            var keys = "age-encryption.org/v1\n-> X25519 abc\nYWJj\n-> ssh-ed25519 Zm9v def\nYWJj\n--- bWFj\n";
            Equal(AgeLock.Password, AgeTool.Kind(T(password)), "locked with a password");
            Equal(AgeLock.Keys, AgeTool.Kind(T(keys)), "locked for keys");
            Equal(AgeLock.NotAge, AgeTool.Kind(T("PK\x03\x04 not age")), "not age");
            Equal(AgeLock.NotAge, AgeTool.Kind(T("age-encryption.org/v1\n--- bWFj\n")), "no keys at all");

            // Armoured: base64 lines of 64 letters.
            var body = Convert.ToBase64String(T(password + new string('x', 200)));
            var armoured = "-----BEGIN AGE ENCRYPTED FILE-----\n" +
                string.Join("\n", Enumerable.Range(0, (body.Length + 63) / 64).Select(i => body.Substring(i * 64, Math.Min(64, body.Length - i * 64)))) +
                "\n-----END AGE ENCRYPTED FILE-----\n";
            Equal(AgeLock.Password, AgeTool.Kind(T(armoured)), "an armoured file");

            Equal(2, AgeTool.Recipients("# friends\n" + AgePublicA + "\n\n  ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIFoo asha@pc  \n").Count, "public keys, with notes and empty lines left out");
            Refused(() => AgeTool.Recipients(AgePublicA + "\nAGE-SECRET-KEY-1XYZ"), "isn't an age or SSH public key", "a secret key is no public key");
        }

        private static void TestGpgListsAndStatusLines()
        {
            var colons = string.Join("\n",
                "tru::1:1700000000:0:3:1:5",
                "pub:u:255:22:AAAA111122223333:1700000000:::u:::scESC:::::ed25519:::0:",
                "fpr:::::::::0123456789ABCDEF0123456789ABCDEFAAAA1111:",
                "uid:u::::1700000000::HASH::Asha Menon <asha@example.com>::::::::::0:",
                "sub:u:255:18:BBBB111122223333:1700000000::::::e:::::cv25519::",
                "fpr:::::::::FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFBBBB1111:",
                "pub:r:255:22:CCCC111122223333:1700000000:::u:::sc:::::ed25519:::0:",
                "fpr:::::::::1111111111111111111111111111111111111111:",
                "uid:r::::1700000000::HASH::Withdrawn <old@example.com>::::::::::0:",
                "pub:-:255:22:DDDD111122223333:1700000000:1900000000::-:::scESC:::::ed25519:::0:",
                "fpr:::::::::2222222222222222222222222222222222222222:",
                "uid:r::::::HASH::Old Name <x@example.com>::::::::::0:",
                "uid:-::::::HASH::Ravi\\x3a Kumar <ravi@example.com>::::::::::0:",
                "pub:u:255:22:EEEE111122223333:1700000000:::u:::scSC:::::ed25519:::0:",
                "fpr:::::::::3333333333333333333333333333333333333333:",
                "uid:u::::::HASH::Signs only <s@example.com>::::::::::0:");
            var keys = Gpg.ParseKeys(colons, secret: false);
            Equal(2, keys.Count, "only keys that can lock files and aren't withdrawn");
            Equal("0123456789ABCDEF0123456789ABCDEFAAAA1111", keys[0].Fingerprint, "the key's own fingerprint, not its part's");
            Equal("Asha Menon <asha@example.com>", keys[0].UserId, "its name");
            Equal("Ravi: Kumar <ravi@example.com>", keys[1].UserId, "a withdrawn name is skipped, and \\x3a is a colon");
            Check(keys[1].Expires.HasValue, "when it runs out");
            Equal("AAAA 1111", keys[0].ShortId.Substring(keys[0].ShortId.Length - 9), "the short form ends like the fingerprint");

            Equal("photo 1.zip", Gpg.PercentDecode("photo%201.zip"), "%20");
            Equal("Zoë", Gpg.PercentDecode("Zo%C3%AB"), "UTF-8 in status lines");
            Equal("a%zz", Gpg.PercentDecode("a%zz"), "not hex: kept");
            Equal("Zoë 😀", Gpg.Unescape("Zo\\xc3\\xab 😀"), "\\x escapes beside other letters");

            Equal("plain", ToolRun.Quote("plain"), "a plain argument");
            Equal("\"two words\"", ToolRun.Quote("two words"), "spaces");
            Equal("\"\"", ToolRun.Quote(""), "empty");
            Equal("\"say \\\"hi\\\"\"", ToolRun.Quote("say \"hi\""), "quotes");
            Equal("\"C:\\a b\\\\\"", ToolRun.Quote("C:\\a b\\"), "a folder with a space, ending in a backslash");
        }

        // ================================================================== GnuPG for real

        /// <summary>Runs gpg on the tests' own key list (for making keys and signing, which KUDUPACK doesn't do).</summary>
        private static ToolResult RawGpg(string gpg, string home, Stream input, Stream output, params string[] args) =>
            ToolRun.Run(gpg, new[] { "--batch", "--no-tty", "--homedir", home, "--pinentry-mode", "loopback", "--passphrase", "" }.Concat(args),
                input, output, null, CancellationToken.None);

        private static void TestGpgLocksAndUnlocks()
        {
            var gpg = TestGpg();
            var dir = Folder("gpg");
            var home = Folder("gpg-home");
            var other = Folder("gpg-other");
            Gpg.ExeOverride = gpg;
            Gpg.HomeOverride = home;
            try
            {
                if (OnWindows)
                {
                    // The copy that comes with KUDUPACK is found by itself (unless GnuPG is installed on this PC).
                    Gpg.ExeOverride = null;
                    Gpg.BundledFolderOverride = Path.Combine(RepoRoot(), "helpers", "gnupg");
                    Check(Gpg.Find() != null, "GnuPG is found");
                    Gpg.ExeOverride = gpg;
                    // Its passphrase window is there to be found.
                    using (var o = new MemoryStream())
                    {
                        ToolRun.Run(Path.Combine(Path.GetDirectoryName(gpg), "gpgconf.exe"), new[] { "--homedir", home, "--list-components" }, null, o, null, CancellationToken.None);
                        var line = Encoding.UTF8.GetString(o.ToArray()).Split('\n').FirstOrDefault(l => l.StartsWith("pinentry:"));
                        Check(line != null, "GnuPG knows its passphrase window");
                        var exe = Gpg.PercentDecode(line.Split(':').Last().Trim());
                        Check(File.Exists(exe), "its passphrase window is there: " + exe);
                    }
                }

                Equal(0, RawGpg(gpg, home, null, null, "--quick-gen-key", "Asha Menon <asha@example.com>", "default", "default", "never").ExitCode, "a key is made");
                Equal(0, RawGpg(gpg, other, null, null, "--quick-gen-key", "Ravi Kumar <ravi@example.com>", "default", "default", "never").ExitCode, "someone else's key is made");
                var raviKey = Path.Combine(dir, "ravi.asc");
                using (var o = File.Create(raviKey)) RawGpg(gpg, other, null, o, "--armor", "--export", "ravi@example.com");
                Equal(1, Gpg.Import(raviKey), "someone's key is added from a file");
                Refused(() => Gpg.Import(MakeZip(Path.Combine(dir, "nokey.zip"), ("a.txt", "a"))), "No key was found", "a file with no key in it");

                var keys = Gpg.Keys();
                Equal(2, keys.Count, "both keys can lock files");
                Check(keys[0].Mine && keys[0].UserId.StartsWith("Asha"), "the person's own key comes first");
                Check(!keys[1].Mine && keys[1].UserId.StartsWith("Ravi"), "someone else's key isn't theirs");

                var zip = MakeZip(Path.Combine(dir, "photos.zip"), ("a.txt", "one"), ("b/c.txt", "two"));
                var locked = Path.Combine(dir, "photos.zip.gpg");
                Gpg.Encrypt(zip, locked, new[] { keys[0].Fingerprint }, alreadyPacked: true);
                Check(File.Exists(locked) && !File.Exists(locked + ".unfinished"), "locked for my key");
                var un = Gpg.Decrypt(locked);
                try
                {
                    Equal("photos.zip", Path.GetFileName(un.FilePath), "the name kept inside");
                    Check(File.ReadAllBytes(zip).SequenceEqual(File.ReadAllBytes(un.FilePath)), "unlocked as it was");
                    Equal(SignatureState.None, un.Signature.State, "not signed");
                    Check(un.Signature.Describe() == null, "nothing to say about a signature");
                }
                finally
                {
                    un.Forget();
                }
                Check(!Directory.Exists(un.Folder), "the unlocked copy is removed");

                // For someone else only: none of my keys open it.
                var forRavi = Path.Combine(dir, "for ravi.zip.gpg");
                Gpg.Encrypt(zip, forRavi, new[] { keys[1].Fingerprint }, alreadyPacked: true);
                Refused(() => Gpg.Decrypt(forRavi), "someone else's key", "locked for someone else");

                // Signed and locked: the signature is checked.
                var signedPath = Path.Combine(dir, "signed.zip.gpg");
                using (var i = File.OpenRead(zip))
                using (var o = File.Create(signedPath))
                    Equal(0, RawGpg(gpg, home, i, o, "--trust-model", "always", "--sign", "--encrypt", "-r", keys[0].Fingerprint).ExitCode, "signed and locked");
                un = Gpg.Decrypt(signedPath);
                un.Forget();
                Equal(SignatureState.Good, un.Signature.State, "the signature matches");
                Check(un.Signature.Signer.StartsWith("Asha Menon"), "and says who signed: " + un.Signature.Signer);
                Check(un.Signature.Describe().Contains("Asha Menon"), "in words");

                // Signed by someone whose key isn't on the list.
                var unknownPath = Path.Combine(dir, "from ravi.txt.gpg");
                var notes = Path.Combine(dir, "notes.txt");
                File.WriteAllText(notes, "hello");
                using (var i = File.OpenRead(notes))
                using (var o = File.Create(unknownPath))
                    Equal(0, RawGpg(gpg, other, i, o, "--sign").ExitCode, "signed by Ravi only");
                Equal(0, RawGpg(gpg, home, null, null, "--yes", "--delete-keys", keys[1].Fingerprint).ExitCode, "Ravi's key taken off my list");
                un = Gpg.Decrypt(unknownPath);
                Equal("hello", File.ReadAllText(un.FilePath), "a file that is only signed comes out as it was");
                Equal("from ravi.txt", Path.GetFileName(un.FilePath), "with no name kept inside, named after the locked file");
                un.Forget();
                Equal(SignatureState.UnknownSigner, un.Signature.State, "a signer whose key isn't here can't be checked");

                // With a password (given by the tests; GnuPG asks in its own window otherwise).
                Gpg.PassphraseForTests = "right one";
                var pw = Path.Combine(dir, "pw.zip.gpg");
                Gpg.Encrypt(zip, pw, null, alreadyPacked: true);
                un = Gpg.Decrypt(pw);
                Check(File.ReadAllBytes(zip).SequenceEqual(File.ReadAllBytes(un.FilePath)), "unlocked with its password");
                un.Forget();
                Gpg.PassphraseForTests = "wrong one";
                Check(Refused(() => Gpg.Decrypt(pw), "didn't unlock", "a wrong password").WrongPassword, "another try is offered");

                // Changed after it was locked: refused, and nothing is left behind.
                Gpg.PassphraseForTests = "right one";
                var bytes = File.ReadAllBytes(pw);
                bytes[bytes.Length - 30] ^= 0x55;
                var changed = Path.Combine(dir, "changed.zip.gpg");
                File.WriteAllBytes(changed, bytes);
                var before = Directory.Exists(Path.Combine(Paths.TempRoot, "unlocked")) ? Directory.GetDirectories(Path.Combine(Paths.TempRoot, "unlocked")).Length : 0;
                var e = Refused(() => Gpg.Decrypt(changed), "", "a changed file");
                Check(!e.WrongPassword, "a changed file isn't taken for a wrong password: " + e.Message);
                Equal(before, Directory.GetDirectories(Path.Combine(Paths.TempRoot, "unlocked")).Length, "no unlocked copy is left");
                Gpg.PassphraseForTests = null;

                // Not locked files.
                Refused(() => Gpg.Decrypt(raviKey), "is a key", "a key file");
                var binaryKey = Path.Combine(dir, "ravi.gpg");
                using (var o = File.Create(binaryKey)) RawGpg(gpg, other, null, o, "--export", "ravi@example.com");
                Refused(() => Gpg.Decrypt(binaryKey), "is a key", "a key file that isn't text");
                var detached = Path.Combine(dir, "notes.txt.sig");
                using (var i = File.OpenRead(notes))
                using (var o = File.Create(detached))
                    RawGpg(gpg, home, i, o, "--detach-sign");
                Refused(() => Gpg.Decrypt(detached), "signature for another file", "a signature on its own");
                var junk = Path.Combine(dir, "junk.gpg");
                File.WriteAllText(junk, "just text");
                Refused(() => Gpg.Decrypt(junk), "doesn't look like an OpenPGP file", "not OpenPGP");
            }
            finally
            {
                Gpg.PassphraseForTests = null;
                foreach (var h in new[] { home, other })
                {
                    try
                    {
                        var conf = Path.Combine(Path.GetDirectoryName(gpg), OnWindows ? "gpgconf.exe" : "gpgconf");
                        ToolRun.Run(conf, new[] { "--homedir", h, "--kill", "all" }, null, null, null, CancellationToken.None);
                    }
                    catch (Exception) { /* nothing to stop */ }
                }
                Gpg.ExeOverride = null;
                Gpg.HomeOverride = null;
                Gpg.BundledFolderOverride = null;
            }
        }

        // ================================================================== age for real

        private static void TestAgeLocksAndUnlocks()
        {
            AgeTool.ExeOverride = TestAge();
            try
            {
                var dir = Folder("age");
                var zip = MakeZip(Path.Combine(dir, "photos.zip"), ("a.txt", "one"));
                var keyA = Path.Combine(dir, "key a.txt");
                var keyB = Path.Combine(dir, "key-b.txt");
                File.WriteAllText(keyA, "# created for the tests\n# public key: " + AgePublicA + "\n" + AgeKeyA + "\n");
                File.WriteAllText(keyB, AgeKeyB + "\n");

                // A password.
                var pw = Path.Combine(dir, "photos.zip.age");
                AgeTool.Encrypt(zip, pw, "correct horse", null, null);
                Equal(AgeLock.Password, AgeTool.Kind(pw), "it says it's locked with a password");
                var un = AgeTool.Decrypt(pw, "correct horse", null);
                Equal("photos.zip", Path.GetFileName(un.FilePath), "named without .age");
                Check(File.ReadAllBytes(zip).SequenceEqual(File.ReadAllBytes(un.FilePath)), "unlocked with its password");
                un.Forget();
                Check(Refused(() => AgeTool.Decrypt(pw, "wrong", null), "didn't unlock", "a wrong password").WrongPassword, "another try is offered");

                // Keys: locked for B, and for A through A's key file ("also for me").
                var forBoth = Path.Combine(dir, "for both.zip.age");
                AgeTool.Encrypt(zip, forBoth, null, AgeTool.Recipients(AgePublicB), keyA);
                Equal(AgeLock.Keys, AgeTool.Kind(forBoth), "it says it's locked for keys");
                foreach (var key in new[] { keyA, keyB })
                {
                    un = AgeTool.Decrypt(forBoth, null, key);
                    Check(File.ReadAllBytes(zip).SequenceEqual(File.ReadAllBytes(un.FilePath)), "unlocked with " + Path.GetFileName(key));
                    un.Forget();
                }
                var forB = Path.Combine(dir, "for b.zip.age");
                AgeTool.Encrypt(zip, forB, null, new[] { AgePublicB }, null);
                Check(Refused(() => AgeTool.Decrypt(forB, null, keyA), "someone else", "the wrong key").WrongPassword, "another key may be tried");
                Refused(() => AgeTool.Encrypt(zip, Path.Combine(dir, "none.age"), null, new string[0], null), "at least one", "nobody to lock for");
                Check(!File.Exists(Path.Combine(dir, "none.age.unfinished")), "nothing half made is left");

                // A key file that is itself locked needs age's own questions: refused before age runs.
                var lockedKey = Path.Combine(dir, "locked-key.txt");
                File.Copy(pw, lockedKey);
                Refused(() => AgeTool.Decrypt(forB, null, lockedKey), "itself locked", "a locked key file");

                // Damaged: refused, nothing left.
                var bytes = File.ReadAllBytes(pw);
                bytes[bytes.Length - 5] ^= 0x55;
                var damaged = Path.Combine(dir, "damaged.zip.age");
                File.WriteAllBytes(damaged, bytes);
                Check(!Refused(() => AgeTool.Decrypt(damaged, "correct horse", null), "", "a damaged file").WrongPassword, "a damaged file isn't a wrong password");
            }
            finally
            {
                AgeTool.ExeOverride = null;
            }
        }

        // ================================================================== in the archive engine (Windows)

        /// <summary>A Zstandard file holding `data` in one stored block (as zstd writes data it can't make smaller).</summary>
        private static byte[] StoredZstd(byte[] data)
        {
            if (data.Length >= 128 * 1024) throw new ArgumentException("one block holds up to 128 KB");
            var z = new List<byte> { 0x28, 0xB5, 0x2F, 0xFD, 0xA0 }; // magic; one segment, size in 4 bytes
            z.AddRange(BitConverter.GetBytes(data.Length));
            var header = 1 | (data.Length << 3); // the last block, stored as it is
            z.AddRange(new[] { (byte)header, (byte)(header >> 8), (byte)(header >> 16) });
            z.AddRange(data);
            return z.ToArray();
        }

        private static void TestWindowsNewKindsAndLockedArchivesOpen()
        {
            var dir = Folder("kinds");
            var src = Folder("kinds-src");
            File.WriteAllText(Path.Combine(src, "a.txt"), "zstd works");
            var tar = Path.Combine(dir, "backup.tar");
            var options = new CreateOptions { OutputPath = tar, Format = CreateFormat.Tar };
            options.Inputs.Add(Path.Combine(src, "a.txt"));
            ArchiveCreator.Create(options, ProgressReporter.None);
            var zst = Path.Combine(dir, "backup.tar.zst");
            File.WriteAllBytes(zst, StoredZstd(File.ReadAllBytes(tar)));
            using (var s = ArchiveSession.Open(zst, ProgressReporter.None))
            {
                Equal("TAR.ZST", s.FormatName, "a .tar.zst shows the TAR inside");
                var into = Folder("kinds-out");
                s.ExtractAll(into, ProgressReporter.None);
                Equal("zstd works", File.ReadAllText(Path.Combine(into, "a.txt")), "extracted from a .tar.zst");
            }

            // A locked archive: refused by the usual way in (batch extract, commands), opened once unlocked.
            AgeTool.ExeOverride = TestAge();
            try
            {
                var zip = MakeZip(Path.Combine(dir, "photos.zip"), ("in/a.txt", "inside"));
                var locked = Path.Combine(dir, "photos.zip.age");
                AgeTool.Encrypt(zip, locked, "pw", null, null);
                try
                {
                    ArchiveSession.Open(locked, ProgressReporter.None).Dispose();
                    throw new Exception("a locked file was opened as an archive");
                }
                catch (InvalidOperationException ex)
                {
                    Check(ex.Message.Contains("locked with age"), "it says to open it in the window: " + ex.Message);
                }
                var un = AgeTool.Decrypt(locked, "pw", null);
                using (var s = ArchiveSession.OpenUnlocked(un, ProgressReporter.None))
                {
                    Equal("photos.zip.age › photos.zip", s.ShownName, "its name shows it was unlocked");
                    Equal(locked, s.OutsidePath, "extracting goes beside the locked file");
                    Check(!s.CanModify, "an unlocked copy can't be changed");
                    Check(s.AllFiles.Single().Name == "a.txt", "its files are listed");
                    s.Dispose();
                    Check(!Directory.Exists(un.Folder), "the unlocked copy goes when it's closed");
                }
            }
            finally
            {
                AgeTool.ExeOverride = null;
            }
        }
    }
}
