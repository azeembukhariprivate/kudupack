// The app's start: reads the command line (open an archive, extract from Explorer's menu, set up the menu), applies the
// theme and language, and catches errors nobody expected.
using System;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Kudupack.Core;
using Kudupack.Views;

namespace Kudupack
{
    public partial class App : Application
    {
        /// <summary>
        /// Starts KUDUPACK: does a set-up or right-click job without a window when asked to, otherwise opens the main
        /// window.
        /// </summary>
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Portable.Start(); // a portable copy keeps its settings next to itself
            DispatcherUnhandledException += OnUnhandledException;
            // An error behind the window can't be recovered from: say so, instead of just vanishing.
            AppDomain.CurrentDomain.UnhandledException += (s, x) =>
            {
                if (!x.IsTerminating) return;
                try
                {
                    MessageBox.Show(Lang.T("KUDUPACK ran into a problem it couldn't get past, and has to close.\n\n{0}", (x.ExceptionObject as Exception)?.Message),
                        "KUDUPACK", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                catch (Exception) { /* nothing more can be done */ }
            };
            EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Button), FrameworkElement.LoadedEvent, new RoutedEventHandler(NameButton));

            LangUi.Start(); // KUDUPACK in the chosen language

            var cmd = CommandLine.Parse(e.Args);

            // Installer / uninstaller hooks. No window is shown.
            if (cmd.IsSetupOnly)
            {
                if (cmd.Has("unregister")) ShellIntegration.RemoveAll();
                if (cmd.Has("register-shell")) ShellIntegration.SetContextMenu(true);
                if (cmd.Has("register-assoc")) ShellIntegration.SetAssociations(true);
                Shutdown();
                return;
            }

            ThemeManager.Apply(Settings.Theme);
            ThemeManager.WatchSystem();
            Paths.CleanOldTemp();

            try
            {
                ArchiveEngine.Init();
            }
            catch (Exception ex)
            {
                Dialogs.Error(null, ex.Message);
                Shutdown();
                return;
            }

            if (cmd.Has("extract-here") || cmd.Has("extract-folder"))
            {
                var archives = cmd.Paths.Where(ArchiveEngine.LooksLikeArchive).ToList();
                if (archives.Count > 0)
                    Operations.ExtractArchives(null, archives, intoOwnFolder: cmd.Has("extract-folder"));
                Shutdown();
                return;
            }

            if (cmd.Has("add"))
            {
                var all = AddCollector.Collect(cmd.Paths);
                if (all != null && all.Count > 0)
                {
                    var window = new CompressWindow(all) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
                    window.ShowDialog();
                }
                Shutdown();
                return;
            }

            ShellIntegration.Refresh();

            var main = new Views.MainWindow(cmd.Paths.FirstOrDefault());
            MainWindow = main;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            main.Show();
        }

        /// <summary>
        /// Screen readers can't read a name from a button whose content is an icon and text in a panel, so each button
        /// without one is named after the text it shows (or its tooltip, for icon-only buttons).
        /// </summary>
        private static void NameButton(object sender, RoutedEventArgs e)
        {
            var button = (System.Windows.Controls.Button)sender;
            if (!string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(button)) || button.Content is string) return;
            var text = button.Content is DependencyObject content
                ? string.Join(" ", Texts(content).Where(t => !string.IsNullOrWhiteSpace(t)))
                : string.Empty;
            if (string.IsNullOrWhiteSpace(text)) text = button.ToolTip as string;
            if (!string.IsNullOrWhiteSpace(text)) System.Windows.Automation.AutomationProperties.SetName(button, text.Trim());
        }

        /// <summary>
        /// Every piece of text in a window and the parts inside it (for the self-check of languages).
        /// </summary>
        private static System.Collections.Generic.IEnumerable<string> Texts(DependencyObject root)
        {
            if (root is System.Windows.Controls.TextBlock tb) yield return tb.Text;
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach (var t in Texts(child)) yield return t;
        }

        /// <summary>An error nobody expected: told in plain words instead of the app just closing.</summary>
        private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Dialogs.Error(MainWindow?.IsVisible == true ? MainWindow : null,
                "Something went wrong:\n\n" + e.Exception.Message);
            e.Handled = true;
        }
    }
}
