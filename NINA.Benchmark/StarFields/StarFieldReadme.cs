#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NINA.Benchmark.StarFields {

    /// <summary>Writes README.md into an output directory: this folder's README followed by the table of the frames found there.</summary>
    internal static class StarFieldReadme {
        private const string ResourceName = "NINA.Benchmark.StarFields.README.md";

        public static void Write(string directory) {
            using var resource = typeof(StarFieldReadme).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException($"Missing embedded resource {ResourceName}.");
            using var reader = new StreamReader(resource);
            var text = new StringBuilder(reader.ReadToEnd().TrimEnd()).Append("\n\n## Generated files\n\n");

            // The JavaScript generator sorted with localeCompare; for these ASCII names that is the ordinal order
            var sidecars = Directory.EnumerateFiles(directory, "*mp_*_*_*.json")
                .Select(Path.GetFileName)
                .OfType<string>()
                .OrderBy(LeadingNumber)
                .ThenBy(name => name, StringComparer.Ordinal)
                .ToArray();
            var rows = new StringBuilder();
            long total = 0;

            foreach (var sidecar in sidecars) {
                using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, sidecar)));
                var root = json.RootElement;
                var file = root.GetProperty("file").GetString()!;
                var sensor = root.GetProperty("sensor");
                var size = new FileInfo(Path.Combine(directory, file)).Length;
                total += size;
                rows.Append(CultureInfo.InvariantCulture, $"| `{file}` | {JsMath.ToJsString(root.GetProperty("megapixels").GetDouble())} | {sensor.GetProperty("name").GetString()} ")
                    .Append(CultureInfo.InvariantCulture, $"| {root.GetProperty("width").GetInt32()}×{root.GetProperty("height").GetInt32()} | {JsMath.ToJsString(sensor.GetProperty("pixelSizeUm").GetDouble())} ")
                    .Append(CultureInfo.InvariantCulture, $"| {sensor.GetProperty("type").GetString()} | {root.GetProperty("variant").GetString()} | {root.GetProperty("stars").GetArrayLength()} ")
                    .Append(CultureInfo.InvariantCulture, $"| {JsMath.ToFixed(size / 1048576.0, 1)} |\n");
            }

            text.Append(CultureInfo.InvariantCulture, $"{sidecars.Length} FITS files, {JsMath.ToFixed(total / 1073741824.0, 2)} GiB.\n\n")
                .Append("| File | MP | Sensor | Width×height | Pixel (µm) | Type | Variant | Stars | Size (MiB) |\n")
                .Append("|---|---|---|---|---|---|---|---|---|\n")
                .Append(rows);

            File.WriteAllText(Path.Combine(directory, "README.md"), text.ToString());
        }

        private static int LeadingNumber(string name) {
            var digits = name.TakeWhile(char.IsAsciiDigit).Count();

            return digits > 0 ? int.Parse(name[..digits], CultureInfo.InvariantCulture) : int.MaxValue;
        }
    }
}
