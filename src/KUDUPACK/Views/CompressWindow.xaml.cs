// The "Create archive" window: what goes in, the kind of archive (or an ISO disc image and its name), how tightly it's
// packed, a password, locking it for sharing (OpenPGP or age) and where it's saved.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Kudupack.Core;

namespace Kudupack.Views
{
    public sealed class InputItem
    {
        /// <summary>A file or folder to put in the archive, with its size or count for the list.</summary>
        public InputItem(string path)
        {
            Path = path;
            Name = System.IO.Path.GetFileName(path.TrimEnd('\\'));
            if (string.IsNullOrEmpty(Name)) Name = path;
            if (Directory.Exists(path))
            {
                Detail = "Folder";
            }
            else
            {
                long size = 0;
                try { size = new FileInfo(path).Length; } catch { }
                Size = size;
                Detail = Paths.FormatSize(size);
            }
        }

        /// <summary>The file's or folder's path.</summary>
        public string Path { get; }
        /// <summary>Its name, for the list.</summary>
        public string Name { get; }
        /// <summary>Its size, or what's in a folder, for the list.</summary>
        public string Detail { get; }
        /// <summary>Its size in bytes (a folder's files added up).</summary>
        public long Size { get; }
    }

    /// <summary>A key in GnuPG's list, ticked when the archive is locked for its owner.</summary>
    public sealed class KeyItem
    {
        public KeyItem(GpgKey key, bool chosen)
        {
            Fingerprint = key.Fingerprint;
            Name = string.IsNullOrEmpty(key.UserId) ? key.ShortId : key.UserId;
            Detail = (key.Mine ? Lang.T("Your key") + "  ·  " : string.Empty) + key.ShortId +
                     (key.Expires.HasValue ? "  ·  " + Lang.T("runs out {0}", key.Expires.Value.ToLocalTime().ToShortDateString()) : string.Empty);
            Chosen = chosen;
        }

        public string Fingerprint { get; }
        public string Name { get; }
        public string Detail { get; }
        /// <summary>Ticked: the archive is locked for this key.</summary>
        public bool Chosen { get; set; }
    }

    public partial class CompressWindow : Window
    {
        /// <summary>The keys in GnuPG's list, for OpenPGP.</summary>
        private readonly ObservableCollection<KeyItem> _keys = new ObservableCollection<KeyItem>();
        /// <summary>True once GnuPG's list of keys has been read.</summary>
        private bool _keysRead;
        /// <summary>The names of the packing levels, from none to the tightest.</summary>
        private static readonly string[] LevelNames = { "Store", "Fast", "Normal", "Maximum", "Ultra" };
        /// <summary>What goes in the archive.</summary>
        private readonly ObservableCollection<InputItem> _inputs = new ObservableCollection<InputItem>();
        /// <summary>True once the person typed a name, so it isn't suggested again.</summary>
        private bool _nameEdited;
        /// <summary>True while the app itself sets the name (so it isn't taken as typed).</summary>
        private bool _settingName;
        /// <summary>True once the person typed a disc name, so it no longer follows the archive name.</summary>
        private bool _discNameEdited;
        /// <summary>True while the app itself sets the disc name.</summary>
        private bool _settingDiscName;

        /// <summary>Opens the window with the files and folders to put in the archive.</summary>
        public CompressWindow(IEnumerable<string> inputs)
        {
            InitializeComponent();
            ThemeManager.Attach(this);

            InputList.ItemsSource = _inputs;
            foreach (var path in inputs ?? Enumerable.Empty<string>()) AddInput(path);

            KeyList.ItemsSource = _keys;
            ShowAgeKey();
            AgeAlsoMe.IsChecked = File.Exists(Settings.AgeKeyFile);
            (Settings.LastLockWithPassword ? LockWithPassword : LockForPeople).IsChecked = true;
            switch (Settings.LastLock)
            {
                case LockKind.OpenPgp: LockPgp.IsChecked = true; break;
                case LockKind.Age: LockAge.IsChecked = true; break;
                default: LockNone.IsChecked = true; break;
            }

            LevelSlider.Value = Settings.LastLevel;
            SelectFormat(Settings.LastFormat);

            FolderBox.Text = DefaultFolder();
            SuggestName();
            NameBox.TextChanged += (s, e) =>
            {
                if (!_settingName) _nameEdited = true;
                SuggestDiscName();
            };
            SuggestDiscName();

            Loaded += (s, e) =>
            {
                NameBox.Focus();
                NameBox.SelectAll();
            };
        }

