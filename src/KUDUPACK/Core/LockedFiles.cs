// Locked files: OpenPGP (.gpg, .pgp, .asc, unlocked by GnuPG) and age (.age). KUDUPACK unlocks them into a temporary
// folder and shows what's inside (an archive, or a single file to save); it locks new archives with them too. The
// programs that do the work (Gpg.cs, AgeTool.cs) are run here with the files passed through their input and output, so
// no file name or password ever goes on their command line.
// lang.py: only Lang.T texts
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Kudupack.Core
{
    /// <summary>The ways a file can be locked.</summary>
    public enum LockKind { None, OpenPgp, Age }

    /// <summary>What a signature on an unlocked file says.</summary>
    public enum SignatureState
    {
        /// <summary>Not signed.</summary>
        None,
        /// <summary>Signed, and the signature matches.</summary>
        Good,
        /// <summary>Signed, matches, but the signer's key has run out (expired).</summary>
        GoodExpiredKey,
        /// <summary>Signed with a key its owner has withdrawn (revoked).</summary>
        Revoked,
        /// <summary>Signed, but the signature doesn't match: changed after signing, or damaged.</summary>
        Bad,
        /// <summary>Signed by a key that isn't on this PC, so it can't be checked.</summary>
        UnknownSigner
    }

    /// <summary>A signature check: what it says, and who signed.</summary>
    public sealed class SignatureCheck
    {
        public SignatureState State { get; set; }
        /// <summary>The signer's name and email, as their key gives them (null when unknown).</summary>
        public string Signer { get; set; }
        /// <summary>The signer's key ID (16 letters and digits).</summary>
        public string KeyId { get; set; }

        /// <summary>The check in words, for the status bar and messages; null when not signed.</summary>
        public string Describe()
        {
            var who = string.IsNullOrEmpty(Signer) ? KeyId : Signer;
            switch (State)
            {
                case SignatureState.Good: return Lang.T("Signed by {0}: the signature matches", who);
                case SignatureState.GoodExpiredKey: return Lang.T("Signed by {0}: the signature matches, but their key has run out", who);
                case SignatureState.Revoked: return Lang.T("Signed by {0}, whose key was withdrawn by its owner", who);
                case SignatureState.Bad: return Lang.T("The signature doesn't match: the file was changed after it was signed, or is damaged");
                case SignatureState.UnknownSigner: return Lang.T("Signed with key {0}, which isn't on this PC, so the signature can't be checked", KeyId);
                default: return null;
            }
        }

        /// <summary>A few words for the status bar; null when not signed.</summary>
        public string Short()
        {
            switch (State)
            {
                case SignatureState.Good: return Lang.T("Signature matches");
                case SignatureState.GoodExpiredKey: return Lang.T("Signature matches (key ran out)");
                case SignatureState.Revoked: return Lang.T("Signed with a withdrawn key");
                case SignatureState.Bad: return Lang.T("Signature doesn't match");
                case SignatureState.UnknownSigner: return Lang.T("Signer unknown");
                default: return null;
            }
        }
    }

    /// <summary>A locked file unlocked into a temporary folder (removed when it's closed).</summary>
    public sealed class UnlockedFile
    {
        /// <summary>The locked file opened.</summary>
        public string LockedPath { get; set; }
        /// <summary>The unlocked copy, in <see cref="Folder"/>.</summary>
        public string FilePath { get; set; }
        /// <summary>The temporary folder holding it.</summary>
        public string Folder { get; set; }
        /// <summary>What locked it.</summary>
        public LockKind Kind { get; set; }
        /// <summary>The signature check (OpenPGP only).</summary>
        public SignatureCheck Signature { get; set; } = new SignatureCheck();

        /// <summary>Removes the unlocked copy.</summary>
        public void Forget() => Paths.TryDeleteFolder(Folder);
    }

    /// <summary>Thrown when a locked file couldn't be unlocked; the message says why in plain words.</summary>
    public sealed class UnlockException : Exception
    {
        public UnlockException(string message) : base(message) { }
        /// <summary>True when another password or key may work (asked again).</summary>
        public bool WrongPassword { get; set; }
    }

    public static class LockedFiles
    {
        /// <summary>The endings of locked files KUDUPACK unlocks.</summary>
        public static readonly string[] Extensions = { ".gpg", ".pgp", ".asc", ".age" };

        /// <summary>How a file is locked, going by its ending.</summary>
        public static LockKind KindOf(string path)
        {
            var p = (path ?? string.Empty).ToLowerInvariant();
            if (p.EndsWith(".age")) return LockKind.Age;
            if (p.EndsWith(".gpg") || p.EndsWith(".pgp") || p.EndsWith(".asc")) return LockKind.OpenPgp;
            return LockKind.None;
        }

        /// <summary>True for a locked file (by its ending).</summary>
        public static bool IsLocked(string path) => KindOf(path) != LockKind.None;

        /// <summary>The name a locked file had before it was locked: "photos.zip.gpg" -> "photos.zip".</summary>
        public static string NameBefore(string lockedPath, string named = null)
        {
            var name = SafeName(named);
            if (string.IsNullOrEmpty(name))
            {
                name = Path.GetFileName(lockedPath) ?? string.Empty;
                if (IsLocked(name)) name = name.Substring(0, name.Length - 4);
            }
            name = SafeName(name);
            return string.IsNullOrEmpty(name) ? "unlocked" : name;
        }

        /// <summary>
        /// A name kept inside a locked file, made a plain file name: only its last part, with no characters Windows
        /// refuses ("C:x" or "..\x" can't point anywhere else), and not a device name. Empty when nothing is left.
        /// </summary>
        public static string SafeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            name = name.Replace('/', '\\');
            name = name.Substring(name.LastIndexOf('\\') + 1);
            var bad = Path.GetInvalidFileNameChars();
            name = new string(name.Select(c => c < 32 || bad.Contains(c) || c == ':' ? '_' : c).ToArray()).Trim().TrimEnd('.');
            if (name == "_CONSOLE" || name.Trim('.', '_').Length == 0) return string.Empty;
            if (System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\..*)?$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                name = "_" + name;
            return name.Length > 200 ? name.Substring(name.Length - 200) : name;
        }

        /// <summary>The message for a locked file met where it can't be unlocked (a command line, batch extract).</summary>
        public static string OpenInWindow(string path) => LockedFiles.KindOf(path) == LockKind.Age
            ? Lang.T("{0} is locked with age. Open it in KUDUPACK's window to unlock it.", Path.GetFileName(path))
            : Lang.T("{0} is locked with OpenPGP. Open it in KUDUPACK's window to unlock it.", Path.GetFileName(path));
    }

    /// <summary>What a helper program said and how it ended.</summary>
    internal sealed class ToolResult
    {
        public int ExitCode { get; set; }
        /// <summary>Every line it wrote to its error output (GnuPG's status lines are there too).</summary>
        public List<string> Lines { get; } = new List<string>();
        /// <summary>Its last lines that aren't status lines, for when something went wrong.</summary>
        public string LastWords(int count = 3) =>
            string.Join("\n", Lines.Where(l => !l.StartsWith("[GNUPG:]", StringComparison.Ordinal) && l.Trim().Length > 0)
                .Reverse().Take(count).Reverse());
    }

    /// <summary>Runs GnuPG and age without a window, the file passed through their input and output.</summary>
    internal static class ToolRun
    {
        /// <summary>
        /// Runs a program with these arguments, feeding `input` to it and keeping what it writes in `output` (either may
        /// be null). `env` adds settings for that run only (age's password). Stops it on cancel.
        /// </summary>
        public static ToolResult Run(string exe, IEnumerable<string> args, Stream input, Stream output,
            IDictionary<string, string> env, CancellationToken token)
        {
            var psi = new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote)))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetTempPath()
            };
            if (env != null)
                foreach (var kv in env) psi.EnvironmentVariables[kv.Key] = kv.Value;

            var result = new ToolResult();
            using (var p = new Process { StartInfo = psi })
            {
                p.Start();
                var errors = Task.Run(() =>
                {
                    string line;
                    while ((line = p.StandardError.ReadLine()) != null)
                        lock (result.Lines) result.Lines.Add(line);
                });
                var reading = Task.Run(() =>
                {
                    var from = p.StandardOutput.BaseStream;
                    if (output != null) from.CopyTo(output, 81920);
                    else from.CopyTo(Stream.Null);
                });
                var writing = Task.Run(() =>
                {
                    try
                    {
                        input?.CopyTo(p.StandardInput.BaseStream, 81920);
                    }
                    catch (IOException) { /* it stopped reading: its exit code says why */ }
                    finally
                    {
                        try { p.StandardInput.Close(); } catch (IOException) { }
                    }
                });

                using (token.Register(() => { try { if (!p.HasExited) p.Kill(); } catch (Exception) { /* already gone */ } }))
                {
                    p.WaitForExit();
                    // Its output is read to the end; a program it started in the background can't keep it waiting.
                    Task.WaitAll(new[] { reading, errors }, TimeSpan.FromSeconds(30));
                    writing.Wait(TimeSpan.FromSeconds(5));
                }
                token.ThrowIfCancellationRequested();
                if (!reading.IsCompleted) throw new IOException(Lang.T("{0} didn't finish handing over the file.", Path.GetFileName(exe)));
                if (reading.IsFaulted) throw reading.Exception.InnerException;
                result.ExitCode = p.ExitCode;
            }
            return result;
        }

        /// <summary>One argument as Windows programs read it back (quoted when it has spaces or quotes).</summary>
        public static string Quote(string arg)
        {
            if (arg == null) arg = string.Empty;
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            var slashes = 0;
            foreach (var c in arg)
            {
                if (c == '\\') { slashes++; continue; }
                sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                slashes = 0;
                sb.Append(c);
            }
            sb.Append('\\', slashes * 2).Append('"');
            return sb.ToString();
        }
    }
}
