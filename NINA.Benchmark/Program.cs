#region "copyright"

/*
    Copyright © 2016 - 2026 Stefan Berg <isbeorn86+NINA@googlemail.com> and the N.I.N.A. contributors

    This file is part of N.I.N.A. - Nighttime Imaging 'N' Astronomy.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using BenchmarkDotNet.Running;
using NINA.Benchmark.StarFields;
using NINA.Performance;
using System.Globalization;

namespace NINA.Benchmark {

    internal static class Program {

        [STAThread]
        private static void Main(string[] args) {
            if (args.Length > 0 && args[0] == StarFieldCommands.GenerateArgument) {
                Environment.ExitCode = StarFieldCommands.Generate(args[1..]);
                return;
            }

            if (args.Length > 0 && args[0] == StarFieldCommands.ValidateArgument) {
                Environment.ExitCode = StarFieldCommands.Validate(args[1..]);
                return;
            }

            // Path.GetFullPath("") would throw in the middle of a run
            if (Environment.GetEnvironmentVariable(ImagePipelineWorkload.ScratchDirectoryVariable) is "") {
                Console.Error.WriteLine($"{ImagePipelineWorkload.ScratchDirectoryVariable} is empty. Unset it or name a directory.");
                Environment.ExitCode = 2;
                return;
            }

            // Registers the pins pipeline itself, after redirecting the log
            if (args.Length > 0 && args[0] == AutoFocusComparison.Argument) {
                Environment.ExitCode = AutoFocusComparison.Run(args[1..]);
                return;
            }

            // As at application startup; the image pipeline cases select the upstream or the pins path per call
            PerformanceModule.Register();

            if (args.Length == 2 && args[0] == "--target-diagnostics") {
                TargetPredictionDiagnostics.Write(args[1]);
                return;
            }

            if (args.Length == 2 && args[0] == "--horizon-file-diagnostics") {
                HorizonFileDiagnostics.Write(args[1]);
                return;
            }

            if (args.Length is 1 or 2 && args[0] == ImagePipelinePeakMemory.RunAllArgument) {
                if (!TryLightFrameCount(args, 1, out var lightFrames)) {
                    InvalidPeakMemoryArguments();
                    return;
                }

                ImagePipelinePeakMemory.RunAll(lightFrames);
                return;
            }

            if (args.Length is 3 or 4 && args[0] == ImagePipelinePeakMemory.RunOneArgument) {
                if (!bool.TryParse(args[2], out var optimized) || !TryLightFrameCount(args, 3, out var lightFrames)) {
                    InvalidPeakMemoryArguments();
                    return;
                }

                ImagePipelinePeakMemory.RunLightFrames(args[1], optimized, lightFrames);
                return;
            }

            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
        }

        // The optional count of light frames: 1 when it is missing; false when it is not a whole number of at least 1
        private static bool TryLightFrameCount(string[] args, int index, out int count) {
            count = 1;

            return args.Length <= index
                || (int.TryParse(args[index], NumberStyles.None, CultureInfo.InvariantCulture, out count) && count >= 1);
        }

        private static void InvalidPeakMemoryArguments() {
            Console.Error.WriteLine(ImagePipelinePeakMemory.Usage);
            Environment.ExitCode = 2;
        }
    }
}
