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
    public class StarFieldReadmeTest {

        [Test]
        public void WithoutRepositoryLinks_NamesTheTargetOfLinksOutOfTheFolder() {
            var page = "See the [benchmark README](../README.md#autofocus) and [Newton](https://example.org/a.md).";

            StarFieldReadme.WithoutRepositoryLinks(page).Should().Be(
                "See the benchmark README (`NINA.Benchmark/README.md#autofocus` in the pins repository) and [Newton](https://example.org/a.md).");
        }
    }
}
