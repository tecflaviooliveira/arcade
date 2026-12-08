using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Xml.Linq;

namespace VerticalArcade
{
    internal sealed class Game
    {
        public string Id, Title, Subtitle, Description, Company, Year, Theme, Missing;
        public Color Accent;
        public bool Available;
    }

    internal sealed class Catalog
    {
        private static readonly Regex MachineId = new Regex(@"^[a-z0-9_]+$");
        private static readonly Regex AuditStatus = new Regex(
            @"^romset (\w+)(?: \[[^\]]+\])? is (good|best available|bad)\r?$",
            RegexOptions.Multiline);
        private static readonly Regex MissingRom = new Regex(
            @"^(\w+)\s*:\s*(.+?)\s+- NOT FOUND(?: \(([^)]+)\))?\s*\r?$",
            RegexOptions.Multiline);
        private readonly string root, assets;

        public Catalog(string root)
        {
            this.root = root;
            assets = Path.Combine(root, "wheel");
        }

        public List<Game> Read()
        {
            string roms = Path.Combine(root, "roms");
            var ids = Directory.EnumerateFileSystemEntries(roms)
                .Where(path => Directory.Exists(path) ||
                    new[] { ".zip", ".7z" }.Contains(Path.GetExtension(path).ToLowerInvariant()))
                .Select(path => Directory.Exists(path) ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path))
                .Select(name => name.ToLowerInvariant()).Where(name => MachineId.IsMatch(name))
                .Distinct().OrderBy(name => name, StringComparer.Ordinal).ToList();

            string styleFile = Path.Combine(assets, "catalogo.tsv");
            var styles = File.Exists(styleFile)
                ? File.ReadLines(styleFile).Where(line => !line.StartsWith("#"))
                    .Select(line => line.Split('\t')).Where(parts => parts.Length >= 5)
                    .ToDictionary(parts => parts[0], StringComparer.Ordinal)
                : new Dictionary<string, string[]>();
            var games = new List<Game>();
            for (int start = 0; start < ids.Count; start += 100)
            {
                var group = ids.Skip(start).Take(100).ToArray();
                string arguments = String.Join(" ", group);
                string machines = Run("-listxml " + arguments);
                if (String.IsNullOrWhiteSpace(machines)) continue;
                string audit = Run("-verifyroms " + arguments);
                var status = AuditStatus.Matches(audit).Cast<Match>()
                    .ToDictionary(match => match.Groups[1].Value, match => match.Groups[2].Value);
                var missing = MissingRom.Matches(audit).Cast<Match>().ToLookup(match => match.Groups[1].Value);

                foreach (XElement machine in XDocument.Parse(machines).Root.Elements("machine"))
                {
                    string id = (string)machine.Attribute("name");
                    if (!group.Contains(id) || (string)machine.Attribute("runnable") == "no" ||
                        (string)machine.Attribute("isbios") == "yes") continue;

                    string description = (string)machine.Element("description") ?? id;
                    string company = (string)machine.Element("manufacturer") ?? "";
                    if (company.Contains(" (")) company = company.Substring(0, company.IndexOf(" (", StringComparison.Ordinal));
                    string verification;
                    bool available = status.TryGetValue(id, out verification) && verification != "bad";
                    string[] style;
                    if (!styles.TryGetValue(id, out style))
                        style = new[] { id, Regex.Replace(description, @"\s*\([^)]*\)", "").ToUpperInvariant(), "", "orbit", "C4DC9B" };
                    games.Add(new Game
                    {
                        Id = id, Title = style[1], Subtitle = style[2],
                        Description = description, Company = company, Year = (string)machine.Element("year") ?? "",
                        Theme = style[3], Accent = ParseColor(style[4]),
                        Available = available,
                        Missing = available ? "" : MissingFiles(id, missing[id]),
                    });
                }
            }
            return games.OrderBy(game => game.Id, StringComparer.Ordinal).ToList();
        }

        private static string MissingFiles(string id, IEnumerable<Match> matches)
        {
            var files = new List<string>();
            foreach (Match match in matches)
            {
                string file = match.Groups[2].Value;
                string archive = match.Groups[3].Value;
                if (file.EndsWith(".bin") && archive == id) archive = "";
                if (!String.IsNullOrEmpty(archive) && archive != id)
                    files.Add(archive + ".zip");
                else if (file.StartsWith("gdl-", StringComparison.OrdinalIgnoreCase))
                    files.Add(file + ".chd");
                else
                    files.Add(Regex.Replace(file, @"\s+\(.*$", ""));
            }
            return String.Join(", ", files.Distinct().Take(5));
        }

        private static Color ParseColor(string value)
        {
            int color;
            if (!Int32.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out color))
                color = 0xFF8659;
            return Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color);
        }

        private string Run(string arguments)
        {
            var setup = new ProcessStartInfo(Path.Combine(root, "mame64.exe"), arguments)
            {
                WorkingDirectory = root, CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            };
            using (var process = Process.Start(setup))
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30000))
                {
                    process.Kill();
                    throw new IOException("O MAME não respondeu a tempo ao ler o catálogo.");
                }
                Task.WaitAll(output, errors);
                return output.Result;
            }
        }
    }
}
