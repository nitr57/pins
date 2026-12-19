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
                ImagePipelinePeakMemory.RunAll(LightFrameCount(args, 1));
                return;
            }

            if (args.Length is 3 or 4 && args[0] == ImagePipelinePeakMemory.RunOneArgument) {
                ImagePipelinePeakMemory.RunLightFrames(args[1], bool.Parse(args[2]), LightFrameCount(args, 3));
                return;
            }

            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
        }

        private static int LightFrameCount(string[] args, int index) {
            return args.Length > index ? int.Parse(args[index], System.Globalization.CultureInfo.InvariantCulture) : 1;
        }
    }
}