        private CreateFormat SelectedFormat
        {
            get
            {
                if (Format7z.IsChecked == true) return CreateFormat.SevenZip;
                if (FormatTar.IsChecked == true) return CreateFormat.Tar;
                if (FormatTgz.IsChecked == true) return CreateFormat.TarGz;
                if (FormatTbz.IsChecked == true) return CreateFormat.TarBz2;
                if (FormatTxz.IsChecked == true) return CreateFormat.TarXz;
                if (FormatIso.IsChecked == true) return CreateFormat.Iso;
                return CreateFormat.Zip;
            }
        }

        /// <summary>Chooses a kind of archive.</summary>
        private void SelectFormat(CreateFormat format)
        {
            switch (format)
            {
                case CreateFormat.SevenZip: Format7z.IsChecked = true; break;
                case CreateFormat.Tar: FormatTar.IsChecked = true; break;
                case CreateFormat.TarGz: FormatTgz.IsChecked = true; break;
                case CreateFormat.TarBz2: FormatTbz.IsChecked = true; break;
                case CreateFormat.TarXz: FormatTxz.IsChecked = true; break;
                case CreateFormat.Iso: FormatIso.IsChecked = true; break;
                default: FormatZip.IsChecked = true; break;
            }
            UpdateFormatOptions();
        }

        /// <summary>Another kind of archive chosen: the options change to suit it.</summary>
        private void Format_Checked(object sender, RoutedEventArgs e) => UpdateFormatOptions();

        /// <summary>How the archive is locked for sharing, if it is.</summary>
        private LockKind SelectedLock => LockPgp.IsChecked == true ? LockKind.OpenPgp : LockAge.IsChecked == true ? LockKind.Age : LockKind.None;

        /// <summary>The ending a locked archive gets after its own (".gpg", ".age").</summary>
        private static string LockedExtension(LockKind kind) =>
            kind == LockKind.None ? string.Empty : LockedFiles.Extensions.First(e => LockedFiles.KindOf("x" + e) == kind);

        /// <summary>Locking for sharing changed: its options follow.</summary>
        private void Lock_Checked(object sender, RoutedEventArgs e) => UpdateFormatOptions();

        /// <summary>
        /// Shows the options the chosen kind of archive has (level, password, parts) and its file ending.
        /// </summary>
        private void UpdateFormatOptions()
        {
            if (ExtensionText == null || SplitPanel == null || NameBox == null) return; // Still loading.
            var format = SelectedFormat;
            var lockKind = SelectedLock;
            var locked = lockKind != LockKind.None;
            ExtensionText.Text = ArchiveCreator.Extension(format) + LockedExtension(lockKind);
            LevelPanel.Visibility = ArchiveCreator.SupportsLevel(format) ? Visibility.Visible : Visibility.Collapsed;
            // A locked archive is locked as a whole, so it needs no password of its own, and isn't split into parts.
            PasswordPanel.Visibility = !locked && ArchiveCreator.SupportsPassword(format) ? Visibility.Visible : Visibility.Collapsed;
            NoPasswordText.Visibility = !locked && !ArchiveCreator.SupportsPassword(format) ? Visibility.Visible : Visibility.Collapsed;
            NoPasswordText.Text = format == CreateFormat.Iso
                ? Lang.T("Disc images don't have passwords. To keep one private, lock it for sharing.")
                : Lang.T("TAR formats don't support passwords.");
            DiscNamePanel.Visibility = format == CreateFormat.Iso ? Visibility.Visible : Visibility.Collapsed;
            EncryptNames.Visibility = format == CreateFormat.SevenZip ? Visibility.Visible : Visibility.Collapsed;
            SplitPanel.Visibility = !locked && ArchiveCreator.SupportsVolumes(format) ? Visibility.Visible : Visibility.Collapsed;

            LockOptions.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            var forPeople = LockForPeople.IsChecked == true;
            PgpKeysPanel.Visibility = lockKind == LockKind.OpenPgp && forPeople ? Visibility.Visible : Visibility.Collapsed;
            AgeKeysPanel.Visibility = lockKind == LockKind.Age && forPeople ? Visibility.Visible : Visibility.Collapsed;
            AgePasswordPanel.Visibility = lockKind == LockKind.Age && !forPeople ? Visibility.Visible : Visibility.Collapsed;
            AgeMyKeyRow.Visibility = AgeAlsoMe.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

            string note = null;
            if (lockKind == LockKind.OpenPgp && !Gpg.Available) note = Lang.T("GnuPG is needed for OpenPGP files, and it wasn't found. Reinstall KUDUPACK, or install Gpg4win.");
            else if (lockKind == LockKind.Age && !AgeTool.Available) note = Lang.T("age is needed for .age files, and it wasn't found. Reinstall KUDUPACK.");
            else if (lockKind == LockKind.OpenPgp && forPeople) note = Lang.T("Only the people ticked can open it, each with their own key. Your own keys are ticked so that you can open it too.");
            else if (lockKind == LockKind.OpenPgp) note = Lang.T("GnuPG asks for the password in its own window when you click Create.");
            else if (lockKind == LockKind.Age && forPeople) note = Lang.T("Only the people whose keys are listed can open it.");
            LockNote.Text = note ?? string.Empty;
            LockNote.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;

            if (lockKind == LockKind.OpenPgp && forPeople && Gpg.Available) _ = ReadKeysAsync();
        }

