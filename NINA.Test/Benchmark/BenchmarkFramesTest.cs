#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Benchmark;
using NUnit.Framework;
using System.Text;

namespace NINA.Test.Benchmark {

    [TestFixture]
    [NonParallelizable]
    public class BenchmarkFramesTest {

        [Test]
        public void Bayered_ReadsOnlyPrimaryHeaderCardsWithoutALengthLimit() {
            var directory = Directory.CreateTempSubdirectory();
            var previous = Environment.GetEnvironmentVariable(BenchmarkFrames.FitsDirectoryVariable);

            try {
                Environment.SetEnvironmentVariable(BenchmarkFrames.FitsDirectoryVariable, directory.FullName);
                const string pattern = "BAYERPAT= 'RGGB    ' / sensor pattern";

                WriteCards("early.fit", [pattern, "END"]);
                WriteCards("late.fits", [.. Enumerable.Repeat("COMMENT filler", 360), pattern, "END"]);
                WriteCards("history.fits", ["HISTORY converted from " + pattern, "END"]);
                WriteCards("extension.fits", ["END", .. Enumerable.Repeat("", 35), pattern, "END"]);
                WriteCards("mono.fits", ["BAYERPAT= 'Monochrome'", "END"]);
                WriteCards("unknown.fits", ["BAYERPAT= 'UNKNOWN'", "END"]);

                Assert.That(BenchmarkFrames.Bayered(), Is.EqualTo(new[] {
                    BenchmarkFrames.Rggb61, "Fits:early.fit", "Fits:late.fits"
                }));
            } finally {
                Environment.SetEnvironmentVariable(BenchmarkFrames.FitsDirectoryVariable, previous);
                directory.Delete(recursive: true);
            }

            void WriteCards(string name, string[] cards) {
                var text = string.Concat(cards.Select(card => card.PadRight(80)));
                File.WriteAllText(Path.Combine(directory.FullName, name), text, Encoding.ASCII);
            }
        }
    }
}
