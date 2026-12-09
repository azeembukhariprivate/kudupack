// Where KUDUPACK starts: commands for scripts run first, with no window (Core/Commands.cs); anything else opens the app.
using System;
using Kudupack.Core;

namespace Kudupack
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (Commands.IsScript(args)) return Commands.Run(args);
            var app = new App();
            app.InitializeComponent();
            return app.Run();
        }
    }
}