        /// <summary>
        /// Fills the list of people from GnuPG's list of keys (the person's own ticked), once; again after a key was added,
        /// keeping what was ticked and ticking the keys in `tick`.
        /// </summary>
        private async Task ReadKeysAsync(bool again = false, ICollection<string> tick = null)
        {
            if (_keysRead && !again) return;
            _keysRead = true;
            NoKeysText.Text = Lang.T("Reading GnuPG's list of keys…");
            NoKeysText.Visibility = Visibility.Visible;
            List<GpgKey> keys;
            string problem = null;
            try
            {
                keys = await Task.Run(() => Gpg.Keys());
            }
            catch (Exception ex)
            {
                keys = new List<GpgKey>();
                problem = Dialogs.Describe(ex);
            }
            var ticked = new HashSet<string>(_keys.Where(k => k.Chosen).Select(k => k.Fingerprint));
            _keys.Clear();
            foreach (var key in keys)
            {
                var chosen = again ? ticked.Contains(key.Fingerprint) || (tick?.Contains(key.Fingerprint) ?? false) : key.Mine;
                _keys.Add(new KeyItem(key, chosen));
            }
            NoKeysText.Text = problem ?? Lang.T("No keys yet. Add someone's key from a file (they can send you theirs), or choose With a password.");
            NoKeysText.Visibility = _keys.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Adds someone's key from a file to GnuPG's list, ticked.</summary>
        private async void AddKey_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = Lang.T("Choose a file with someone's key"),
                Filter = Lang.T("Keys") + " (*.asc;*.gpg;*.pgp;*.key;*.pub)|*.asc;*.gpg;*.pgp;*.key;*.pub|" + Lang.T("All files") + "|*.*"
            };
            if (dialog.ShowDialog(this) != true) return;
            var before = new HashSet<string>(_keys.Select(k => k.Fingerprint));
            try
            {
                var file = dialog.FileName;
                await Task.Run(() => Gpg.Import(file));
                var added = (await Task.Run(() => Gpg.Keys())).Select(k => k.Fingerprint).Where(f => !before.Contains(f)).ToList();
                await ReadKeysAsync(again: true, tick: added);
                if (added.Count == 0) Dialogs.Info(this, Lang.T("That key is already in the list, or it can't be used for locking files."));
            }
            catch (Exception ex)
            {
                Dialogs.Error(this, Dialogs.Describe(ex));
            }
        }

        /// <summary>Shows the age key file used for "also for my own key".</summary>
        private void ShowAgeKey()
        {
            var key = Settings.AgeKeyFile;
            AgeMyKeyText.Text = File.Exists(key) ? key : Lang.T("No key file chosen");
            AgeMyKeyText.ToolTip = File.Exists(key) ? key : null;
        }

