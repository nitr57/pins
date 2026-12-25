#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using FluentAssertions;
using NINA.Benchmark.StarFields;

namespace NINA.Test.Benchmark.StarFields {

    [TestFixture]
    public class StarFieldValidatorTest {

        [Test]
        public void ValidateDirectory_FailsWithoutFrames() {
            var directory = Directory.CreateTempSubdirectory("starfields-");

            try {
                StarFieldValidator.ValidateDirectory(directory.FullName).Should().Be(1);
            } finally {
                directory.Delete(recursive: true);
            }
        }

        [Test]
        public void ValidateDirectory_PassesAGeneratedFrame() {
            var directory = Directory.CreateTempSubdirectory("starfields-");

            try {
                StarFieldGenerator.GenerateSize(
                    new SensorSpec(1, "VALID", 640, 480, 3.76, Synthetic: true),
                    ["focused"],
                    ["mono"],
                    name => File.Create(Path.Combine(directory.FullName, name)),
                    new ParallelOptions());

                StarFieldValidator.ValidateDirectory(directory.FullName).Should().Be(0);
            } finally {
                directory.Delete(recursive: true);
            }
        }

        [Test]
        public void ValidateDirectory_ReportsAFrameWithoutSidecarAsFailure() {
            var directory = Directory.CreateTempSubdirectory("starfields-");

            try {
                File.WriteAllBytes(Path.Combine(directory.FullName, "10mp_TEST_mono_focused.fits"), new byte[2880]);

                StarFieldValidator.ValidateDirectory(directory.FullName).Should().Be(1);
            } finally {
                directory.Delete(recursive: true);
            }
        }
    }
}
