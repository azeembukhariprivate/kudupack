// The main window: the start page (open, create, recent archives) and an open archive's folder tree, file list,
// preview, and the buttons to extract, add, delete and test.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Kudupack.Core;

namespace Kudupack.Views
{
    public sealed class RecentItem
    {
        /// <summary>An archive on the recent list, with its folder and size.</summary>
        public RecentItem(string path)
        {
            Path = path;
            Name = System.IO.Path.GetFileName(path);
            var folder = System.IO.Path.GetDirectoryName(path) ?? string.Empty;
            long size = 0;
            try { size = new FileInfo(path).Length; } catch { }
            Detail = folder + " · " + Paths.FormatSize(size);
            var lower = Name.ToLowerInvariant();
            Type = lower.Contains(".tar.") ? "TAR." + System.IO.Path.GetExtension(lower).TrimStart('.').ToUpperInvariant()
                : System.IO.Path.GetExtension(lower).TrimStart('.').ToUpperInvariant();
        }

        /// <summary>The archive's path.</summary>
        public string Path { get; }
        /// <summary>Its file name.</summary>
        public string Name { get; }
        /// <summary>Its folder and size, for the list.</summary>
        public string Detail { get; }
        /// <summary>Its kind ("ZIP", "7Z"...), from its name.</summary>
        public string Type { get; }
    }

    public partial class MainWindow : Window
    {
        /// <summary>Kinds of file the preview shows as a picture.</summary>
        private static readonly HashSet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".tif", ".tiff", ".webp"
        };

