// The right-click menu in File Explorer and opening archives by double-click, set up for this Windows user only.
using System;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Kudupack.Core
{
    /// <summary>
    /// File Explorer right-click menu and "Open with" registration.
    /// Everything is written under HKEY_CURRENT_USER\Software\Classes, so no admin rights are needed.
    /// </summary>
    public static class ShellIntegration
    {
        /// <summary>Where file types and menus are set up for the current user.</summary>
        private const string ClassesPath = @"Software\Classes";
        /// <summary>KUDUPACK's file type for archives.</summary>
        private const string ProgId = "KUDUPACK.Archive";
        /// <summary>The menu item "Add to archive".</summary>
        private const string AddVerb = "KUDUPACK.Add";
        /// <summary>The menu item "Extract here".</summary>
        private const string ExtractHereVerb = "KUDUPACK.ExtractHere";
        /// <summary>The menu item "Extract to a folder".</summary>
        private const string ExtractFolderVerb = "KUDUPACK.ExtractFolder";

        /// <summary>The archive endings KUDUPACK can open by double-click.</summary>
        private static readonly string[] ArchiveExtensions =
        {
            ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".tbz2", ".xz", ".txz",
            ".iso", ".cab", ".arj", ".lzh", ".wim", ".cpio", ".001", ".zst", ".tzst"
        };

        /// <summary>
        /// Locked files (1.8): KUDUPACK is offered in "Open with" for them, and opens them by double-click only when no
        /// other program (such as Kleopatra) has them; .asc is never taken, as it's also used for keys and signatures.
        /// They get no Extract menu items: they're unlocked in the window.
        /// </summary>
        private static readonly string[] LockedExtensions = { ".gpg", ".pgp", ".age", ".asc" };

        /// <summary>The KUDUPACK program the menu items run.</summary>
        private static string Exe => AppInfo.ExePath;

        /// <summary>True when the right-click menu items are set up.</summary>
        public static bool IsContextMenuEnabled => KeyExists($@"{ClassesPath}\*\shell\{AddVerb}");

        /// <summary>True when KUDUPACK is set up to open archives.</summary>
        public static bool IsAssociated => KeyExists($@"{ClassesPath}\{ProgId}");

        /// <summary>
        /// Adds or removes the right-click menu items (Add to archive, Extract here, Extract to a folder).
        /// </summary>
        public static void SetContextMenu(bool enabled)
        {
            using (var classes = Registry.CurrentUser.CreateSubKey(ClassesPath))
            {
                if (classes == null) return;

                foreach (var ext in ArchiveExtensions)
                {
                    var shell = $@"SystemFileAssociations\{ext}\shell";
                    if (enabled)
                    {
                        SetVerb(classes, $@"{shell}\{ExtractHereVerb}", "KUDUPACK: Extract here", "--extract-here \"%1\"");
                        SetVerb(classes, $@"{shell}\{ExtractFolderVerb}", "KUDUPACK: Extract to folder", "--extract-folder \"%1\"");
                    }
                    else
                    {
                        DeleteTree(classes, $@"{shell}\{ExtractHereVerb}");
                        DeleteTree(classes, $@"{shell}\{ExtractFolderVerb}");
                    }
                }

                foreach (var target in new[] { @"*\shell", @"Directory\shell" })
                {
                    if (enabled)
                        SetVerb(classes, $@"{target}\{AddVerb}", "KUDUPACK: Add to archive…", "--add \"%1\"");
                    else
                        DeleteTree(classes, $@"{target}\{AddVerb}");
                }
            }

            NotifyShell();
        }

        /// <summary>
        /// Sets KUDUPACK up to open archives (or stops it); Windows still lets the person choose the usual program.
        /// </summary>
        public static void SetAssociations(bool enabled)
        {
            using (var classes = Registry.CurrentUser.CreateSubKey(ClassesPath))
            {
                if (classes == null) return;

                if (enabled)
                {
                    using (var prog = classes.CreateSubKey(ProgId))
                    {
                        prog?.SetValue(string.Empty, "KUDUPACK archive");
                        using (var icon = prog?.CreateSubKey("DefaultIcon")) icon?.SetValue(string.Empty, $"\"{Exe}\",0");
                        using (var cmd = prog?.CreateSubKey(@"shell\open\command")) cmd?.SetValue(string.Empty, $"\"{Exe}\" \"%1\"");
                    }

                    using (var app = classes.CreateSubKey(@"Applications\KUDUPACK.exe"))
                    {
                        app?.SetValue("FriendlyAppName", "KUDUPACK");
                        using (var cmd = app?.CreateSubKey(@"shell\open\command")) cmd?.SetValue(string.Empty, $"\"{Exe}\" \"%1\"");
                        using (var types = app?.CreateSubKey("SupportedTypes"))
                        {
                            foreach (var ext in ArchiveExtensions.Concat(LockedExtensions)) types?.SetValue(ext, string.Empty);
                        }
                    }

                    foreach (var ext in ArchiveExtensions)
                    {
                        using (var key = classes.CreateSubKey(ext))
                        {
                            if (key == null) continue;
                            using (var owp = key.CreateSubKey("OpenWithProgids")) owp?.SetValue(ProgId, string.Empty);
                            // Only become the default when no other app has claimed the type.
                            if (string.IsNullOrEmpty(key.GetValue(string.Empty) as string))
                                key.SetValue(string.Empty, ProgId);
                        }
                    }

                    foreach (var ext in LockedExtensions)
                    {
                        var claimed = ClaimedByOther(ext);
                        using (var key = classes.CreateSubKey(ext))
                        {
                            if (key == null) continue;
                            using (var owp = key.CreateSubKey("OpenWithProgids")) owp?.SetValue(ProgId, string.Empty);
                            if (ext != ".asc" && !claimed && string.IsNullOrEmpty(key.GetValue(string.Empty) as string))
                                key.SetValue(string.Empty, ProgId);
                        }
                    }
                }
                else
                {
                    foreach (var ext in ArchiveExtensions.Concat(LockedExtensions))
                    {
                        using (var key = classes.OpenSubKey(ext, true))
                        {
                            if (key == null) continue;
                            using (var owp = key.OpenSubKey("OpenWithProgids", true)) owp?.DeleteValue(ProgId, false);
                            if (string.Equals(key.GetValue(string.Empty) as string, ProgId, StringComparison.OrdinalIgnoreCase))
                                key.DeleteValue(string.Empty, false);
                        }
                    }
                    DeleteTree(classes, ProgId);
                    DeleteTree(classes, @"Applications\KUDUPACK.exe");
                }
            }

            NotifyShell();
        }

        /// <summary>
        /// True when a program other than KUDUPACK opens this kind of file, for this user or for every user on the PC.
        /// </summary>
        private static bool ClaimedByOther(string ext)
        {
            try
            {
                using (var key = Registry.ClassesRoot.OpenSubKey(ext))
                {
                    var prog = key?.GetValue(string.Empty) as string;
                    return !string.IsNullOrEmpty(prog) && !string.Equals(prog, ProgId, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                return true; // can't tell: leave it alone
            }
        }

        /// <summary>Re-points existing registrations at this copy of the app (e.g. after it was moved).</summary>
        public static void Refresh()
        {
            try
            {
                if (IsContextMenuEnabled) SetContextMenu(true);
                if (IsAssociated) SetAssociations(true);
            }
            catch { /* best effort */ }
        }

        /// <summary>Removes everything KUDUPACK set up (when it's uninstalled).</summary>
        public static void RemoveAll()
        {
            try { SetContextMenu(false); } catch { }
            try { SetAssociations(false); } catch { }
        }

        /// <summary>Opens Windows' page for choosing which programs open which files.</summary>
        public static void OpenDefaultAppsSettings()
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); }
            catch { /* Settings isn't available */ }
        }

        /// <summary>Adds one menu item: its text, icon and the command it runs.</summary>
        private static void SetVerb(RegistryKey classes, string keyPath, string text, string args)
        {
            using (var key = classes.CreateSubKey(keyPath))
            {
                if (key == null) return;
                key.SetValue("MUIVerb", text);
                key.SetValue("Icon", $"\"{Exe}\",0");
                using (var cmd = key.CreateSubKey("command"))
                    cmd?.SetValue(string.Empty, $"\"{Exe}\" {args}");
            }
        }

        /// <summary>Deletes a registry key and everything under it, if it's there.</summary>
        private static void DeleteTree(RegistryKey parent, string path)
        {
            try { parent.DeleteSubKeyTree(path, false); } catch { }
        }

        /// <summary>True when a registry key is there.</summary>
        private static bool KeyExists(string path)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(path)) return key != null;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Tells Windows the file types changed, so Explorer shows the new icons and menus.</summary>
        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        /// <summary>Tells Explorer to read the file types again.</summary>
        private static void NotifyShell()
        {
            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
    }
}
