// The question when files are already where an archive is being extracted: replace them, keep both, or leave them out.
using System.IO;
using System.Linq;
using System.Windows;
using Kudupack.Core;

namespace Kudupack.Views
{
    /// <summary>Asks what to do when extracted files would land on files that are already there.</summary>
    public partial class OverwriteWindow : Window
    {
        /// <summary>The answer (Cancel if the window is closed).</summary>
        private OverwriteChoice _choice = OverwriteChoice.Cancel;

        /// <summary>Shows the files already there.</summary>
        private OverwriteWindow(OverwriteQuestion question)
        {
            InitializeComponent();
            ThemeManager.Attach(this);

            var count = question.Names.Count;
            var folder = Path.GetFileName(question.Folder.TrimEnd('\\'));
            if (string.IsNullOrEmpty(folder)) folder = question.Folder;
            HeadingText.Text = count == 1 ? Lang.T("A file with this name is already there") : Lang.T("{0} files with these names are already there", count);
            MessageText.Text = Lang.T(count == 1 ? "It's in \"{0}\". What should KUDUPACK do?" : "They're in \"{0}\". What should KUDUPACK do?", folder);
            NamesText.Text = string.Join("\n", question.Names.Take(6)) + (count > 6 ? "\n" + Lang.T("…and {0} more", count - 6) : string.Empty);
            if (count > 1)
            {
                SkipButton.Content = "Skip them";
                ReplaceButton.Content = "Replace them";
            }
            else
            {
                SkipButton.Content = "Skip it";
                ReplaceButton.Content = "Replace it";
            }
        }

        /// <summary>Asks what to do about files already there. Returns the answer.</summary>
        public static OverwriteChoice Ask(Window owner, OverwriteQuestion question)
        {
            var window = new OverwriteWindow(question);
            if (owner != null && owner.IsVisible) window.Owner = owner;
            else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.ShowDialog();
            return window._choice;
        }

        /// <summary>Keeps the answer and closes the window.</summary>
        private void Choose(OverwriteChoice choice)
        {
            _choice = choice;
            DialogResult = true;
        }

        /// <summary>Leave the files already there as they are.</summary>
        private void Skip_Click(object sender, RoutedEventArgs e) => Choose(OverwriteChoice.Skip);
        /// <summary>Replace the files already there.</summary>
        private void Replace_Click(object sender, RoutedEventArgs e) => Choose(OverwriteChoice.Replace);
        /// <summary>Keep both: the new files get a new name.</summary>
        private void Keep_Click(object sender, RoutedEventArgs e) => Choose(OverwriteChoice.KeepBoth);
    }
}
