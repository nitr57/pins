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
using System.Text.RegularExpressions;

namespace NINA.Benchmark.StarFields {

    /// <summary>
    /// Writes <see cref="FileName"/> into an output directory: this folder's README followed by the table of the frames found
    /// there. The name differs from README.md, so the generator never replaces a README of the directory.
    /// </summary>
    internal static partial class StarFieldReadme {
        public const string FileName = "STARFIELDS.md";

        private const string ResourceName = "NINA.Benchmark.StarFields.README.md";

        /// <exception cref="InvalidDataException">A JSON file of the directory is not the sidecar of a frame there.</exception>
        public static void Write(string directory) {
            using var resource = typeof(StarFieldReadme).Assembly.GetManifestResourceStream(ResourceName)
                ?? throw new InvalidOperationException($"Missing embedded resource {ResourceName}.");
            using var reader = new StreamReader(resource);
            var text = new StringBuilder(WithoutRepositoryLinks(reader.ReadToEnd()).TrimEnd()).Append("\n\n## Generated files\n\n");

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
                try {
                    total += AppendRow(rows, directory, sidecar);
                } catch (Exception e) when (e is FileNotFoundException
                    or JsonException
                    or KeyNotFoundException
                    or InvalidOperationException
                    or FormatException) {

                    throw new InvalidDataException($"{sidecar} is not the sidecar of a frame in {directory}: {e.Message}", e);
                }
            }

            text.Append(CultureInfo.InvariantCulture, $"{sidecars.Length} FITS files, {JsMath.ToFixed(total / 1073741824.0, 2)} GiB.\n\n")
                .Append("| File | MP | Sensor | Width×height | Pixel (µm) | Type | Variant | Stars | Size (MiB) |\n")
                .Append("|---|---|---|---|---|---|---|---|---|\n")
                .Append(rows);

            File.WriteAllText(Path.Combine(directory, FileName), text.ToString());
        }

        /// <summary>
        /// Replaces the page's links into the repository, which do not resolve next to the frames, with the path they
        /// lead to.
        /// </summary>
        internal static string WithoutRepositoryLinks(string page) {
            return RepositoryLink().Replace(page, "$1 (`NINA.Benchmark/$2` in the pins repository)");
        }

        [GeneratedRegex(@"\[([^\]]+)\]\(\.\./([^)]+)\)")]
        private static partial Regex RepositoryLink();

        // Appends the table row of a sidecar and returns the size of its FITS file
        private static long AppendRow(StringBuilder rows, string directory, string sidecar) {
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, sidecar)));
            var root = json.RootElement;
            var file = root.GetProperty("file").GetString()!;
            var sensor = root.GetProperty("sensor");
            var size = new FileInfo(Path.Combine(directory, file)).Length;
            var megapixels = JsMath.ToJsString(root.GetProperty("megapixels").GetDouble());
            var pixelSize = JsMath.ToJsString(sensor.GetProperty("pixelSizeUm").GetDouble());
            var dimensions = string.Create(
                CultureInfo.InvariantCulture,
                $"{root.GetProperty("width").GetInt32()}×{root.GetProperty("height").GetInt32()}");

            rows.Append(CultureInfo.InvariantCulture, $"| `{file}` | {megapixels} | {sensor.GetProperty("name").GetString()} ")
                .Append(CultureInfo.InvariantCulture, $"| {dimensions} | {pixelSize} | {sensor.GetProperty("type").GetString()} ")
                .Append(CultureInfo.InvariantCulture, $"| {root.GetProperty("variant").GetString()} | {root.GetProperty("stars").GetArrayLength()} ")
                .Append(CultureInfo.InvariantCulture, $"| {JsMath.ToFixed(size / 1048576.0, 1)} |\n");

            return size;
        }

        private static int LeadingNumber(string name) {
            var digits = name.TakeWhile(char.IsAsciiDigit).Count();

            return digits > 0 ? int.Parse(name[..digits], CultureInfo.InvariantCulture) : int.MaxValue;
        }
    }
}
