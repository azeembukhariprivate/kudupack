// A small window with a progress bar and Cancel, while work is done in the background.
using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Kudupack.Core;

namespace Kudupack.Views
{
    /// <summary>How the work ended: done, cancelled, or failed.</summary>
    public enum OperationOutcome { Done, Cancelled, Failed }

    public sealed class OperationResult
    {
        /// <summary>How the work ended.</summary>
        public OperationOutcome Outcome { get; set; }
        /// <summary>What went wrong, when it failed.</summary>
        public Exception Error { get; set; }
        /// <summary>True when the work was done.</summary>
        public bool Ok => Outcome == OperationOutcome.Done;
    }

    /// <summary>Runs work on a background thread while showing progress and a Cancel button.</summary>
    public partial class ProgressWindow : Window
    {
        /// <summary>The work to do in the background.</summary>
        private readonly Action<ProgressReporter> _work;
        /// <summary>Set by Cancel.</summary>
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        /// <summary>True once the work has ended (the window may then close).</summary>
        private bool _finished;

        /// <summary>Sets the window up with a title, a first line of status and the work.</summary>
        private ProgressWindow(string title, string status, Action<ProgressReporter> work)
        {
            InitializeComponent();
            ThemeManager.Attach(this);
            _work = work;
            TitleText.Text = title;
            StatusText.Text = status;
            Title = title + " - KUDUPACK";
            Loaded += async (s, e) => await RunAsync();
        }

        /// <summary>How the work ended (cancelled until it's done).</summary>
        public OperationResult Result { get; private set; } = new OperationResult { Outcome = OperationOutcome.Cancelled };

        /// <summary>Does some work in the background with this window showing. Returns how it ended.</summary>
        public static OperationResult Run(Window owner, string title, string status, Action<ProgressReporter> work)
        {
            var window = new ProgressWindow(title, status, work);
            if (owner != null && owner.IsVisible) window.Owner = owner;
            else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.ShowDialog();
            return window.Result;
        }

        /// <summary>Runs the work, reports its progress, and closes the window when it ends.</summary>
        private async Task RunAsync()
        {
            var percent = new Progress<int>(p =>
            {
                Bar.IsIndeterminate = false;
                Bar.Value = p;
                PercentText.Text = p + "%";
            });
            var status = new Progress<string>(text => StatusText.Text = text);
            var reporter = new ProgressReporter(percent, status, _cts.Token, AskPassword, AskOverwrite);

            try
            {
                await Task.Run(() => _work(reporter));
                Result = _cts.IsCancellationRequested
                    ? new OperationResult { Outcome = OperationOutcome.Cancelled }
                    : new OperationResult { Outcome = OperationOutcome.Done };
            }
            catch (OperationCanceledException)
            {
                Result = new OperationResult { Outcome = OperationOutcome.Cancelled };
            }
            catch (Exception ex)
            {
                Result = new OperationResult { Outcome = OperationOutcome.Failed, Error = ex };
            }
            finally
            {
                _finished = true;
                Close();
            }
        }

        /// <summary>Called from the background thread; shows the password box on the UI thread.</summary>
        private string AskPassword(string message)
        {
            return Dispatcher.Invoke(() => PasswordWindow.Ask(this, message));
        }

        /// <summary>Called from the background thread; asks about existing files on the UI thread.</summary>
        private OverwriteChoice AskOverwrite(OverwriteQuestion question)
        {
            return Dispatcher.Invoke(() => OverwriteWindow.Ask(this, question));
        }

        /// <summary>Asks the work to stop.</summary>
        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            _cts.Cancel();
            CancelButton.IsEnabled = false;
            StatusText.Text = "Stopping…";
        }

        /// <summary>Closing the window while working asks the work to stop first.</summary>
        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_finished)
            {
                // Wait for the work to stop cleanly before closing.
                e.Cancel = true;
                Cancel_Click(this, null);
            }
            base.OnClosing(e);
        }
    }
}
