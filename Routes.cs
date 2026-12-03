using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace Hearthroom {
    internal static class Routes {
        
        sealed class Manifest { public Line[] routes { get; set; } }
        sealed class Line { public string host { get; set; } }
        internal static readonly string[] Hosts = JsonSerializer.Deserialize<Manifest>(Resource("routes.json")).routes.Select(line => line.host).ToArray();
        internal static readonly string Bridge = (Resource("theme.js") + "\n" + Resource("browser.js")).Replace("__HEARTHROOM_LINES__", JsonSerializer.Serialize(Hosts));
        internal static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hearthroom", "Desktop");

        static string Resource(string name) {
            using (var reader = new StreamReader(typeof(Routes).Assembly.GetManifestResourceStream(name))) return reader.ReadToEnd();
        }

        internal static string Root(Uri address) {
            if (address == null || address.Scheme != "https" || !address.IsDefaultPort) return null;
            return Hosts.FirstOrDefault(host => address.Host == host || address.Host == "play." + host || address.Host == "www." + host);
        }

        internal static string ReturnPath(Uri address) {
            string path = address.PathAndQuery + address.Fragment;
            if (address.Host.StartsWith("play.", StringComparison.Ordinal)) {
                var card = Regex.Match(address.AbsolutePath, @"^/([0-9]+)/?$");
                return card.Success ? "/play/" + card.Groups[1].Value + address.Query + address.Fragment : "/";
            }
            return path.StartsWith("//") || IsAuth(address) ? "/" : path;
        }

        internal static bool IsAuth(Uri uri) => Regex.IsMatch(uri.AbsolutePath, @"/(?:auth|login|oauth)(?:/|$)", RegexOptions.IgnoreCase);
        internal static bool IsRouteHandoff(Uri uri) => uri.AbsolutePath.Contains("/auth/route/", StringComparison.Ordinal);
        internal static string CardNumber(Uri uri) {
            if (Root(uri) == null) return null;
            var match = Regex.Match(uri.AbsolutePath, uri.Host.StartsWith("play.") ? @"^/(\d+)/?$" : @"/(?:play|cards)/(\d+)/?$");
            return match.Success ? match.Groups[1].Value : null;
        }
        internal static bool IsPlay(Uri uri) => Root(uri) != null && (uri.Host.StartsWith("play.") || uri.AbsolutePath.Contains("/play/"));
        internal static bool IsBrowsePage(Uri uri) => Root(uri) != null && Regex.IsMatch(uri.AbsolutePath,
            @"^/(?:(?:zh-Hans|zh-Hant|en|ja|ko)(?:/|$))?(?:cards/[\w-]+/?|search/?)?$");
        internal static bool IsStage(Uri source, Uri page) {
            var root = Root(page);
            return root != null && IsPlay(page) && source.Scheme == "https" && source.IsDefaultPort && source.AbsolutePath.TrimEnd('/') == "/sandbox"
                && Regex.IsMatch(source.Host, @"^c[a-z0-9-]+\." + Regex.Escape(root) + "$");
        }
        internal static string Label(string host) => "线路" + "一二三四"[Array.IndexOf(Hosts, host)];
        internal static Uri Home(string host) => new Uri("https://" + host + "/zh-Hans/");
    }

    internal sealed partial class Preferences {
        public System.Collections.Generic.Dictionary<string,System.Collections.Generic.List<FolderRecord>> FolderSets { get; set; } = new();
        public System.Collections.Generic.List<WorkspaceRecord> Workspaces { get; set; } = new();
        public string StartWorkspace { get; set; }
        public bool Compact { get; set; }
        public double Width { get; set; } = 220;
        public string Host { get; set; } = Routes.Hosts[0];
        public int WindowWidth { get; set; } = 1200;
        public int WindowHeight { get; set; } = 800;
        public bool Maximized { get; set; }
        public string LastTheme { get; set; }
        string fileName;
        internal static Preferences Read(string dataFolder) {
            var path = Path.Combine(dataFolder, "window.json");
            Preferences result = null;
            if (File.Exists(path)) {
                try { result = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)); }
                catch (JsonException) { }
            }
            result = result ?? new Preferences();
            result.fileName = path;
            return result;
        }
        internal void Save() {
            string temp = fileName + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, fileName, true);
        }
    }
}
