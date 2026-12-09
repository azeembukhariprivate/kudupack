// age (.age) through the age program that comes with KUDUPACK (age\age.exe, 64-bit Windows). A password is handed to
// it through age-plugin-batchpass, which reads it from a setting given to that run only (AGE_PASSPHRASE): never on a
// command line, never kept. Keys are files ("AGE-SECRET-KEY-1..."), or SSH keys; people to lock for are given by their
// public keys ("age1...", "ssh-ed25519 ...").
// lang.py: only Lang.T texts
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Kudupack.Core
{
    /// <summary>How an age file is locked.</summary>
    public enum AgeLock
    {
        /// <summary>Not an age file.</summary>
        NotAge,
        /// <summary>With a password.</summary>
        Password,
        /// <summary>For keys (age keys, SSH keys or others).</summary>
        Keys
    }

    public static class AgeTool
    {
        /// <summary>For the tests: the age program to use instead of KUDUPACK's own.</summary>
        public static string ExeOverride { get; set; }

        /// <summary>The age program, or null when it isn't there (it comes with KUDUPACK for 64-bit Windows only).</summary>
        public static string Find()
        {
            if (!string.IsNullOrEmpty(ExeOverride)) return File.Exists(ExeOverride) ? ExeOverride : null;
            if (!Environment.Is64BitOperatingSystem) return null;
            var exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "age", "age.exe");
            return File.Exists(exe) ? exe : null;
        }

        /// <summary>True when age is there to use.</summary>
        public static bool Available => Find() != null;

        private const string Armour = "-----BEGIN AGE ENCRYPTED FILE-----";

        /// <summary>How an age file is locked, read from its header (plain or armoured), or NotAge.</summary>
        public static AgeLock Kind(string path)
        {
            try
            {
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var head = new byte[(int)Math.Min(f.Length, 16384)];
                    var read = 0;
                    while (read < head.Length)
                    {
                        var n = f.Read(head, read, head.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    return Kind(head.Take(read).ToArray());
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return AgeLock.NotAge;
            }
        }

        /// <summary>How an age file is locked, from its first bytes.</summary>
        public static AgeLock Kind(byte[] head)
        {
            var text = Encoding.ASCII.GetString(head);
            if (text.StartsWith(Armour, StringComparison.Ordinal))
            {
                // Armoured: the header is the start of the base64 lines (64 letters each) after the first line.
                var lines = text.Split('\n').Skip(1).Select(l => l.Trim()).TakeWhile(l => l.Length > 0 && !l.StartsWith("-----", StringComparison.Ordinal)).ToList();
                if (lines.Count > 0 && lines.Last().Length == 64) lines.RemoveAt(lines.Count - 1); // may be cut short
                var b64 = string.Concat(lines);
                b64 = b64.Substring(0, b64.Length - b64.Length % 4);
                try { text = Encoding.ASCII.GetString(Convert.FromBase64String(b64)); }
                catch (FormatException) { return AgeLock.NotAge; }
            }
            if (!text.StartsWith("age-encryption.org/v1\n", StringComparison.Ordinal)) return AgeLock.NotAge;
            var stanzas = text.Split('\n').Where(l => l.StartsWith("-> ", StringComparison.Ordinal)).Select(l => l.Substring(3).Split(' ')[0]).ToList();
            if (stanzas.Count == 0) return AgeLock.NotAge;
            return stanzas.Contains("scrypt") ? AgeLock.Password : AgeLock.Keys;
        }

        /// <summary>Runs age; says plainly when it isn't there.</summary>
        private static ToolResult Run(List<string> args, string password, Stream input, Stream output, CancellationToken token)
        {
            var exe = Find() ?? throw new UnlockException(Environment.Is64BitOperatingSystem
                ? Lang.T("age is needed for .age files, and it wasn't found. Reinstall KUDUPACK.")
                : Lang.T("age files need 64-bit Windows."));
            var env = new Dictionary<string, string>();
            if (password != null)
            {
                // age finds its password helper on the PATH: its own folder comes first.
                env["PATH"] = Path.GetDirectoryName(exe) + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? string.Empty);
                env["AGE_PASSPHRASE"] = password;
                args.InsertRange(0, new[] { "-j", "batchpass" });
            }
            return ToolRun.Run(exe, args, input, output, env, token);
        }

        /// <summary>
        /// Checks a key file before age reads it: one locked with a password needs age's own questions on a console,
        /// which KUDUPACK can't answer.
        /// </summary>
        private static void CheckKeyFile(string keyFile)
        {
            if (!File.Exists(keyFile)) throw new UnlockException(Lang.T("The key file {0} isn't there any more.", keyFile));
            var first = File.ReadLines(keyFile).FirstOrDefault(l => l.Trim().Length > 0) ?? string.Empty;
            if (first.StartsWith("age-encryption.org/", StringComparison.Ordinal) || first.StartsWith(Armour, StringComparison.Ordinal))
                throw new UnlockException(Lang.T("This key file is itself locked with a password, which KUDUPACK can't type into age. Use a key file that isn't locked."));
            if (first.Contains("ENCRYPTED") || File.ReadLines(keyFile).Take(5).Any(l => l.Contains("Proc-Type: 4,ENCRYPTED")))
                throw new UnlockException(Lang.T("This SSH key is locked with a passphrase, which KUDUPACK can't type into age. Use a key that isn't locked."));
        }

        /// <summary>
        /// Unlocks an age file into a new temporary folder, with its password, or with a key file. Throws UnlockException
        /// in plain words (WrongPassword set when another password or key may work).
        /// </summary>
        public static UnlockedFile Decrypt(string lockedPath, string password, string keyFile, CancellationToken token = default)
        {
            var args = new List<string> { "--decrypt" };
            if (password == null)
            {
                if (string.IsNullOrEmpty(keyFile)) throw new ArgumentException("A password or a key file is needed.");
                CheckKeyFile(keyFile);
                args.AddRange(new[] { "--identity", keyFile });
            }

            var folder = Paths.NewTempFolder("unlocked");
            var path = Path.Combine(folder, LockedFiles.NameBefore(lockedPath));
            try
            {
                ToolResult r;
                using (var input = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    r = Run(args, password, input, output, token);
                if (r.ExitCode != 0) throw Failure(r, lockedPath, password != null);
                return new UnlockedFile { LockedPath = lockedPath, FilePath = path, Folder = folder, Kind = LockKind.Age };
            }
            catch
            {
                Paths.TryDeleteFolder(folder);
                throw;
            }
        }

        private static Exception Failure(ToolResult r, string lockedPath, bool withPassword)
        {
            var name = Path.GetFileName(lockedPath);
            var words = r.LastWords().ToLowerInvariant();
            if (words.Contains("incorrect passphrase") || words.Contains("no identity matched"))
                return new UnlockException(withPassword
                    ? Lang.T("That password didn't unlock {0}.", name)
                    : Lang.T("That key doesn't unlock {0}: it was locked for someone else.", name)) { WrongPassword = true };
            if (words.Contains("header") || words.Contains("unknown format") || words.Contains("not an age"))
                return new UnlockException(Lang.T("{0} doesn't look like an age file.", name));
            return new UnlockException(Lang.T("age couldn't unlock {0}: it may be damaged, or changed after it was locked.", name) +
                (string.IsNullOrWhiteSpace(r.LastWords()) ? string.Empty : "\n\n" + r.LastWords()));
        }

        /// <summary>
        /// The lines of a list of people's public keys that age takes ("age1...", "ssh-ed25519 ...", "ssh-rsa ..."), with
        /// empty lines and # notes left out. Throws UnlockException naming the first line that isn't one.
        /// </summary>
        public static List<string> Recipients(string typed)
        {
            var list = new List<string>();
            foreach (var raw in (typed ?? string.Empty).Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                var ok = (line.StartsWith("age1", StringComparison.Ordinal) && line.IndexOf(' ') < 0) ||
                         line.StartsWith("ssh-ed25519 ", StringComparison.Ordinal) || line.StartsWith("ssh-rsa ", StringComparison.Ordinal);
                if (!ok) throw new UnlockException(Lang.T("This isn't an age or SSH public key: {0}", line.Length > 60 ? line.Substring(0, 60) + "…" : line));
                list.Add(line);
            }
            return list;
        }

        /// <summary>
        /// Locks a file into `outputPath`: with a password, or for the people's public keys given (and the key file's own
        /// person, when one is given, so they can unlock it too). Written as ".unfinished" first.
        /// </summary>
        public static void Encrypt(string inputPath, string outputPath, string password, IList<string> recipients, string myKeyFile,
            CancellationToken token = default)
        {
            var args = new List<string> { "--encrypt" };
            string recipientsFile = null;
            var unfinished = outputPath + ".unfinished";
            try
            {
                if (password == null)
                {
                    if ((recipients == null || recipients.Count == 0) && string.IsNullOrEmpty(myKeyFile))
                        throw new UnlockException(Lang.T("Add at least one person's public key, or choose your key file."));
                    if (recipients != null && recipients.Count > 0)
                    {
                        recipientsFile = Path.Combine(Paths.NewTempFolder("age-keys"), "recipients.txt");
                        File.WriteAllLines(recipientsFile, recipients);
                        args.AddRange(new[] { "--recipients-file", recipientsFile });
                    }
                    if (!string.IsNullOrEmpty(myKeyFile))
                    {
                        CheckKeyFile(myKeyFile);
                        args.AddRange(new[] { "--identity", myKeyFile }); // with --encrypt: locks for that key's person too
                    }
                }

                ToolResult r;
                using (var input = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(unfinished, FileMode.CreateNew, FileAccess.Write))
                    r = Run(args, password, input, output, token);
                if (r.ExitCode != 0)
                    throw new UnlockException(Lang.T("age couldn't lock {0}.", Path.GetFileName(outputPath)) +
                        (string.IsNullOrWhiteSpace(r.LastWords()) ? string.Empty : "\n\n" + r.LastWords()));
                File.Move(unfinished, outputPath);
            }
            catch
            {
                try { File.Delete(unfinished); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
            finally
            {
                if (recipientsFile != null) Paths.TryDeleteFolder(Path.GetDirectoryName(recipientsFile));
            }
        }
    }
}
