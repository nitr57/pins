#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// Blocks every thread of the thread pool until it is disposed. A test that uses it must not run in parallel with others.
    /// </summary>
    internal sealed class BusyThreadPool : IDisposable {
        private readonly ManualResetEventSlim release = new();
        private readonly Task[] blockers;

        public BusyThreadPool() {
            blockers = Enumerable.Range(0, 1000).Select(_ => Task.Run(release.Wait)).ToArray();
        }

        public void Dispose() {
            release.Set();
            Task.WaitAll(blockers);
            release.Dispose();
        }
    }
}
