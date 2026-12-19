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

namespace NINA.Benchmark.StarFields {

    /// <summary>Command-line entry points of the star-field generator and validator.</summary>
    internal static class StarFieldCommands {
        public const string GenerateArgument = "--generate-starfields";
        public const string ValidateArgument = "--validate-starfields";

        private const int DefaultThreads = 6;
        private const int MaxThreads = 256;

        private const string Usage = """
            Usage:
              NINA.Benchmark --generate-starfields <output directory> [--sizes 10,26,...] [--variants focused,defects,defocus,coma,tilt,focus]
                             [--sensors mono,osc] [--threads 6]
              NINA.Benchmark --validate-starfields <directory>
            """;

        /// <summary>Generates the frames; arguments follow the command name. Returns the process exit code.</summary>
        public static int Generate(string[] args) {
            if (args.Length == 0 || args[0].Length == 0 || args[0].StartsWith('-') || args.Length % 2 == 0) {
                return Fail("The output directory is required, and every option needs a value.");
            }

            var sizes = StarFieldGenerator.Sensors.Select(s => s.Mp).ToList();
            var variants = StarFieldGenerator.Variants.ToList();
            var types = StarFieldGenerator.Types.ToList();
            var threads = DefaultThreads;

            for (var i = 1; i < args.Length; i += 2) {
                var values = args[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                if (values.Length == 0) {
                    return Fail($"Option '{args[i]}' needs a value.");
                }

                switch (args[i]) {
                    case "--sizes":
                        if (!values.All(v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var mp) && StarFieldGenerator.Sensors.Any(s => s.Mp == mp))) {
                            return Fail($"Sizes are {string.Join(",", StarFieldGenerator.Sensors.Select(s => s.Mp))}.");
                        }

                        sizes = values.Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToList();
                        break;

                    case "--variants":
                        if (!values.All(v => StarFieldGenerator.Variants.Contains(v) || v == StarFieldGenerator.FocusVariant)) {
                            return Fail($"Variants are {string.Join(",", StarFieldGenerator.Variants)},{StarFieldGenerator.FocusVariant}.");
                        }

                        variants = [.. values];
                        break;

                    case "--sensors":
                        if (!values.All(StarFieldGenerator.Types.Contains)) {
                            return Fail("Sensors are mono,osc.");
                        }

                        types = [.. values];
                        break;

                    case "--threads":
                        if (!int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out threads) || threads < 1 || threads > MaxThreads) {
                            return Fail($"Threads must be an integer from 1 to {MaxThreads}.");
                        }

                        break;

                    default:
                        return Fail($"Unknown option '{args[i]}'.");
                }
            }

            var output = Path.GetFullPath(args[0]);

            try {
                StarFieldGenerator.Generate(output, sizes, variants, types, threads);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                Console.Error.WriteLine($"Cannot write to '{output}': {e.Message}");

                return 1;
            } catch (InvalidDataException e) {
                // Thrown after the last frame, while the table of all frames in the directory is written
                Console.Error.WriteLine($"The frames are written, but not {StarFieldReadme.FileName}: {e.Message}");

                return 1;
            }

            return 0;
        }

        /// <summary>Validates every FITS frame of the directory against its sidecar; 1 if a check fails.</summary>
        public static int Validate(string[] args) {
            if (args.Length != 1) {
                return Fail("Pass exactly one directory.");
            }

            if (!Directory.Exists(args[0])) {
                return Fail($"Directory '{args[0]}' does not exist.");
            }

            return StarFieldValidator.ValidateDirectory(args[0]) == 0 ? 0 : 1;
        }

        private static int Fail(string message) {
            Console.Error.WriteLine(message);
            Console.Error.WriteLine(Usage);

            return 2;
        }
    }
}
