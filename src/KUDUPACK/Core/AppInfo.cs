// Facts about the app: its name, version, where it's installed and its GitHub pages; and opening web pages safely.
using System;
using System.Diagnostics;
using System.Reflection;

namespace Kudupack.Core
{
    public static class AppInfo
    {
        /// <summary>The app's name, as shown in windows and the installer.</summary>
        public const string Name = "KUDUPACK";
        /// <summary>The author's name, shown in About.</summary>
        public const string Author = "Azeem";
        /// <summary>The GitHub account the app lives in.</summary>
        public const string RepoOwner = "azeembukhariprivate";
        /// <summary>The app's repository name on GitHub.</summary>
        public const string RepoName = "KUDUPACK";
        /// <summary>
        /// What a new portable copy doesn't bring from this PC (Core/Portable.cs). KUDUPACK keeps no files of its own,
        /// only settings, so there is nothing to leave out.
        /// </summary>
        public static readonly string[] PortableLeaveOut = { };

        /// <summary>The app's page on GitHub.</summary>
        public static string RepoUrl => $"https://github.com/{RepoOwner}/{RepoName}";
        /// <summary>The app's Releases page on GitHub, where new versions are published.</summary>
        public static string ReleasesUrl => RepoUrl + "/releases";

        public static Version Version
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
            }
        }

        /// <summary>The version as three numbers, such as "1.1.1".</summary>
        public static string VersionText => Version.ToString(3);

        public static string ExePath
        {
            get
            {
                try { return Process.GetCurrentProcess().MainModule.FileName; }
                catch { return Assembly.GetExecutingAssembly().Location; }
            }
        }

        /// <summary>Opens a web page in the default browser. Only http and https links are opened, never files or programs.</summary>
        public static void OpenUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch { /* no browser available */ }
        }
    }
}
