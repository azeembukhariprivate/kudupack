// OpenPGP through GnuPG: the copy installed on the PC (Gpg4win, Kleopatra or GnuPG's own installer) when there is one,
// otherwise the copy that comes with KUDUPACK (gnupg\bin). Both use the person's usual key list, so keys added in
// Kleopatra work here too. GnuPG asks for passphrases in its own window: KUDUPACK never sees them, and never puts one on a
// command line. Only the tests give one (PassphraseForTests), to run without a window.
// lang.py: only Lang.T texts
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Kudupack.Core
{
    /// <summary>A key on GnuPG's key list that files can be locked for.</summary>
    public sealed class GpgKey
    {
        /// <summary>Its fingerprint (40 or 64 letters and digits), which names it exactly.</summary>
        public string Fingerprint { get; set; }
        /// <summary>Its owner's name and email ("Asha Menon &lt;asha@example.com&gt;").</summary>
        public string UserId { get; set; }
        /// <summary>True when its secret part is on this PC: it's one of the person's own keys.</summary>
        public bool Mine { get; set; }
        /// <summary>When it runs out, if it does.</summary>
        public DateTime? Expires { get; set; }

        /// <summary>The last 16 characters of the fingerprint, in groups of four, as GnuPG tools show it.</summary>
        public string ShortId
        {
            get
            {
                var tail = Fingerprint.Length > 16 ? Fingerprint.Substring(Fingerprint.Length - 16) : Fingerprint;
                return string.Join(" ", Enumerable.Range(0, (tail.Length + 3) / 4).Select(i => tail.Substring(i * 4, Math.Min(4, tail.Length - i * 4))));
            }
        }
    }

    public static class Gpg
    {
        /// <summary>For the tests: the gpg program to use instead of looking for one.</summary>
        public static string ExeOverride { get; set; }
        /// <summary>For the tests: a key list of their own (GnuPG's --homedir) instead of the person's.</summary>
        public static string HomeOverride { get; set; }
        /// <summary>For the tests only: the passphrase, so GnuPG doesn't open its window.</summary>
        public static string PassphraseForTests { get; set; }
        /// <summary>For the tests: where KUDUPACK's own copy is looked for (else next to KUDUPACK.exe).</summary>
        public static string BundledFolderOverride { get; set; }

        /// <summary>True once KUDUPACK's own copy was used, so its background helper is stopped when KUDUPACK closes.</summary>
        public static bool UsedBundled { get; private set; }

        /// <summary>The folder of the GnuPG that comes with KUDUPACK.</summary>
        public static string BundledFolder => BundledFolderOverride ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "gnupg");

        /// <summary>
        /// The gpg program to use: one installed on the PC first (its folder is in the registry, where Gpg4win and
        /// GnuPG's installer put it), else the one that comes with KUDUPACK. Null when neither is there. gpg programs
        /// found elsewhere (Git's, for one) are left alone: they keep their own key list.
        /// </summary>
        public static string Find()
        {
            if (!string.IsNullOrEmpty(ExeOverride)) return File.Exists(ExeOverride) ? ExeOverride : null;
            var installed = InstalledExe();
            if (installed != null) return installed;
            var bundled = Path.Combine(BundledFolder, "bin", "gpg.exe");
            return File.Exists(bundled) ? bundled : null;
        }

        /// <summary>True when GnuPG is there to use.</summary>
        public static bool Available => Find() != null;

        /// <summary>The gpg.exe of a GnuPG installed on the PC, or null.</summary>
        private static string InstalledExe()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return null;
            foreach (var hive in new[] { Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryHive.LocalMachine })
                foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry32, Microsoft.Win32.RegistryView.Registry64 })
                {
                    try
                    {
                        using (var root = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view))
                        using (var key = root.OpenSubKey(@"Software\GnuPG"))
                        {
                            if (!(key?.GetValue("Install Directory") is string dir) || dir.Length == 0) continue;
                            var exe = Path.Combine(dir, "bin", "gpg.exe");
                            if (File.Exists(exe)) return exe;
                        }
                    }
                    catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException)
                    {
                        // Not readable: look on.
                    }
                }
            return null;
        }

        /// <summary>The settings every run gets: no questions on a console, status lines for KUDUPACK to read.</summary>
        private static List<string> Common()
        {
            var args = new List<string> { "--batch", "--no-tty", "--status-fd", "2" };
            if (!string.IsNullOrEmpty(HomeOverride)) args.AddRange(new[] { "--homedir", HomeOverride });
            if (PassphraseForTests != null) args.AddRange(new[] { "--pinentry-mode", "loopback", "--passphrase", PassphraseForTests, "--no-symkey-cache" });
            return args;
        }

        /// <summary>Runs gpg; says plainly when GnuPG isn't there.</summary>
        private static ToolResult Run(IEnumerable<string> args, Stream input, Stream output, CancellationToken token)
        {
            var exe = Find() ?? throw new UnlockException(Lang.T("GnuPG is needed for OpenPGP files, and it wasn't found. Reinstall KUDUPACK, or install Gpg4win."));
            var bundled = exe.StartsWith(BundledFolder, StringComparison.OrdinalIgnoreCase);
            if (bundled && !UsedBundled)
            {
                // Its background helper is started first, on its own: started by gpg, it could keep gpg's output open.
                UsedBundled = true;
                try
                {
                    var conf = Path.Combine(Path.GetDirectoryName(exe), "gpgconf.exe");
                    if (File.Exists(conf) && string.IsNullOrEmpty(HomeOverride))
                        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(conf, "--launch gpg-agent")
                               { UseShellExecute = false, CreateNoWindow = true }))
                            p?.WaitForExit(15000);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
                {
                    // gpg starts it itself.
                }
            }
            return ToolRun.Run(exe, Common().Concat(args), input, output, null, token);
        }

        /// <summary>Stops the background helper of KUDUPACK's own GnuPG (when KUDUPACK closes, so it can be updated).</summary>
        public static void StopBundled()
        {
            if (!UsedBundled) return;
            try
            {
                var conf = Path.Combine(BundledFolder, "bin", "gpgconf.exe");
                if (!File.Exists(conf)) return;
                var args = "--kill all" + (string.IsNullOrEmpty(HomeOverride) ? "" : " --homedir " + ToolRun.Quote(HomeOverride));
                using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(conf, args) { UseShellExecute = false, CreateNoWindow = true }))
                    p?.WaitForExit(10000);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException)
            {
                // Nothing to stop.
            }
        }

        // ------------------------------------------------------------------ keys

        /// <summary>The keys files can be locked for (not withdrawn, run out or turned off), the person's own first.</summary>
        public static List<GpgKey> Keys(CancellationToken token = default)
        {
            var mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in ParseKeys(ListOutput("--list-secret-keys", token), secret: true)) mine.Add(k.Fingerprint);
            var keys = ParseKeys(ListOutput("--list-keys", token), secret: false);
            foreach (var k in keys) k.Mine = mine.Contains(k.Fingerprint);
            return keys.OrderByDescending(k => k.Mine).ThenBy(k => k.UserId, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static string ListOutput(string what, CancellationToken token)
        {
            using (var output = new MemoryStream())
            {
                Run(new[] { "--with-colons", "--fixed-list-mode", what }, null, output, token);
                return Encoding.UTF8.GetString(output.ToArray());
            }
        }

        /// <summary>
        /// The usable keys in GnuPG's --with-colons list: each "pub" (or "sec") line, its fingerprint and its first
        /// valid user ID. A key counts only when it can lock files ('E' in its abilities) and isn't withdrawn, run out
        /// or turned off.
        /// </summary>
        public static List<GpgKey> ParseKeys(string colons, bool secret)
        {
            var keys = new List<GpgKey>();
            GpgKey current = null;
            var usable = false;
            var wantFpr = false;
            foreach (var raw in (colons ?? string.Empty).Split('\n'))
            {
                var f = raw.TrimEnd('\r').Split(':');
                if (f.Length < 2) continue;
                var type = f[0];
                if (type == (secret ? "sec" : "pub"))
                {
                    var validity = f[1];
                    var abilities = f.Length > 11 ? f[11] : string.Empty;
                    usable = !"redni".Contains(validity.Length > 0 ? validity[0] : '?') && (secret || abilities.Contains('E'));
                    current = new GpgKey();
                    if (f.Length > 6 && long.TryParse(f[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out var exp) && exp > 0)
                        current.Expires = DateTimeOffset.FromUnixTimeSeconds(exp).LocalDateTime;
                    wantFpr = true;
                    if (usable) keys.Add(current);
                }
                else if (type == "fpr" && wantFpr && current != null && f.Length > 9)
                {
                    current.Fingerprint = f[9];
                    wantFpr = false;
                }
                else if (type == "sub" || type == "ssb")
                {
                    wantFpr = false; // the next fingerprint is the part's, not the key's
                }
                else if (type == "uid" && current != null && current.UserId == null && f.Length > 9)
                {
                    var validity = f[1];
                    if (validity.Length > 0 && (validity[0] == 'r' || validity[0] == 'e')) continue;
                    current.UserId = Unescape(f[9]);
                }
            }
            keys.RemoveAll(k => string.IsNullOrEmpty(k.Fingerprint));
            foreach (var k in keys.Where(k => k.UserId == null)) k.UserId = k.ShortId;
            return keys;
        }

        /// <summary>
        /// Adds the keys in a file (someone's public key, usually a .asc) to GnuPG's key list. Returns how many were added
        /// or already there.
        /// </summary>
        public static int Import(string keyFile, CancellationToken token = default)
        {
            ToolResult r;
            using (var input = File.OpenRead(keyFile)) r = Run(new[] { "--import" }, input, null, token);
            var res = Status(r, "IMPORT_RES").FirstOrDefault();
            var count = res != null && res.Length > 0 && int.TryParse(res[0], out var n) ? n : 0;
            if (count == 0) throw new UnlockException(Lang.T("No key was found in {0}.", Path.GetFileName(keyFile)));
            return count;
        }

        // ------------------------------------------------------------------ unlocking

        /// <summary>
        /// Unlocks an OpenPGP file into a new temporary folder, checking its signature when it's signed. GnuPG asks for
        /// the passphrase of the key (or the file's password) in its own window. Throws UnlockException in plain words,
        /// or OperationCanceledException when the person closed GnuPG's window.
        /// </summary>
        public static UnlockedFile Decrypt(string lockedPath, CancellationToken token = default)
        {
            var folder = Paths.NewTempFolder("unlocked");
            var part = Path.Combine(folder, "unlocking.part");
            try
            {
                ToolResult r;
                using (var input = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write))
                    r = Run(new[] { "--decrypt" }, input, output, token);

                var keywords = new HashSet<string>(r.Lines.Where(l => l.StartsWith("[GNUPG:] ", StringComparison.Ordinal))
                    .Select(l => l.Substring(9).Split(' ')[0]));
                var encrypted = keywords.Contains("BEGIN_DECRYPTION");
                var plain = Status(r, "PLAINTEXT").FirstOrDefault();
                var ok = encrypted ? keywords.Contains("DECRYPTION_OKAY") && !keywords.Contains("DECRYPTION_FAILED") : plain != null;
                if (!ok || !File.Exists(part)) throw Failure(r, keywords, lockedPath);

                var name = LockedFiles.NameBefore(lockedPath, plain != null && plain.Length > 2 ? PercentDecode(plain[2]) : null);
                var path = Path.Combine(folder, name);
                File.Move(part, path);
                return new UnlockedFile { LockedPath = lockedPath, FilePath = path, Folder = folder, Kind = LockKind.OpenPgp, Signature = Signature(r) };
            }
            catch
            {
                Paths.TryDeleteFolder(folder);
                throw;
            }
        }

        /// <summary>Why unlocking failed, in plain words.</summary>
        private static Exception Failure(ToolResult r, HashSet<string> keywords, string lockedPath)
        {
            var name = Path.GetFileName(lockedPath);
            var codes = ErrorCodes(r);
            // The person closed GnuPG's passphrase window ("Operation cancelled").
            if (keywords.Contains("MISSING_PASSPHRASE") || codes.Contains(Canceled)) return new OperationCanceledException();
            if (keywords.Contains("BAD_PASSPHRASE") || codes.Contains(BadPassphrase))
                return new UnlockException(Lang.T("That password didn't unlock {0}.", name)) { WrongPassword = true };
            if (keywords.Contains("NO_SECKEY") && !keywords.Contains("NEED_PASSPHRASE_SYM"))
                return new UnlockException(Lang.T("{0} was locked for someone else's key. None of the keys on this PC can unlock it.", name));
            // gpg calls keys "UNEXPECTED" data here, and checks a signature for another file against nothing.
            if (keywords.Contains("UNEXPECTED"))
                return new UnlockException(Lang.T("{0} is a key, not a locked file. To lock files for its owner, add it in Create archive.", name));
            if (keywords.Contains("NEWSIG") && !keywords.Contains("PLAINTEXT"))
                return new UnlockException(Lang.T("{0} is a signature for another file, not a locked file.", name));
            if (keywords.Contains("NODATA") || keywords.Contains("NO_DATA"))
            {
                var head = string.Empty;
                try { head = File.ReadLines(lockedPath).FirstOrDefault() ?? string.Empty; } catch (IOException) { }
                if (head.Contains("PUBLIC KEY BLOCK"))
                    return new UnlockException(Lang.T("{0} is a key, not a locked file. To lock files for its owner, add it in Create archive.", name));
                if (head.Contains("PGP SIGNATURE"))
                    return new UnlockException(Lang.T("{0} is a signature for another file, not a locked file.", name));
                return new UnlockException(Lang.T("{0} doesn't look like an OpenPGP file.", name));
            }
            if (keywords.Contains("DECRYPTION_FAILED"))
                return new UnlockException(Lang.T("{0} couldn't be unlocked: it may be damaged, or changed after it was locked.", name) + Detail(r));
            return new UnlockException(Lang.T("GnuPG couldn't unlock {0}.", name) + Detail(r));
        }

        /// <summary>GnuPG's own last words, on a line of their own (they stay in English).</summary>
        private static string Detail(ToolResult r)
        {
            var words = r.LastWords();
            return string.IsNullOrWhiteSpace(words) ? string.Empty : "\n\n" + words;
        }

        /// <summary>What the status lines say about the signature.</summary>
        private static SignatureCheck Signature(ToolResult r)
        {
            foreach (var line in r.Lines.Where(l => l.StartsWith("[GNUPG:] ", StringComparison.Ordinal)))
            {
                var parts = line.Substring(9).Split(new[] { ' ' }, 3);
                var keyId = parts.Length > 1 ? parts[1] : null;
                var who = parts.Length > 2 ? PercentDecode(parts[2]) : null;
                switch (parts[0])
                {
                    case "GOODSIG": return new SignatureCheck { State = SignatureState.Good, KeyId = keyId, Signer = who };
                    case "EXPKEYSIG":
                    case "EXPSIG": return new SignatureCheck { State = SignatureState.GoodExpiredKey, KeyId = keyId, Signer = who };
                    case "REVKEYSIG": return new SignatureCheck { State = SignatureState.Revoked, KeyId = keyId, Signer = who };
                    case "BADSIG": return new SignatureCheck { State = SignatureState.Bad, KeyId = keyId, Signer = who };
                    case "ERRSIG": return new SignatureCheck { State = SignatureState.UnknownSigner, KeyId = keyId };
                }
            }
            return new SignatureCheck();
        }

        // ------------------------------------------------------------------ locking

        /// <summary>
        /// Locks a file into `outputPath`: for the keys given (by fingerprint), or, with none, with a password GnuPG asks
        /// for in its own window. The name inside is the file's own ("photos.zip"). Written as ".unfinished" first, so a
        /// half-made file never has the real name.
        /// </summary>
        public static void Encrypt(string inputPath, string outputPath, IList<string> fingerprints, bool alreadyPacked, CancellationToken token = default)
        {
            var args = new List<string> { "--set-filename", Path.GetFileName(inputPath) };
            // A ZIP or 7Z is already as small as it gets; packing it again only takes time.
            if (alreadyPacked) args.AddRange(new[] { "--compress-algo", "none" });
            if (fingerprints != null && fingerprints.Count > 0)
            {
                // The keys were picked by the person from the list, so GnuPG's own trust checks don't stop them.
                args.AddRange(new[] { "--trust-model", "always", "--encrypt" });
                foreach (var fpr in fingerprints) args.AddRange(new[] { "--recipient", fpr });
            }
            else
            {
                args.AddRange(new[] { "--symmetric", "--cipher-algo", "AES256" });
            }

            var unfinished = outputPath + ".unfinished";
            try
            {
                ToolResult r;
                using (var input = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(unfinished, FileMode.CreateNew, FileAccess.Write))
                    r = Run(args, input, output, token);
                var keywords = new HashSet<string>(r.Lines.Where(l => l.StartsWith("[GNUPG:] ", StringComparison.Ordinal))
                    .Select(l => l.Substring(9).Split(' ')[0]));
                if (r.ExitCode != 0 || !keywords.Contains("END_ENCRYPTION"))
                {
                    if (keywords.Contains("MISSING_PASSPHRASE") || ErrorCodes(r).Contains(Canceled))
                        throw new OperationCanceledException();
                    if (keywords.Contains("INV_RECP"))
                        throw new UnlockException(Lang.T("One of the keys chosen can't be used for locking (it may have run out).") + Detail(r));
                    throw new UnlockException(Lang.T("GnuPG couldn't lock {0}.", Path.GetFileName(outputPath)) + Detail(r));
                }
                File.Move(unfinished, outputPath);
            }
            catch
            {
                try { File.Delete(unfinished); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        // ------------------------------------------------------------------ status lines

        /// <summary>GnuPG's error numbers for a closed passphrase window and a wrong passphrase.</summary>
        private const int Canceled = 99, BadPassphrase = 11;

        /// <summary>
        /// The error numbers in the ERROR and FAILURE status lines (the low 16 bits; the rest says which part of GnuPG
        /// it came from). Some carry a name after the number ("11_BAD_PASSPHRASE").
        /// </summary>
        private static HashSet<int> ErrorCodes(ToolResult r)
        {
            var codes = new HashSet<int>();
            foreach (var line in r.Lines.Where(l => l.StartsWith("[GNUPG:] ERROR ", StringComparison.Ordinal) || l.StartsWith("[GNUPG:] FAILURE ", StringComparison.Ordinal)))
            {
                var last = line.Split(' ').Last();
                var digits = new string(last.TakeWhile(char.IsDigit).ToArray());
                if (long.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) codes.Add((int)(n & 0xFFFF));
            }
            return codes;
        }

        /// <summary>The words after each status line with this keyword.</summary>
        private static IEnumerable<string[]> Status(ToolResult r, string keyword) =>
            r.Lines.Where(l => l.StartsWith("[GNUPG:] " + keyword + " ", StringComparison.Ordinal) || l == "[GNUPG:] " + keyword)
                .Select(l => l.Length > 10 + keyword.Length ? l.Substring(10 + keyword.Length).Split(' ') : new string[0]);

        /// <summary>Undoes GnuPG's %XX in status lines (UTF-8 bytes).</summary>
        public static string PercentDecode(string s) => Decode(s, "%", 1);

        /// <summary>Undoes the \xNN in --with-colons lists (UTF-8 bytes).</summary>
        public static string Unescape(string s) => Decode(s, "\\x", 2);

        /// <summary>Turns each mark followed by two hex digits back into its byte; the rest is kept as it is.</summary>
        private static string Decode(string s, string mark, int markLength)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf(mark, StringComparison.Ordinal) < 0) return s;
            var bytes = new List<byte>();
            var plain = new StringBuilder();
            void Flush()
            {
                if (plain.Length == 0) return;
                bytes.AddRange(Encoding.UTF8.GetBytes(plain.ToString()));
                plain.Clear();
            }
            for (var i = 0; i < s.Length; i++)
            {
                if (string.CompareOrdinal(s, i, mark, 0, markLength) == 0 && i + markLength + 2 <= s.Length &&
                    byte.TryParse(s.Substring(i + markLength, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                {
                    Flush();
                    bytes.Add(b);
                    i += markLength + 1;
                }
                else plain.Append(s[i]);
            }
            Flush();
            return Encoding.UTF8.GetString(bytes.ToArray());
        }
    }
}
