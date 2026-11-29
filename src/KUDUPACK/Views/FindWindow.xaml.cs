// Find in archives: a folder (and its subfolders) chosen, a name typed, and every archive there read with 7-Zip to list
// the files inside whose names match. A double-click opens the archive at the file's folder in the main window.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Kudupack.Core;

namespace Kudupack.Views
{
    public partial class FindWindow : Window
    {
        /// <summary>Opens an archive at a folder inside it (the main window does it).</summary>
        private readonly Func<string, string, Task> _open;
        /// <summary>The folder looked in.</summary>
        private string _folder;
        /// <summary>Stops the search (null when none is going on).</summary>
        private CancellationTokenSource _searching;

        /// <summary>The last search's result (for checks).</summary>
        public ArchiveSearchResult Found { get; private set; }

        /// <summary>Makes the window; <paramref name="open"/> opens an archive at a folder inside it.</summary>
        public FindWindow(Func<string, string, Task> open, string folder = null)
        {
            InitializeComponent();
            ThemeManager.Attach(this);
            _open = open;
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder)) SetFolder(folder);
            Loaded += (s, e) => NameBox.Focus();
            Closing += (s, e) => _searching?.Cancel();
        }

        /// <summary>Looks in this folder.</summary>
        public void SetFolder(string folder)
        {
            _folder = folder;
            FolderText.Text = folder;
            FolderText.ToolTip = folder;
        }

        private void ChooseFolder_Click(object sender, RoutedEventArgs e)
        {
            var folder = Dialogs.PickFolder(this, Lang.T("Choose the folder with the archives"), _folder);
            if (folder != null) SetFolder(folder);
        }

        private async void Find_Click(object sender, RoutedEventArgs e) => await FindAsync();

        private async void NameBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) await FindAsync();
        }

        private void Stop_Click(object sender, RoutedEventArgs e) => _searching?.Cancel();

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        /// <summary>Looks inside the folder's archives for the name typed, in the background.</summary>
        public async Task<ArchiveSearchResult> FindAsync(string typed = null)
        {
            if (_searching != null) return null;
            if (typed != null) NameBox.Text = typed;
            typed = NameBox.Text.Trim();
            if (string.IsNullOrEmpty(_folder) || !Directory.Exists(_folder))
            {
                Status.Text = Lang.T("Choose the folder with the archives first.");
                return null;
            }
            if (typed.Length == 0)
            {
                Status.Text = Lang.T("Type part of the file's name first.");
                NameBox.Focus();
                return null;
            }
            var folder = _folder;
            var subfolders = Subfolders.IsChecked == true;
            var cancel = _searching = new CancellationTokenSource();
            FindButton.Visibility = Visibility.Collapsed;
            StopButton.Visibility = Visibility.Visible;
            Bar.Visibility = Visibility.Visible;
            Bar.Value = 0;
            Results.ItemsSource = null;
            Status.Text = Lang.T("Looking for archives…");
            try
            {
                var result = await Task.Run(() =>
                {
                    var archives = ArchiveSearch.ArchivesIn(folder, subfolders, cancel.Token);
                    return ArchiveSearch.Search(archives, typed, (done, total) => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_searching != cancel) return;
                        Bar.Value = total == 0 ? 1 : (double)done / total;
                        Status.Text = Lang.T("Looking inside archives… {0} of {1}", done.ToString("N0"), total.ToString("N0"));
                    })), cancel.Token);
                });
                Found = result;
                Results.ItemsSource = result.Hits;
                var text = result.Archives == 0 && result.Skipped.Count == 0
                    ? Lang.T("There are no archives in this folder.")
                    : result.Hits.Count == 0
                        ? Lang.T("Nothing called \"{0}\" in {1}.", typed, Count(result.Archives, "archive"))
                        : Lang.T("Found {0} in {1}. Double-click one to open its archive there.", Count(result.Hits.Count, "file"),
                            Count(result.Hits.Select(h => h.Archive).Distinct().Count(), "archive"));
                if (result.Skipped.Count > 0)
                    text += " " + Lang.T("{0} couldn't be read (their list of files needs a password, or they're damaged).", Count(result.Skipped.Count, "archive"));
                Status.Text = text;
                Status.ToolTip = result.Skipped.Count > 0 ? string.Join("\n", result.Skipped.Take(20)) : null;
                return result;
            }
            catch (OperationCanceledException)
            {
                Status.Text = Lang.T("Stopped.");
                return null;
            }
            finally
            {
                if (_searching == cancel) _searching = null;
                FindButton.Visibility = Visibility.Visible;
                StopButton.Visibility = Visibility.Collapsed;
                Bar.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>"1 archive", "3 files", in the language in use.</summary>
        private static string Count(int n, string word) => Lang.T("{0} " + (n == 1 ? word : word + "s"), n.ToString("N0"));

        private async void Results_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (Results.SelectedItem is ArchiveHit hit) await OpenHit(hit);
        }

        /// <summary>Opens a found file's archive at the folder it's in, and closes this window.</summary>
        public async Task OpenHit(ArchiveHit hit)
        {
            Close();
            await _open(hit.Archive, hit.FolderInside);
        }
    }
}