        /// <summary>Kinds of file the preview shows as text.</summary>
        private static readonly HashSet<string> TextExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".md", ".log", ".csv", ".json", ".xml", ".yml", ".yaml", ".ini", ".cfg", ".conf", ".toml",
            ".html", ".htm", ".css", ".js", ".ts", ".cs", ".py", ".java", ".c", ".cpp", ".h", ".sh", ".bat",
            ".ps1", ".sql", ".srt", ".nfo", ".gitignore", ".editorconfig", ".properties", ".xaml", ".csproj"
        };

        /// <summary>Bigger files aren't read for the preview.</summary>
        private const long MaxPreviewBytes = 25L * 1024 * 1024;
        /// <summary>Dragging out more than this asks first (it has to be extracted to a temporary folder).</summary>
        private const double MaxDragBytes = 300.0 * 1024 * 1024;

        /// <summary>The archive open now (null on the start page).</summary>
        private ArchiveSession _session;
        /// <summary>The folder of the archive being shown.</summary>
        private ArchiveNode _current;
        /// <summary>True while the list shows search results instead of a folder.</summary>
        private bool _searching;
        /// <summary>True while the tree is being moved to match the list (so it doesn't move the list back).</summary>
        private bool _syncingTree;
        /// <summary>True while the search box is cleared by the app (not a new search).</summary>
        private bool _suppressSearch;
        /// <summary>The column the list is sorted by.</summary>
        private string _sortProperty;
        /// <summary>Up or down.</summary>
        private ListSortDirection _sortDirection = ListSortDirection.Ascending;
        /// <summary>Counts preview requests, so an old one that finishes late isn't shown.</summary>
        private int _previewRequest;
        /// <summary>A newer version found, if any.</summary>
        private UpdateInfo _update;

        /// <summary>Where the mouse was pressed (to tell a drag from a click).</summary>
        private Point _dragStart;
        /// <summary>True when the press may become a drag out of the window.</summary>
        private bool _dragCandidate;
        /// <summary>True during a drag out of the window.</summary>
        private bool _dragging;
        /// <summary>
        /// A row to choose on its own when the mouse is let go without dragging (so dragging several keeps them
        /// chosen).
        /// </summary>
        private ListViewItem _pendingSingleSelect;

        /// <summary>Opens the window, with an archive when one was given.</summary>
        public MainWindow(string startPath)
        {
            InitializeComponent();
            ThemeManager.Attach(this);

            ReadFormats.ItemsSource = ArchiveEngine.OpenFormatLabels;
            WriteFormats.ItemsSource = ArchiveEngine.CreateFormatLabels;
            PreviewToggle.IsChecked = Settings.ShowPreview;
            ApplyPreviewVisibility();
            LoadRecent();
            UpdateHomeStatus();

            FileList.PreviewMouseLeftButtonUp += FileList_PreviewMouseLeftButtonUp;

            Loaded += async (s, e) =>
            {
                if (!string.IsNullOrEmpty(startPath))
                {
                    if (ArchiveEngine.CanOpen(startPath)) await OpenArchiveAsync(startPath);
                    else if (File.Exists(startPath) || Directory.Exists(startPath)) ShowCompress(new List<string> { startPath });
                }
                await CheckUpdatesAsync();
            };

            Closed += (s, e) =>
            {
                CloseAllSessions();
                Gpg.StopBundled();
            };
        }

        // ================= Home =================

        /// <summary>Fills the start page's list of recent archives.</summary>
        private void LoadRecent()
        {
            var items = Settings.ExistingRecent().Select(p => new RecentItem(p)).ToList();
            RecentList.ItemsSource = items;
            NoRecentText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearRecentButton.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>The line under the start page's buttons.</summary>
        private void UpdateHomeStatus()
        {
            HomeStatus.Text = "Right-click menu in File Explorer: " + (ShellIntegration.IsContextMenuEnabled ? "On" : "Off") +
                              "   ·   Version " + AppInfo.VersionText;
        }

        /// <summary>Asks for an archive and opens it.</summary>
        private async void OpenArchive_Click(object sender, RoutedEventArgs e)
        {
            var files = Dialogs.PickArchives(this, multiple: false);
            if (files.Count > 0) await OpenArchiveAsync(files[0]);
        }

        /// <summary>Opens the Create archive window, empty.</summary>
        private void CreateArchive_Click(object sender, RoutedEventArgs e) => ShowCompress(new List<string>());

        /// <summary>Asks for several archives and extracts each into its own folder.</summary>
        private void BatchExtract_Click(object sender, RoutedEventArgs e)
        {
            var files = Dialogs.PickArchives(this, multiple: true);
            if (files.Count == 0) return;
            Operations.ExtractArchives(this, files, intoOwnFolder: true);
            LoadRecent();
        }

        /// <summary>Opens Find in archives (a double-click there opens the archive here, at the file's folder).</summary>
        private void FindInArchives_Click(object sender, RoutedEventArgs e) => ShowFind();

        /// <summary>Opens Find in archives, looking in a folder when given.</summary>
        public FindWindow ShowFind(string folder = null, bool modal = true)
        {
            var w = new FindWindow((path, inside) => OpenArchiveAsync(path, null, string.IsNullOrEmpty(inside) ? null : inside), folder) { Owner = this };
            if (modal) w.ShowDialog();
            return w;
        }

        /// <summary>Asks for a damaged ZIP and repairs it.</summary>
        private void RepairZip_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = Lang.T("Choose a damaged ZIP file"),
                Filter = Dialogs.LangFilter("ZIP files|*.zip;*.zipx;*.jar;*.apk;*.docx;*.xlsx;*.pptx;*.odt;*.ods;*.odp;*.epub|All files|*.*")
            };
            if (dialog.ShowDialog(this) == true) RepairZip(dialog.FileName);
        }

        /// <summary>Asks whether to repair a ZIP that couldn't be opened or tested whole, and repairs it if so.</summary>
        private void OfferRepair(string path, string problem)
        {
            if (Dialogs.Confirm(this, problem + "\n\n" + Lang.T("Try to repair it? Every file that's still whole is saved into a new ZIP next to it. The damaged file isn't changed.")))
                RepairZip(path);
        }

        /// <summary>
        /// Saves what's still whole in a damaged ZIP into "name (repaired).zip" beside it, says what was saved and lost,
        /// and offers to open the repaired copy.
        /// </summary>
        private void RepairZip(string path)
        {
            var target = ZipRepair.OutputPath(path);
            ZipRepairReport report = null;
            var result = ProgressWindow.Run(this, Lang.T("Repairing {0}", Path.GetFileName(path)), "Looking for every file that's still whole…",
                r => report = ZipRepair.Repair(path, target, r));
            if (result.Outcome == OperationOutcome.Failed)
            {
                Dialogs.Error(this, Dialogs.Describe(result.Error));
                return;
            }
            if (!result.Ok || report == null) return;

            var text = Lang.T("{0} file(s) saved into {1}.", report.Saved.Count + report.Unchecked.Count, Path.GetFileName(target));
            if (report.Unchecked.Count > 0)
                text += "\n\n" + Lang.T("{0} of them couldn't be checked (locked with a password, or packed in a way only 7-Zip reads) and were kept as they were.",
                    report.Unchecked.Count);
            if (report.Lost.Count == 0)
                text += "\n\n" + Lang.T("Nothing was lost.");
            else
            {
                text += "\n\n" + Lang.T("{0} file(s) couldn't be saved:", report.Lost.Count);
                foreach (var lost in report.Lost.Take(8)) text += "\n•  " + lost.Name + ": " + Lang.T(lost.Why);
                if (report.Lost.Count > 8) text += "\n" + Lang.T("…and {0} more.", report.Lost.Count - 8);
            }
            if (Dialogs.Confirm(this, text + "\n\n" + Lang.T("Open the repaired ZIP?"), Lang.T("Repair finished")))
                _ = OpenArchiveAsync(target);
        }

        /// <summary>Opens a recent archive.</summary>
        private async void RecentItem_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is string path) await OpenArchiveAsync(path);
        }

        /// <summary>Empties the recent list.</summary>
        private void ClearRecent_Click(object sender, RoutedEventArgs e)
        {
            Settings.ClearRecent();
            LoadRecent();
        }

        /// <summary>Opens Settings.</summary>
        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            new SettingsWindow { Owner = this }.ShowDialog();
            UpdateHomeStatus();
        }

        /// <summary>Opens About.</summary>
        private void About_Click(object sender, RoutedEventArgs e)
        {
            new AboutWindow { Owner = this }.ShowDialog();
        }

        /// <summary>Opens the Create archive window with files to put in.</summary>
        private void ShowCompress(List<string> inputs)
        {
            new CompressWindow(inputs) { Owner = this }.ShowDialog();
        }

        // ================= Opening =================

        /// <summary>
        /// Opens an archive in the window (asking for its password when it needs one), showing a folder of it when
        /// given.
        /// </summary>
        private async Task OpenArchiveAsync(string path, string knownPassword = null, string folderToShow = null)
        {
            if (!File.Exists(path))
            {
                Dialogs.Error(this, "This file no longer exists:\n" + path);
                Settings.RemoveRecent(path);
                LoadRecent();
                return;
            }
            if (LockedFiles.IsLocked(path))
            {
                await OpenLockedAsync(path);
                return;
            }

            ShowBusy("Opening " + Path.GetFileName(path) + "…");
            var percent = new Progress<int>(p =>
            {
                BusyBar.IsIndeterminate = false;
                BusyBar.Value = p;
            });
            var status = new Progress<string>(t => BusyText.Text = t);
            var reporter = new ProgressReporter(percent, status, CancellationToken.None,
                message => Dispatcher.Invoke(() => PasswordWindow.Ask(this, message)));

            Exception failed = null;
            try
            {
                var session = await Task.Run(() => ArchiveSession.Open(path, reporter, knownPassword));
                CloseAllSessions();
                _session = session;
                Settings.AddRecent(session.SourcePath);
                ShowArchive(folderToShow);
            }
            catch (OperationCanceledException)
            {
                // The user cancelled the password prompt.
            }
            catch (Exception ex)
            {
                failed = ex;
            }
            finally
            {
                HideBusy();
            }

            if (failed == null) return;
            // A damaged ZIP: offer to save what's still whole in it.
            if (failed is SevenZip.SevenZipArchiveException && ZipRepair.LooksLikeZip(path)) OfferRepair(path, Dialogs.Describe(failed));
            else Dialogs.Error(this, Dialogs.Describe(failed));
        }

        /// <summary>
        /// Unlocks a file locked with OpenPGP (GnuPG asks for its password in its own window) or age (a password asked
        /// here, or the person's key file), into a temporary folder. An archive is then opened like one inside another;
        /// any other file can be saved.
        /// </summary>
        private async Task OpenLockedAsync(string path)
        {
            var kind = LockedFiles.KindOf(path);
            var name = Path.GetFileName(path);
            for (var attempt = 0; ; attempt++)
            {
                string password = null, keyFile = null;
                if (kind == LockKind.Age)
                {
                    AgeLock how;
                    try
                    {
                        how = AgeTool.Kind(path);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        Dialogs.Error(this, Dialogs.Describe(ex));
                        return;
                    }
                    if (how == AgeLock.NotAge)
                    {
                        Dialogs.Error(this, Lang.T("{0} doesn't look like an age file.", name));
                        return;
                    }
                    if (how == AgeLock.Password)
                    {
                        password = PasswordWindow.Ask(this, attempt == 0
                            ? Lang.T("{0} is locked with a password. Type it to unlock it.", name)
                            : Lang.T("That password didn't unlock {0}. Try again.", name));
                        if (password == null) return;
                    }
                    else
                    {
                        keyFile = PickAgeKey(name, askAgain: attempt > 0);
                        if (keyFile == null) return;
                    }
                }

                ShowBusy(kind == LockKind.OpenPgp
                    ? Lang.T("Unlocking {0}… If GnuPG asks for a password, type it in its window.", name)
                    : Lang.T("Unlocking {0}…", name));
                UnlockedFile unlocked = null;
                Exception failed = null;
                try
                {
                    unlocked = await Task.Run(() => kind == LockKind.Age ? AgeTool.Decrypt(path, password, keyFile) : Gpg.Decrypt(path));
                }
                catch (OperationCanceledException)
                {
                    return; // the person closed GnuPG's password window
                }
                catch (Exception ex)
                {
                    failed = ex;
                }
                finally
                {
                    HideBusy();
                }

                if (failed is UnlockException wrong && wrong.WrongPassword && attempt < 2)
                {
                    // age asks again here; GnuPG's own window is opened again once the person says so.
                    if (kind == LockKind.Age) continue;
                    if (Dialogs.Confirm(this, Lang.T("That password didn't unlock {0}. Try again?", name))) continue;
                    return;
                }
                if (failed != null)
                {
                    Dialogs.Error(this, Dialogs.Describe(failed));
                    return;
                }
                await ShowUnlockedAsync(path, unlocked);
                return;
            }
        }

        /// <summary>
        /// The age key file to unlock with: the one used last time, else one the person picks (remembered as a path).
        /// </summary>
        private string PickAgeKey(string lockedName, bool askAgain)
        {
            var remembered = Settings.AgeKeyFile;
            if (!askAgain && !string.IsNullOrEmpty(remembered) && File.Exists(remembered)) return remembered;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = Lang.T("Choose your age key file to unlock {0}", lockedName),
                Filter = Lang.T("All files") + "|*.*"
            };
            if (!string.IsNullOrEmpty(remembered) && Directory.Exists(Path.GetDirectoryName(remembered)))
                dialog.InitialDirectory = Path.GetDirectoryName(remembered);
            if (dialog.ShowDialog(this) != true) return null;
            Settings.AgeKeyFile = dialog.FileName;
            return dialog.FileName;
        }

        /// <summary>Shows what came out of a locked file: an archive opened in the window, else a file to save.</summary>
        private async Task ShowUnlockedAsync(string lockedPath, UnlockedFile unlocked)
        {
            // What was downloaded stays marked as downloaded, for the files taken out of it too.
            ZoneMark.Apply(new[] { unlocked.FilePath }, ZoneMark.Read(lockedPath));
            var lockedName = Path.GetFileName(lockedPath);
            var signature = unlocked.Signature;
            if (signature.State == SignatureState.Bad &&
                !Dialogs.Confirm(this, signature.Describe() + ".\n\n" + Lang.T("Open {0} anyway?", lockedName), Lang.T("The signature doesn't match")))
            {
                unlocked.Forget();
                return;
            }

            if (ArchiveEngine.LooksLikeArchiveName(unlocked.FilePath))
            {
                ShowBusy(Lang.T("Opening {0}…", Path.GetFileName(unlocked.FilePath)));
                ArchiveSession session = null;
                try
                {
                    session = await Task.Run(() => ArchiveSession.OpenUnlocked(unlocked, new ProgressReporter(null, null, CancellationToken.None,
                        message => Dispatcher.Invoke(() => PasswordWindow.Ask(this, message)))));
                }
                catch (OperationCanceledException)
                {
                    unlocked.Forget();
                    return;
                }
                catch (Exception)
                {
                    // Not an archive after all: offered to be saved below.
                }
                finally
                {
                    HideBusy();
                }
                if (session != null)
                {
                    CloseAllSessions();
                    _session = session;
                    Settings.AddRecent(lockedPath);
                    ShowArchive(null);
                    return;
                }
            }

            try
            {
                var shownName = Path.GetFileName(unlocked.FilePath);
                var text = Lang.T("{0} is unlocked. It holds {1}, which isn't an archive. Save it?", lockedName, shownName);
                var said = signature.Describe();
                if (said != null) text += "\n\n" + said + ".";
                if (!Dialogs.Confirm(this, text, Lang.T("Unlocked"))) return;
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = Lang.T("Save the unlocked file"),
                    FileName = shownName,
                    InitialDirectory = Path.GetDirectoryName(lockedPath),
                    Filter = Lang.T("All files") + "|*.*",
                    OverwritePrompt = true
                };
                if (dialog.ShowDialog(this) != true) return;
                var target = dialog.FileName;
                if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(lockedPath), StringComparison.OrdinalIgnoreCase))
                {
                    Dialogs.Error(this, Lang.T("Choose another name: the locked file itself can't be saved over."));
                    return;
                }
                File.Copy(unlocked.FilePath, target, overwrite: true);
                ZoneMark.Apply(new[] { target }, ZoneMark.Read(lockedPath));
                Settings.AddRecent(lockedPath);
                LoadRecent();
                Operations.ShowInFolder(target);
            }
            catch (Exception ex)
            {
                Dialogs.Error(this, Dialogs.Describe(ex));
            }
            finally
            {
                unlocked.Forget();
            }
        }

        /// <summary>Reads the open archive again (after adding or deleting), staying in the same folder.</summary>
        private Task ReloadAsync()
        {
            if (_session == null) return Task.CompletedTask;
            var folder = _searching ? string.Empty : _current?.FullPath ?? string.Empty;
            return OpenArchiveAsync(_session.SourcePath, _session.Password, folder);
        }

        /// <summary>Shows the open archive: its tree, its files and what it is.</summary>
        private void ShowArchive(string folderToShow)
        {
            HomeView.Visibility = Visibility.Collapsed;
            ArchiveView.Visibility = Visibility.Visible;
            Title = _session.ShownName + " - KUDUPACK";
            BackOutButton.Visibility = _outer.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_outer.Count > 0)
            {
                BackOutText.Text = Lang.T("Back to {0}", _outer.Peek().Session.DisplayName);
                BackOutButton.ToolTip = Lang.T("{0} is inside {1}. Go back to {1}.", _session.DisplayName, _outer.Peek().Session.DisplayName);
            }

            FolderTree.ItemsSource = new[] { _session.Root };
            AddButton.IsEnabled = _session.CanModify;
            DeleteButton.IsEnabled = _session.CanModify;
            var why = "Adding and deleting works for ZIP and 7Z archives that aren't split into parts.";
            AddButton.ToolTip = _session.CanModify ? "Add files to this archive" : why;
            DeleteButton.ToolTip = _session.CanModify ? "Delete the selected items from this archive" : why;
            ToolTipService.SetShowOnDisabled(AddButton, true);
            ToolTipService.SetShowOnDisabled(DeleteButton, true);

            _suppressSearch = true;
            SearchBox.Text = string.Empty;
            SearchHint.Visibility = Visibility.Visible;
            _suppressSearch = false;

            StatusRight.Text = _session.FormatName + (_session.HasEncrypted ? "  ·  " + Lang.T("Password protected") : string.Empty);
            StatusRight.ToolTip = null;
            var unlocked = (_outer.Count > 0 ? _outer.Last().Session : _session).Unlocked;
            if (unlocked != null)
            {
                StatusRight.Text += "  ·  " + Lang.T(unlocked.Kind == LockKind.Age ? "Unlocked (age)" : "Unlocked (OpenPGP)");
                var sign = unlocked.Signature.Short();
                if (sign != null)
                {
                    StatusRight.Text += "  ·  " + sign;
                    StatusRight.ToolTip = unlocked.Signature.Describe();
                }
            }
            Navigate(FindFolder(folderToShow) ?? _session.Root);
            FileList.Focus();
        }

        /// <summary>Closes the archive and goes back to the start page.</summary>
        private void CloseArchive()
        {
            CloseAllSessions();
            _current = null;
            FileList.ItemsSource = null;
            FolderTree.ItemsSource = null;
            ClearPreview("Select a file to preview it.");
            ArchiveView.Visibility = Visibility.Collapsed;
            HomeView.Visibility = Visibility.Visible;
            Title = "KUDUPACK";
            LoadRecent();
        }

        /// <summary>
        /// The archives opened from inside others, outermost last, each with the folder that was shown, to go back to.
        /// </summary>
        private readonly Stack<(ArchiveSession Session, string Folder)> _outer = new Stack<(ArchiveSession, string)>();

        /// <summary>
        /// The folder of the archive opened (for one inside others, the outermost one's): where extracting goes by itself,
        /// never the temporary folder an inner archive was taken out to.
        /// </summary>
        private string OutsideFolder => Path.GetDirectoryName(_outer.Count > 0 ? _outer.Last().Session.OutsidePath : _session.OutsidePath);

        /// <summary>Closes the archive shown and every archive it was opened from.</summary>
        private void CloseAllSessions()
        {
            _session?.Dispose();
            _session = null;
            while (_outer.Count > 0) _outer.Pop().Session.Dispose();
        }

        /// <summary>
        /// Opens an archive kept inside the one shown, in this window. "Back to ..." (or Backspace at the top) returns to
        /// the one it's inside.
        /// </summary>
        private async Task OpenInsideAsync(ArchiveNode node)
        {
            var outer = _session;
            ShowBusy(Lang.T("Opening {0}…", node.Name));
            var percent = new Progress<int>(p =>
            {
                BusyBar.IsIndeterminate = false;
                BusyBar.Value = p;
            });
            var status = new Progress<string>(t => BusyText.Text = t);
            var reporter = new ProgressReporter(percent, status, CancellationToken.None,
                message => Dispatcher.Invoke(() => PasswordWindow.Ask(this, message)));
            Exception failed = null;
            try
            {
                var inner = await Task.Run(() => outer.OpenInside(node, reporter));
                if (_session != outer)
                {
                    inner.Dispose(); // another archive was opened meanwhile
                    return;
                }
                _outer.Push((outer, _searching ? string.Empty : _current?.FullPath ?? string.Empty));
                _session = inner;
                ShowArchive(null);
            }
            catch (OperationCanceledException)
            {
                // The user cancelled the password prompt.
            }
            catch (Exception ex)
            {
                failed = ex;
            }
            finally
            {
                HideBusy();
            }
            if (failed != null)
                Dialogs.Error(this, Lang.T("{0} couldn't be opened as an archive.", node.Name) + "\n\n" + Lang.T(Dialogs.Describe(failed)));
        }

        /// <summary>Goes back to the archive the one shown is inside, at the folder that was shown.</summary>
        private void BackOut()
        {
            if (_outer.Count == 0) return;
            _session?.Dispose();
            var (session, folder) = _outer.Pop();
            _session = session;
            ClearPreview("Select a file to preview it.");
            ShowArchive(folder);
        }

        /// <summary>The "Back to ..." button.</summary>
        private void BackOut_Click(object sender, RoutedEventArgs e) => BackOut();

        /// <summary>The Close button.</summary>
        private void CloseArchive_Click(object sender, RoutedEventArgs e) => CloseArchive();

        /// <summary>The folder of the archive at a path, or null.</summary>
        private ArchiveNode FindFolder(string path)
        {
            if (_session == null || string.IsNullOrEmpty(path)) return null;
            var node = _session.Root;
            foreach (var part in path.Split('\\'))
            {
                node = node.Children.FirstOrDefault(c => c.IsFolder && string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase));
                if (node == null) return null;
            }
            return node;
        }

        /// <summary>Covers the window with a "working" note.</summary>
        private void ShowBusy(string text)
        {
            BusyText.Text = text;
            BusyBar.IsIndeterminate = true;
            BusyOverlay.Visibility = Visibility.Visible;
        }

        /// <summary>Takes the "working" note away.</summary>
        private void HideBusy() => BusyOverlay.Visibility = Visibility.Collapsed;

        // ================= Browsing =================

        /// <summary>Shows a folder of the archive in the list and the tree.</summary>
        private void Navigate(ArchiveNode node)
        {
            if (node == null || !node.IsFolder) return;
            _current = node;
            _searching = false;

            if (SearchBox.Text.Length > 0)
            {
                _suppressSearch = true;
                SearchBox.Text = string.Empty;
                SearchHint.Visibility = Visibility.Visible;
                _suppressSearch = false;
            }

            SetItems(node.Children);
            PathText.Text = BuildPathText(node);

            _syncingTree = true;
            for (var p = node.Parent; p != null; p = p.Parent) p.IsExpanded = true;
            node.IsSelected = true;
            _syncingTree = false;

            UpdateStatus();
        }

        /// <summary>Puts files in the list, sorted as chosen.</summary>
        private void SetItems(IEnumerable<ArchiveNode> items)
        {
            var list = items.ToList();
            FileList.ItemsSource = list;
            ApplySort();
            EmptyText.Text = _searching ? "No files match your search." : "This folder is empty.";
            EmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearPreview("Select a file to preview it.");
        }

        /// <summary>A folder's path inside the archive, for the path line.</summary>
        private static string BuildPathText(ArchiveNode node)
        {
            var parts = new List<string>();
            for (var n = node; n != null; n = n.Parent) parts.Insert(0, n.Name);
            return string.Join("  ›  ", parts);
        }

        /// <summary>The status line: how many files, how many chosen and their size.</summary>
        private void UpdateStatus()
        {
            if (_session == null) return;
            var saved = _session.UnpackedSize > 0 && _session.PackedSize > 0
                ? Lang.T(" ({0}% smaller)", Math.Max(0, 100 - (int)(_session.PackedSize * 100.0 / _session.UnpackedSize)))
                : string.Empty;
            var text = Lang.T("{0} files, {1} folders  ·  {2} → {3}{4}", _session.AllFiles.Count, _session.FolderCount,
                              Paths.FormatSize(_session.UnpackedSize), Paths.FormatSize(_session.PackedSize), saved);

            var selected = SelectedNodes();
            if (selected.Count > 0)
            {
                var size = selected.Sum(n => n.IsFolder ? n.AllFilesBelow().Sum(f => (double)f.Size) : n.Size);
                text += "  ·  " + Lang.T("{0} selected ({1})", selected.Count, Paths.FormatSize((ulong)size));
            }
            StatusLeft.Text = text;
        }

        /// <summary>The files chosen in the list.</summary>
        private List<ArchiveNode> SelectedNodes() => FileList.SelectedItems.Cast<ArchiveNode>().ToList();

        /// <summary>A folder chosen in the tree is shown in the list.</summary>
        private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (_syncingTree) return;
            if (e.NewValue is ArchiveNode node && node != _current) Navigate(node);
        }

        /// <summary>Goes up to the folder above.</summary>
        private void Up_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null) return;
            if (_searching) Navigate(_current ?? _session.Root);
            else if (_current?.Parent != null) Navigate(_current.Parent);
            else if (_outer.Count > 0) BackOut();
        }

        /// <summary>Searches the whole archive for the words typed (a little after typing stops).</summary>
        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_session == null || _suppressSearch) return;

            var query = SearchBox.Text.Trim();
            if (query.Length == 0)
            {
                Navigate(_current ?? _session.Root);
                return;
            }

            _searching = true;
            SetItems(_session.AllFiles
                .Where(f => f.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0)
                .OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
                .Take(5000));
            PathText.Text = $"Search results for \"{query}\"";
            UpdateStatus();
        }

        /// <summary>A column heading clicked: sorts by it (again: the other way).</summary>
        private void FileList_HeaderClick(object sender, RoutedEventArgs e)
        {
            if (!(e.OriginalSource is GridViewColumnHeader header) || header.Column == null) return;
            // By the column's place, not its title: the titles are shown in the language in use.
            var index = FileList.View is GridView grid ? grid.Columns.IndexOf(header.Column) : 0;
            string property;
            switch (index)
            {
                case 1: property = "Size"; break;
                case 2: property = "Modified"; break;
                case 3: property = "TypeText"; break;
                default: property = "Name"; break;
            }

            _sortDirection = _sortProperty == property && _sortDirection == ListSortDirection.Ascending
                ? ListSortDirection.Descending
                : ListSortDirection.Ascending;
            _sortProperty = property;
            ApplySort();
        }

        /// <summary>Sorts the list by the column chosen.</summary>
        private void ApplySort()
        {
            if (_sortProperty == null || FileList.ItemsSource == null) return;
            var view = CollectionViewSource.GetDefaultView(FileList.ItemsSource);
            if (view == null) return;
            using (view.DeferRefresh())
            {
                view.SortDescriptions.Clear();
                view.SortDescriptions.Add(new SortDescription("IsFolder", ListSortDirection.Descending));
                view.SortDescriptions.Add(new SortDescription(_sortProperty, _sortDirection));
            }
        }

        /// <summary>Another file chosen: the status line and preview follow.</summary>
        private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateStatus();
            if (PreviewToggle.IsChecked == true) _ = LoadPreviewAsync();
        }

        /// <summary>A double-click opens a folder, or a file with its usual program.</summary>
        private void FileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ItemsControl.ContainerFromElement(FileList, e.OriginalSource as DependencyObject) is ListViewItem item &&
                item.Content is ArchiveNode node)
            {
                OpenNode(node);
            }
        }

        /// <summary>Keys in the list: Enter opens, Backspace goes up, Delete deletes.</summary>
        private void FileList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && FileList.SelectedItem is ArchiveNode node)
            {
                OpenNode(node);
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && _session?.CanModify == true)
            {
                Delete_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Back)
            {
                Up_Click(sender, e);
                e.Handled = true;
            }
        }

        /// <summary>Keys anywhere in the window: Ctrl+O, Ctrl+F, Escape...</summary>
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ctrl && e.Key == Key.O)
            {
                OpenArchive_Click(sender, e);
                e.Handled = true;
            }
            else if (ctrl && e.Key == Key.F && _session != null)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused && SearchBox.Text.Length > 0)
            {
                SearchBox.Text = string.Empty;
                e.Handled = true;
            }
        }

        /// <summary>Opens a folder in the list, or a file with its usual program.</summary>
        private void OpenNode(ArchiveNode node)
        {
            if (node.IsFolder) Navigate(node);
            else if (ArchiveEngine.LooksLikeArchiveName(node.Name)) _ = OpenInsideAsync(node);
            else OpenFileWithWindows(node);
        }

        /// <summary>Extracts one file to a temporary folder and opens it with its usual app.</summary>
        private void OpenFileWithWindows(ArchiveNode node)
        {
            var session = _session;
            var temp = Paths.NewTempFolder("view");
            ExtractReport report = null;
            var result = ProgressWindow.Run(this, "Opening " + node.Name, "Extracting to a temporary folder…",
                r => report = session.ExtractIndexes(temp, new[] { node.Index }, r));

            if (result.Outcome == OperationOutcome.Failed)
            {
                Dialogs.Error(this, Dialogs.Describe(result.Error));
                return;
            }
            if (!result.Ok) return;
            if (report?.UnsafeWarning() is string warning)
            {
                Dialogs.Error(this, warning);
                return;
            }

            var path = Paths.EntryTarget(temp, node.FullPath);
            if (path == null || !File.Exists(path))
                path = Directory.GetFiles(temp, node.Name, SearchOption.AllDirectories).FirstOrDefault();
            if (path == null) return;

            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch
            {
                Dialogs.Info(this, "Windows doesn't have an app set up to open this type of file.");
            }
        }

        // ================= Actions =================

        /// <summary>Extracts everything (into a folder chosen by Settings: beside the archive or asked).</summary>
        private void ExtractAll_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null) return;
            var parent = OutsideFolder ?? Paths.Desktop;
            var destination = Paths.UniqueFolder(parent, Paths.ArchiveBaseName(_session.SourcePath));
            RunExtract(destination, null);
        }

        /// <summary>Extracts the chosen files into a folder chosen in a dialog.</summary>
        private void ExtractTo_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null) return;
            var selected = SelectedNodes();
            var prompt = selected.Count > 0
                ? Lang.T("Extract the {0} selected item(s) to:", selected.Count)
                : "Extract everything to:";
            var destination = Dialogs.PickFolder(this, prompt, OutsideFolder);
            if (destination == null) return;
            RunExtract(destination, selected.Count > 0 ? selected : null);
        }

        /// <summary>Extracts files into a folder, asking about files already there, then says how it went.</summary>
        private void RunExtract(string destination, List<ArchiveNode> nodes)
        {
            var session = _session;
            var searching = _searching;
            var baseFolder = searching ? string.Empty : _current?.FullPath ?? string.Empty;

            ExtractReport report = null;
            var result = ProgressWindow.Run(this, "Extracting " + session.DisplayName, "Extracting to " + destination, r =>
            {
                if (nodes == null)
                {
                    report = session.ExtractAll(destination, r);
                    return;
                }

                // Extract the selection, then move it so it lands without its parent folders.
                Paths.EnsureWritable(destination);
                var indexes = new List<int>();
                foreach (var node in nodes) node.CollectIndexes(indexes);
                var temp = Paths.NewTempFolder("extract");
                try
                {
                    report = session.ExtractIndexes(temp, indexes, r);
                    var moves = new List<(string From, string To)>();
                    if (searching)
                    {
                        foreach (var node in nodes)
                        {
                            var from = Paths.EntryTarget(temp, node.FullPath);
                            if (from != null) moves.Add((from, Path.Combine(destination, node.Name)));
                        }
                    }
                    else
                    {
                        var source = string.IsNullOrEmpty(baseFolder) ? temp : Paths.EntryTarget(temp, baseFolder);
                        if (source != null && Directory.Exists(source))
                            foreach (var entry in Directory.GetFileSystemEntries(source))
                                moves.Add((entry, Path.Combine(destination, Path.GetFileName(entry))));
                    }

                    var clashes = new List<string>();
                    foreach (var m in moves) FindClashes(m.From, m.To, destination, clashes);
                    var choice = OverwriteChoice.Replace;
                    if (clashes.Count > 0)
                    {
                        choice = r.AskOverwrite(new OverwriteQuestion { Folder = destination, Names = clashes });
                        if (choice == OverwriteChoice.Cancel) throw new OperationCanceledException();
                    }
                    foreach (var m in moves) MoveInto(m.From, m.To, choice);
                }
                finally
                {
                    Paths.TryDeleteFolder(temp);
                }
            });

            if (result.Outcome == OperationOutcome.Failed)
            {
                Dialogs.Error(this, Dialogs.Describe(result.Error));
                return;
            }
            if (!result.Ok) return;
            if (report?.UnsafeWarning() is string warning) Dialogs.Error(this, warning);

            if (Settings.OpenFolderAfterExtract) Operations.OpenFolder(destination);

            if (nodes == null && Settings.DeleteAfterExtract && !session.IsMultiVolume && session.InsideOf == null && report?.Unsafe.Count == 0)
            {
                var source = session.SourcePath;
                CloseArchive();
                if (Operations.RecycleFile(source))
                {
                    Settings.RemoveRecent(source);
                    LoadRecent();
                    HomeStatus.Text = Path.GetFileName(source) + " was extracted and moved to the Recycle Bin.";
                }
            }
        }

        /// <summary>Lists the files a move would land on (relative to the destination folder).</summary>
        private static void FindClashes(string sourcePath, string targetPath, string destination, List<string> clashes)
        {
            if (File.Exists(sourcePath))
            {
                if (File.Exists(targetPath)) clashes.Add(targetPath.Substring(destination.TrimEnd('\\').Length).TrimStart('\\'));
            }
            else if (Directory.Exists(sourcePath) && Directory.Exists(targetPath))
            {
                foreach (var entry in Directory.GetFileSystemEntries(sourcePath))
                    FindClashes(entry, Path.Combine(targetPath, Path.GetFileName(entry)), destination, clashes);
            }
        }

        /// <summary>Moves a file or folder to a path, merging folders and handling existing files as the user chose.</summary>
        private static void MoveInto(string sourcePath, string targetPath, OverwriteChoice choice)
        {
            if (File.Exists(sourcePath))
            {
                if (File.Exists(targetPath))
                {
                    if (choice == OverwriteChoice.Skip) return;
                    if (choice == OverwriteChoice.Replace)
                    {
                        File.Copy(sourcePath, targetPath, true);
                        File.Delete(sourcePath);
                        return;
                    }
                }
                File.Move(sourcePath, Paths.UniqueFilePath(Path.GetDirectoryName(targetPath), Path.GetFileName(targetPath)));
            }
            else if (Directory.Exists(sourcePath))
            {
                if (File.Exists(targetPath)) targetPath = Paths.UniqueFilePath(Path.GetDirectoryName(targetPath), Path.GetFileName(targetPath));
                Directory.CreateDirectory(targetPath);
                foreach (var entry in Directory.GetFileSystemEntries(sourcePath))
                    MoveInto(entry, Path.Combine(targetPath, Path.GetFileName(entry)), choice);
            }
        }

        /// <summary>Asks for files and adds them to the archive.</summary>
        private async void AddFiles_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null || !_session.CanModify) return;
            var files = Dialogs.PickFiles(this, "Add files to " + _session.DisplayName);
            if (files.Count > 0) await AddToArchiveAsync(files);
        }

        /// <summary>Adds files to the open archive (into the folder shown), then reads it again.</summary>
        private async Task AddToArchiveAsync(List<string> paths)
        {
            var session = _session;
            var folder = _searching ? string.Empty : _current?.FullPath ?? string.Empty;
            var result = ProgressWindow.Run(this, "Adding to " + session.DisplayName, "Adding files…",
                r => session.AddFiles(paths, folder, r));

            if (result.Outcome == OperationOutcome.Failed) Dialogs.Error(this, Dialogs.Describe(result.Error));
            await ReloadAsync();
        }

        /// <summary>Deletes the chosen files from the archive, after asking.</summary>
        private async void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null || !_session.CanModify) return;
            var selected = SelectedNodes();
            if (selected.Count == 0) return;

            var what = selected.Count == 1 ? "\"" + selected[0].Name + "\"" : selected.Count + " items";
            if (!Dialogs.Confirm(this, $"Delete {what} from {_session.DisplayName}?\n\nThis can't be undone.")) return;

            var indexes = new List<int>();
            foreach (var node in selected) node.CollectIndexes(indexes);

            var session = _session;
            var result = ProgressWindow.Run(this, "Deleting from " + session.DisplayName, "Updating the archive…",
                r => session.Delete(indexes, r));

            if (result.Outcome == OperationOutcome.Failed) Dialogs.Error(this, Dialogs.Describe(result.Error));
            await ReloadAsync();
        }

        /// <summary>Tests the archive and says whether every file is whole.</summary>
        private void Test_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null) return;
            var session = _session;
            var ok = false;
            var result = ProgressWindow.Run(this, "Testing " + session.DisplayName, "Checking every file…",
                r => ok = session.Test(r));

            if (result.Outcome == OperationOutcome.Failed)
                Dialogs.Error(this, Dialogs.Describe(result.Error));
            else if (result.Ok && ok)
                Dialogs.Info(this, "No errors found in " + session.DisplayName + ".");
            else if (result.Ok && session.InsideOf == null && ZipRepair.LooksLikeZip(session.SourcePath) && File.Exists(session.SourcePath))
                OfferRepair(session.SourcePath, Lang.T("{0} has errors. Some files may be damaged or incomplete.", session.DisplayName));
            else if (result.Ok)
                Dialogs.Error(this, session.DisplayName + " has errors. Some files may be damaged or incomplete.");
        }

        /// <summary>Shows a few lines about the archive.</summary>
        private void Info_Click(object sender, RoutedEventArgs e)
        {
            if (_session != null) Dialogs.Info(this, _session.Describe(), "Archive info");
        }

        // ================= Preview =================

        /// <summary>The preview switched on or off.</summary>
        private void PreviewToggle_Changed(object sender, RoutedEventArgs e)
        {
            Settings.ShowPreview = PreviewToggle.IsChecked == true;
            ApplyPreviewVisibility();
            if (PreviewToggle.IsChecked == true) _ = LoadPreviewAsync();
        }

        /// <summary>Shows or hides the preview pane.</summary>
        private void ApplyPreviewVisibility()
        {
            var show = PreviewToggle.IsChecked == true;
            PreviewColumn.Width = show ? new GridLength(300) : new GridLength(0);
            PreviewSplitColumn.Width = show ? new GridLength(10) : new GridLength(0);
            PreviewPane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            PreviewSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Empties the preview, with a note in its place.</summary>
        private void ClearPreview(string message)
        {
            _previewRequest++;
            PreviewName.Text = string.Empty;
            PreviewImage.Source = null;
            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewText.Text = string.Empty;
            PreviewText.Visibility = Visibility.Collapsed;
            PreviewMessage.Text = message;
            PreviewMessage.Visibility = Visibility.Visible;
        }

        /// <summary>Shows the chosen file in the preview: a picture, the start of a text, or what it is.</summary>
        private async Task LoadPreviewAsync()
        {
            var node = FileList.SelectedItems.Count == 1 ? FileList.SelectedItem as ArchiveNode : null;
            if (node == null)
            {
                ClearPreview("Select a file to preview it.");
                return;
            }
            if (node.IsFolder)
            {
                ClearPreview("Folders can't be previewed.");
                return;
            }

            var ext = Path.GetExtension(node.Name);
            var isImage = ImageExtensions.Contains(ext);
            var isText = TextExtensions.Contains(ext) || string.IsNullOrEmpty(ext) && node.Size < 512 * 1024;

            ClearPreview(string.Empty);
            var request = _previewRequest;
            PreviewName.Text = node.Name;

            if (!isImage && !isText)
            {
                PreviewMessage.Text = "There's no preview for this type of file. Double-click to open it.";
                return;
            }
            if ((long)node.Size > MaxPreviewBytes)
            {
                PreviewMessage.Text = "This file is too large to preview. Double-click to open it.";
                return;
            }

            var session = _session;
            if (session == null) return;
            if (session.NeedsPassword)
            {
                PreviewMessage.Text = "This archive is password-protected. Double-click the file to enter the password.";
                return;
            }

            PreviewMessage.Text = "Loading…";
            byte[] data;
            try
            {
                data = await Task.Run(() => session.ReadFile(node, ProgressReporter.None));
            }
            catch
            {
                if (request == _previewRequest) PreviewMessage.Text = "A preview couldn't be loaded.";
                return;
            }

            if (request != _previewRequest || session != _session || data == null) return;

            if (isImage)
            {
                try
                {
                    var bitmap = new BitmapImage();
                    using (var ms = new MemoryStream(data))
                    {
                        bitmap.BeginInit();
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = ms;
                        bitmap.EndInit();
                    }
                    bitmap.Freeze();
                    PreviewImage.Source = bitmap;
                    PreviewImage.Visibility = Visibility.Visible;
                    PreviewMessage.Visibility = Visibility.Collapsed;
                }
                catch
                {
                    PreviewMessage.Text = "This image couldn't be shown.";
                }
            }
            else
            {
                PreviewText.Text = DecodeText(data, 200_000);
                PreviewText.Visibility = Visibility.Visible;
                PreviewMessage.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// The start of a file as text (UTF-8, else the Windows code page), at most `maxChars` letters.
        /// </summary>
        private static string DecodeText(byte[] data, int maxChars)
        {
            using (var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                var buffer = new char[maxChars];
                var read = reader.ReadBlock(buffer, 0, maxChars);
                var text = new string(buffer, 0, read);
                if (!reader.EndOfStream) text += "\n\n… (preview shortened)";
                return text;
            }
        }

        // ================= Drag and drop =================

        /// <summary>Shows that files can be dropped here.</summary>
        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = !_dragging && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        /// <summary>
        /// Dropped files: an archive is opened; other files are added to the open archive (or a new one).
        /// </summary>
        private async void Window_Drop(object sender, DragEventArgs e)
        {
            if (_dragging || !(e.Data.GetData(DataFormats.FileDrop) is string[] dropped) || dropped.Length == 0) return;
            var paths = dropped.ToList();
            var singleArchive = paths.Count == 1 && ArchiveEngine.CanOpen(paths[0]);

            if (_session != null && !singleArchive)
            {
                if (_session.CanModify)
                {
                    var what = paths.Count == 1 ? "\"" + Path.GetFileName(paths[0]) + "\"" : paths.Count + " items";
                    if (Dialogs.Confirm(this, $"Add {what} to {_session.DisplayName}?"))
                        await AddToArchiveAsync(paths);
                }
                else
                {
                    ShowCompress(paths);
                }
                return;
            }

            if (singleArchive) await OpenArchiveAsync(paths[0]);
            else ShowCompress(paths);
        }

        /// <summary>A press on a row: may start a drag out of the window.</summary>
        private void FileList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragStart = e.GetPosition(null);
            _pendingSingleSelect = null;
            var item = ItemsControl.ContainerFromElement(FileList, e.OriginalSource as DependencyObject) as ListViewItem;
            _dragCandidate = item != null;

            // Keep a multi-selection when the user starts dragging one of the selected items.
            if (item != null && item.IsSelected && FileList.SelectedItems.Count > 1 &&
                Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1)
            {
                _pendingSingleSelect = item;
                e.Handled = true;
            }
        }

        /// <summary>Let go without dragging: the row is chosen on its own.</summary>
        private void FileList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_pendingSingleSelect != null)
            {
                FileList.SelectedItems.Clear();
                _pendingSingleSelect.IsSelected = true;
                _pendingSingleSelect.Focus();
                _pendingSingleSelect = null;
            }
            _dragCandidate = false;
        }

        /// <summary>
        /// Moving with the button down: drags the chosen files out (extracted to a temporary folder first).
        /// </summary>
        private void FileList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragCandidate || _dragging || _session == null || e.LeftButton != MouseButtonState.Pressed) return;

            var position = e.GetPosition(null);
            if (Math.Abs(position.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(position.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            _dragCandidate = false;
            _pendingSingleSelect = null;
            var nodes = SelectedNodes();
            if (nodes.Count > 0) DragOut(nodes);
        }

        /// <summary>Extracts the selection to a temporary folder and lets Explorer copy it from there.</summary>
        private void DragOut(List<ArchiveNode> nodes)
        {
            var total = nodes.Sum(n => n.IsFolder ? n.AllFilesBelow().Sum(f => (double)f.Size) : n.Size);
            if (total > MaxDragBytes)
            {
                Dialogs.Info(this, "That's a lot of data to drag. Use \"Extract to…\" instead so you can see the progress.");
                return;
            }
            if (_session.NeedsPassword)
            {
                Dialogs.Info(this, "This archive is password-protected. Use \"Extract to…\" and enter the password.");
                return;
            }

            var indexes = new List<int>();
            foreach (var node in nodes) node.CollectIndexes(indexes);
            var temp = Paths.NewTempFolder("drag");

            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                _session.ExtractIndexes(temp, indexes, ProgressReporter.None);
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                Dialogs.Error(this, Dialogs.Describe(ex));
                return;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }

            var paths = nodes.Select(n => Paths.EntryTarget(temp, n.FullPath))
                .Where(p => p != null && (File.Exists(p) || Directory.Exists(p)))
                .ToArray();
            if (paths.Length == 0) return;

            _dragging = true;
            try
            {
                DragDrop.DoDragDrop(FileList, new DataObject(DataFormats.FileDrop, paths), DragDropEffects.Copy);
            }
            finally
            {
                _dragging = false;
            }
        }

        // ================= Updates =================

        /// <summary>Checks GitHub for a newer version in the background, and shows a note when there is one.</summary>
        private async Task CheckUpdatesAsync()
        {
            if (!Settings.CheckForUpdates) return;
            try
            {
                var info = await UpdateChecker.CheckAsync();
                if (info == null || !info.IsNewer || Settings.SkippedVersion == info.Latest.ToString()) return;
                _update = info;
                UpdateText.Text = $"KUDUPACK {info.Latest.ToString(3)} is available. You have {AppInfo.VersionText}.";
                UpdateBanner.Visibility = Visibility.Visible;
            }
            catch
            {
                // Offline or GitHub unavailable: stay quiet.
            }
        }

        /// <summary>Opens the newer version's page.</summary>
        private void DownloadUpdate_Click(object sender, RoutedEventArgs e) =>
            AppInfo.OpenUrl(_update?.Url ?? AppInfo.ReleasesUrl);

        /// <summary>Hides the note about a newer version.</summary>
        private void DismissUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_update != null) Settings.SkippedVersion = _update.Latest.ToString();
            UpdateBanner.Visibility = Visibility.Collapsed;
        }
    }
}