        /// <summary>Chooses the person's own age key file (remembered as a path, never copied).</summary>
        private bool ChooseAgeKey()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = Lang.T("Choose your age key file"),
                Filter = Lang.T("All files") + "|*.*"
            };
            if (dialog.ShowDialog(this) != true) return false;
            Settings.AgeKeyFile = dialog.FileName;
            ShowAgeKey();
            return true;
        }

        private void ChooseAgeKey_Click(object sender, RoutedEventArgs e) => ChooseAgeKey();

        /// <summary>"Also for my own key": a key file is needed for it.</summary>
        private void AgeAlsoMe_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            if (AgeAlsoMe.IsChecked == true && !File.Exists(Settings.AgeKeyFile) && !ChooseAgeKey()) AgeAlsoMe.IsChecked = false;
            UpdateFormatOptions();
        }

        /// <summary>Fills the disc name from the archive name, until the person types one.</summary>
        private void SuggestDiscName()
        {
            if (_discNameEdited || DiscNameBox == null) return;
            _settingDiscName = true;
            DiscNameBox.Text = IsoMaker.DiscName(NameBox.Text);
            _settingDiscName = false;
        }

        /// <summary>A disc name typed: it stays (emptied, it follows the archive name again).</summary>
        private void DiscNameBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_settingDiscName) return;
            _discNameEdited = DiscNameBox.Text.Trim().Length > 0;
        }

        /// <summary>Shows the disc name as it will be on the disc (characters discs don't allow become "_").</summary>
        private void DiscNameBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!_discNameEdited)
            {
                SuggestDiscName();
                return;
            }
            var fitted = IsoMaker.DiscName(DiscNameBox.Text);
            if (fitted == DiscNameBox.Text) return;
            _settingDiscName = true;
            DiscNameBox.Text = fitted;
            _settingDiscName = false;
        }

        /// <summary>Shows the name of the packing level chosen.</summary>
        private void LevelSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (LevelName != null) LevelName.Text = LevelNames[(int)Math.Round(LevelSlider.Value)];
        }

        private long SelectedVolumeSize
        {
            get
            {
                const long mb = 1024L * 1024;
                if (Split100.IsChecked == true) return 100 * mb;
                if (Split700.IsChecked == true) return 700 * mb;
                if (Split4G.IsChecked == true) return 4095 * mb; // Just under the FAT32 file size limit.
                return 0;
            }
        }

        // ---------- Inputs ----------

        /// <summary>Adds a file or folder to put in (once).</summary>
        private void AddInput(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!File.Exists(path) && !Directory.Exists(path)) return;
            if (_inputs.Any(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase))) return;
            _inputs.Add(new InputItem(path));
            RefreshInputs();
        }

        /// <summary>Shows what goes in, with a count and the total size.</summary>
        private void RefreshInputs()
        {
            NoInputsText.Visibility = _inputs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var files = _inputs.Count(i => i.Detail != "Folder");
            var folders = _inputs.Count - files;
            var size = _inputs.Sum(i => i.Size);
            InputSummary.Text = _inputs.Count == 0
                ? string.Empty
                : Lang.T("{0} file(s), {1} folder(s)", files, folders) + (files > 0 ? " · " + Lang.T("{0} in files", Paths.FormatSize(size)) : string.Empty);
            if (!_nameEdited) SuggestName();
        }

        /// <summary>Suggests a name for the archive: the file's or folder's name, or the folder they're in.</summary>
        private void SuggestName()
        {
            string name;
            if (_inputs.Count == 1)
            {
                var item = _inputs[0];
                name = Directory.Exists(item.Path) ? item.Name : Path.GetFileNameWithoutExtension(item.Name);
            }
            else if (_inputs.Count > 1)
            {
                var parent = Path.GetDirectoryName(_inputs[0].Path.TrimEnd('\\'));
                name = string.IsNullOrEmpty(parent) ? "archive" : Path.GetFileName(parent);
            }
            else
            {
                name = "archive";
            }

            if (string.IsNullOrWhiteSpace(name)) name = "archive";
            _settingName = true;
            NameBox.Text = name;
            _settingName = false;
        }

        /// <summary>Where the archive goes unless another place is chosen: beside what goes in it.</summary>
        private string DefaultFolder()
        {
            var first = _inputs.FirstOrDefault()?.Path;
            var parent = first == null ? null : Path.GetDirectoryName(first.TrimEnd('\\'));
            return !string.IsNullOrEmpty(parent) && Paths.IsWritable(parent) ? parent : Paths.Desktop;
        }

        /// <summary>Adds files chosen in a dialog.</summary>
        private void AddFiles_Click(object sender, RoutedEventArgs e)
        {
            var files = Dialogs.PickFiles(this, "Choose files to add");
            var wasEmpty = _inputs.Count == 0;
            foreach (var f in files) AddInput(f);
            if (wasEmpty && _inputs.Count > 0) FolderBox.Text = DefaultFolder();
        }

        /// <summary>Adds a folder chosen in a dialog.</summary>
        private void AddFolder_Click(object sender, RoutedEventArgs e)
        {
            var folder = Dialogs.PickFolder(this, "Choose a folder to add");
            if (folder == null) return;
            var wasEmpty = _inputs.Count == 0;
            AddInput(folder);
            if (wasEmpty && _inputs.Count > 0) FolderBox.Text = DefaultFolder();
        }

        /// <summary>Takes the chosen files and folders off the list.</summary>
        private void RemoveInput_Click(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is string path)) return;
            var item = _inputs.FirstOrDefault(i => i.Path == path);
            if (item != null) _inputs.Remove(item);
            RefreshInputs();
        }

        /// <summary>Shows that files can be dropped here.</summary>
        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        /// <summary>Files and folders dropped here go in the archive.</summary>
        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!(e.Data.GetData(DataFormats.FileDrop) is string[] dropped)) return;
            var wasEmpty = _inputs.Count == 0;
            foreach (var p in dropped) AddInput(p);
            if (wasEmpty && _inputs.Count > 0) FolderBox.Text = DefaultFolder();
        }

        /// <summary>Chooses where to save the archive.</summary>
        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            var folder = Dialogs.PickFolder(this, "Save the archive in:", FolderBox.Text);
            if (folder != null) FolderBox.Text = folder;
        }

        // ---------- Create ----------

        /// <summary>Makes the archive, asking first when a file of that name is already there.</summary>
        private void Create_Click(object sender, RoutedEventArgs e)
        {
            if (_inputs.Count == 0)
            {
                Dialogs.Info(this, "Add at least one file or folder first.");
                return;
            }

            var name = (NameBox.Text ?? string.Empty).Trim();
            var format = SelectedFormat;
            var extension = ArchiveCreator.Extension(format);
            var lockKind = SelectedLock;
            var lockExtension = LockedExtension(lockKind);
            if (lockExtension.Length > 0 && name.EndsWith(lockExtension, StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - lockExtension.Length);
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - extension.Length);
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                Dialogs.Info(this, "Please enter a valid archive name. It can't contain \\ / : * ? \" < > |");
                NameBox.Focus();
                return;
            }

            var folder = (FolderBox.Text ?? string.Empty).Trim();
            if (folder.Length == 0 || !Path.IsPathRooted(folder))
            {
                Dialogs.Info(this, "Please choose a folder to save the archive in.");
                return;
            }

            var password = string.Empty;
            if (ArchiveCreator.SupportsPassword(format) && PasswordInput.Password.Length > 0)
            {
                if (PasswordInput.Password != PasswordRepeat.Password)
                {
                    Dialogs.Info(this, "The two passwords don't match.");
                    PasswordRepeat.Focus();
                    return;
                }
                password = PasswordInput.Password;
            }

            // Locking for sharing: who (or which password) it's locked for.
            var withPassword = LockWithPassword.IsChecked == true;
            List<string> fingerprints = null, ageRecipients = null;
            string agePassword = null, ageMyKey = null;
            if (lockKind == LockKind.OpenPgp)
            {
                if (!Gpg.Available)
                {
                    Dialogs.Info(this, Lang.T("GnuPG is needed for OpenPGP files, and it wasn't found. Reinstall KUDUPACK, or install Gpg4win."));
                    return;
                }
                if (!withPassword)
                {
                    fingerprints = _keys.Where(k => k.Chosen).Select(k => k.Fingerprint).ToList();
                    if (fingerprints.Count == 0)
                    {
                        Dialogs.Info(this, Lang.T("Tick at least one person to lock it for, or choose With a password."));
                        return;
                    }
                }
            }
            else if (lockKind == LockKind.Age)
            {
                if (!AgeTool.Available)
                {
                    Dialogs.Info(this, Lang.T("age is needed for .age files, and it wasn't found. Reinstall KUDUPACK."));
                    return;
                }
                if (withPassword)
                {
                    if (AgePassword.Password.Length == 0)
                    {
                        Dialogs.Info(this, Lang.T("Type a password to lock it with."));
                        AgePassword.Focus();
                        return;
                    }
                    if (AgePassword.Password != AgePasswordRepeat.Password)
                    {
                        Dialogs.Info(this, "The two passwords don't match.");
                        AgePasswordRepeat.Focus();
                        return;
                    }
                    agePassword = AgePassword.Password;
                }
                else
                {
                    try
                    {
                        ageRecipients = AgeTool.Recipients(AgeRecipients.Text);
                    }
                    catch (UnlockException ex)
                    {
                        Dialogs.Info(this, ex.Message);
                        AgeRecipients.Focus();
                        return;
                    }
                    if (AgeAlsoMe.IsChecked == true)
                    {
                        ageMyKey = Settings.AgeKeyFile;
                        if (!File.Exists(ageMyKey))
                        {
                            Dialogs.Info(this, Lang.T("Choose your key file, or untick \"Also for my own key\"."));
                            return;
                        }
                    }
                    if (ageRecipients.Count == 0 && ageMyKey == null)
                    {
                        Dialogs.Info(this, Lang.T("Add at least one person's public key, or choose your key file."));
                        AgeRecipients.Focus();
                        return;
                    }
                }
            }

            var output = Path.Combine(folder, name + extension + lockExtension);
            var volumeSize = lockKind == LockKind.None && ArchiveCreator.SupportsVolumes(format) ? SelectedVolumeSize : 0;

            if (_inputs.Any(i => string.Equals(i.Path, output, StringComparison.OrdinalIgnoreCase)))
            {
                Dialogs.Info(this, "The archive can't have the same name as one of the files being added.");
                return;
            }

            if (File.Exists(output) || (volumeSize > 0 && File.Exists(output + ".001")))
            {
                if (!Dialogs.Confirm(this, $"{Path.GetFileName(output)} already exists. Replace it?")) return;
                try
                {
                    if (File.Exists(output)) File.Delete(output);
                    if (File.Exists(output + ".001")) File.Delete(output + ".001");
                }
                catch (Exception ex)
                {
                    Dialogs.Error(this, Dialogs.Describe(ex));
                    return;
                }
            }

            // A locked archive is made in a temporary folder first, then locked into its place (the plain copy removed).
            var temp = lockKind == LockKind.None ? null : Paths.NewTempFolder("locking");
            var options = new CreateOptions
            {
                OutputPath = temp == null ? output : Path.Combine(temp, name + extension),
                Format = format,
                Level = (int)Math.Round(LevelSlider.Value),
                Password = temp == null ? password : string.Empty,
                EncryptNames = format == CreateFormat.SevenZip && EncryptNames.IsChecked == true,
                VolumeSize = volumeSize,
                DiscName = IsoMaker.DiscName(_discNameEdited ? DiscNameBox.Text : name)
            };
            options.Inputs.AddRange(_inputs.Select(i => i.Path));

            Settings.LastFormat = format;
            Settings.LastLevel = options.Level;
            Settings.LastLock = lockKind;
            if (lockKind != LockKind.None) Settings.LastLockWithPassword = withPassword;

            OperationResult result;
            try
            {
                result = ProgressWindow.Run(this, "Creating " + Path.GetFileName(output), "Collecting files…", r =>
                {
                    ArchiveCreator.Create(options, r);
                    if (lockKind == LockKind.None) return;
                    r.Token.ThrowIfCancellationRequested();
                    r.Status(lockKind == LockKind.OpenPgp && withPassword
                        ? Lang.T("Locking… Type the password in GnuPG's window.")
                        : Lang.T("Locking…"));
                    if (lockKind == LockKind.OpenPgp)
                        Gpg.Encrypt(options.OutputPath, output, fingerprints, alreadyPacked: format != CreateFormat.Tar && format != CreateFormat.Iso, r.Token);
                    else
                        AgeTool.Encrypt(options.OutputPath, output, agePassword, ageRecipients, ageMyKey, r.Token);
                });
            }
            finally
            {
                if (temp != null) Paths.TryDeleteFolder(temp);
            }

            if (result.Outcome == OperationOutcome.Failed)
            {
                Dialogs.Error(this, Dialogs.Describe(result.Error));
                return;
            }
            if (!result.Ok) return;

            if (options.UdfOnly)
                Dialogs.Info(this, Lang.T("A file in it is 4 GB or bigger, or names or folders go deeper than older discs allow, so the disc image was made in the newer disc format (UDF) only. Windows 10 and 11, Mac, Linux and virtual machines open it; very old systems, some TVs and car stereos may not."));

            var created = File.Exists(output) ? output : output + ".001";
            Operations.ShowInFolder(created);
            Close();
        }
    }
}
