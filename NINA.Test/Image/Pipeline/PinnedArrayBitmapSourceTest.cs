#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Performance.Image;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// A rendered bitmap shows the raw pixel array itself, so it has to keep the array in place while it lives and to
    /// let go of it afterwards. A leaked pin would keep every raw frame in memory.
    /// </summary>
    [TestFixture]
    public class PinnedArrayBitmapSourceTest {

        [TestCase(true)]
        [TestCase(false)]
        public void TheArrayIsReleased_WhenTheBitmapIsDisposedOrCollected(bool dispose) {
            var array = CreateAndLetGo(dispose);

            CollectGarbage();

            Assert.That(array.IsAlive, Is.False);
        }

        [Test]
        public void TheBitmapKeepsTheArrayAlive() {
            var (bitmap, array) = Create();

            CollectGarbage();

            Assert.That(array.IsAlive, Is.True);
            GC.KeepAlive(bitmap);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference CreateAndLetGo(bool dispose) {
            var (bitmap, array) = Create();

            if (dispose) {
                bitmap.Dispose();
            }

            return array;
        }

        // Not inlined, so no local of the caller keeps the array alive
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static (BitmapSource Bitmap, WeakReference Array) Create() {
            var pixels = new ushort[64 * 48];

            return (PinnedArrayBitmapSource.Create(pixels, 64, 48), new WeakReference(pixels));
        }

        private static void CollectGarbage() {
            // The first collection queues the finalizer of a bitmap, the second one frees what it let go of
            for (int i = 0; i < 2; i++) {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            GC.Collect();
        }
    }
}
