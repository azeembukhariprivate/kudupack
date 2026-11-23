// Settings: the theme, the language, extracting choices, the right-click menu and opening archives by double-click.
using System;
using System.Windows;
using Kudupack.Core;

namespace Kudupack.Views
{
    public partial class SettingsWindow : Window
    {
        /// <summary>True while the window fills itself in (so changes aren't saved yet).</summary>
        private bool _loading = true;

        /// <summary>Shows the settings as they are.</summary>
        public SettingsWindow()
        {
            InitializeComponent();
            ThemeManager.Attach(this);
            LangUi.FillPicker(LanguageChips, LanguageNote);

            switch (Settings.Theme)
            {
                case ThemeMode.Light: ThemeLight.IsChecked = true; break;
                case ThemeMode.Dark: ThemeDark.IsChecked = true; break;
                default: ThemeSystem.IsChecked = true; break;
            }

            OpenFolder.IsChecked = Settings.OpenFolderAfterExtract;
            DeleteArchive.IsChecked = Settings.DeleteAfterExtract;
            CheckUpdates.IsChecked = Settings.CheckForUpdates;
            ContextMenuBox.IsChecked = ShellIntegration.IsContextMenuEnabled;
            Associate.IsChecked = ShellIntegration.IsAssociated;
            _loading = false;
        }

        /// <summary>Another theme chosen: applied at once.</summary>
        private void Theme_Checked(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            var mode = ThemeDark.IsChecked == true ? ThemeMode.Dark
                : ThemeLight.IsChecked == true ? ThemeMode.Light
                : ThemeMode.System;
            Settings.Theme = mode;
            ThemeManager.Apply(mode);
        }

        /// <summary>An option ticked or unticked: kept.</summary>
        private void Option_Click(object sender, RoutedEventArgs e)
        {
            Settings.OpenFolderAfterExtract = OpenFolder.IsChecked == true;
            Settings.DeleteAfterExtract = DeleteArchive.IsChecked == true;
            Settings.CheckForUpdates = CheckUpdates.IsChecked == true;
        }

        /// <summary>Adds or removes the right-click menu items.</summary>
        private void ContextMenu_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ShellIntegration.SetContextMenu(ContextMenuBox.IsChecked == true);
            }
            catch (Exception ex)
            {
                Dialogs.Error(this, Dialogs.Describe(ex));
                ContextMenuBox.IsChecked = ShellIntegration.IsContextMenuEnabled;
            }
        }

        /// <summary>Sets KUDUPACK up to open archives by double-click, or stops it.</summary>
        private void Associate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ShellIntegration.SetAssociations(Associate.IsChecked == true);
            }
            catch (Exception ex)
            {
                Dialogs.Error(this, Dialogs.Describe(ex));
                Associate.IsChecked = ShellIntegration.IsAssociated;
            }
        }

        /// <summary>Opens Windows' page for choosing which programs open which files.</summary>
        private void DefaultApps_Click(object sender, RoutedEventArgs e) => ShellIntegration.OpenDefaultAppsSettings();

        /// <summary>Closes the window.</summary>
        private void Done_Click(object sender, RoutedEventArgs e) => Close();
    }
}
