#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Core.Enum;
using NINA.Image.ImageAnalysis;
using NINA.Performance.Image;
using OpenCvSharp;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// <see cref="CfaLuminance"/> against the upstream debayer it replaces for plugins.
    /// </summary>
    [TestFixture]
    [Parallelizable(ParallelScope.All)]
    public class CfaLuminanceTest {

        private static readonly SensorType[] Patterns = {
            SensorType.RGGB, SensorType.RGBG, SensorType.GRGB, SensorType.GRBG,
            SensorType.GBGR, SensorType.GBRG, SensorType.BGRG, SensorType.BGGR
        };

        private static readonly (int Width, int Height)[] Sizes = {
            (2, 2), (2, 5), (5, 2), (3, 3), (4, 3), (5, 4), (64, 65), (321, 241)
        };

        private static IEnumerable<TestCaseData> Cases() {
            foreach (var pattern in Patterns) {
                foreach (var (width, height) in Sizes) {
                    yield return new TestCaseData(pattern, width, height);
                }
            }
        }

        [TestCaseSource(nameof(Cases))]
        public void Create_MatchesUpstreamLuminance(SensorType pattern, int width, int height) {
            var mosaic = Mosaic(width, height, pattern);
            var original = (ushort[])mosaic.Clone();

            var luminance = CfaLuminance.Create(mosaic, width, height, pattern);

            Equivalence.AssertSequenceEqual(UpstreamLuminance(mosaic, width, height, pattern), luminance, "luminance", width);
            Assert.That(mosaic, Is.EqualTo(original), "the mosaic is unchanged");
        }

        [TestCaseSource(nameof(Cases))]
        public void CreateFloat_MatchesConvertToOfUpstreamLuminance(SensorType pattern, int width, int height) {
            var mosaic = Mosaic(width, height, pattern);
            var upstream = UpstreamLuminance(mosaic, width, height, pattern);

            foreach (var scale in new[] { 1.0 / 65536, 1.0 / 65535, 1.0 / 4096, 1.0 / 3, 1.0 }) {
                using var expected = ConvertTo(upstream, width, height, scale);
                using var actual = CfaLuminance.CreateFloat(mosaic, width, height, pattern, scale);

                Equivalence.AssertSequenceEqual(Bits(expected), Bits(actual), $"float luminance bits at scale {scale}", width);
            }
        }

        [TestCase(SensorType.RGGB)]
        [TestCase(SensorType.GBRG)]
        public void CreateFloat_ReadsAMatWithPaddedRows(SensorType pattern) {
            const int width = 123;
            const int height = 77;
            var mosaic = Mosaic(width, height, pattern);

            using var padded = new Mat(height + 4, width + 9, MatType.CV_16UC1, Scalar.All(40000));
            using var view = new Mat(padded, new Rect(3, 2, width, height));
            using (var source = Mat.FromPixelData(height, width, MatType.CV_16UC1, mosaic)) {
                source.CopyTo(view);
            }

            using var expected = ConvertTo(UpstreamLuminance(mosaic, width, height, pattern), width, height, 1.0 / 65536);
            using var actual = CfaLuminance.CreateFloat(view, pattern, 1.0 / 65536);

            Assert.That(view.IsContinuous(), Is.False, "the input has a row step wider than its width");
            Equivalence.AssertSequenceEqual(Bits(expected), Bits(actual), "float luminance bits", width);
        }

        [TestCase(1, 7, SensorType.RGGB)]
        [TestCase(7, 1, SensorType.BGGR)]
        [TestCase(8, 8, SensorType.Monochrome)]
        [TestCase(8, 8, SensorType.CMYG)]
        public void Create_FailsLikeUpstream(int width, int height, SensorType pattern) {
            var mosaic = Mosaic(width, height, SensorType.RGGB);

            var upstream = Assert.Catch(() => UpstreamLuminance(mosaic, width, height, pattern));
            var pins = Assert.Catch(() => CfaLuminance.Create(mosaic, width, height, pattern));

            Assert.That(pins!.GetType(), Is.EqualTo(upstream!.GetType()), "exception type");
            Assert.That(pins.Message, Is.EqualTo(upstream.Message), "exception message");
        }

        [Test]
        public void Create_RejectsAnArrayThatIsTooShort() {
            Assert.Throws<ArgumentException>(() => CfaLuminance.Create(new ushort[15], 4, 4, SensorType.RGGB));
        }

        /// <summary>
        /// The Mat overload hands these inputs to upstream too, through a copy of the Mat's rows.
        /// </summary>
        [TestCase(1, 7, SensorType.RGGB)]
        [TestCase(7, 1, SensorType.BGGR)]
        [TestCase(8, 8, SensorType.Monochrome)]
        [TestCase(8, 8, SensorType.CMYG)]
        public void CreateFloat_FromAMat_FailsLikeUpstream(int width, int height, SensorType pattern) {
            var mosaic = Mosaic(width, height, SensorType.RGGB);
            using var mat = Mat.FromPixelData(height, width, MatType.CV_16UC1, mosaic);

            var upstream = Assert.Catch(() => UpstreamLuminance(mosaic, width, height, pattern));
            var pins = Assert.Catch(() => CfaLuminance.CreateFloat(mat, pattern, 1.0 / 65536));

            Assert.That(pins!.GetType(), Is.EqualTo(upstream!.GetType()), "exception type");
            Assert.That(pins.Message, Is.EqualTo(upstream.Message), "exception message");
        }

        [Test]
        public void CreateFloat_RejectsAMatThatIsNotCv16UC1() {
            using var mosaic = new Mat(4, 4, MatType.CV_8UC1);

            Assert.That(() => CfaLuminance.CreateFloat(mosaic, SensorType.RGGB, 1.0),
                Throws.ArgumentException.With.Message.Contains("must be CV_16UC1").And.Property(nameof(ArgumentException.ParamName)).EqualTo("mosaic"));
        }

        [TestCase(0, 0)]
        [TestCase(0, 4)]
        [TestCase(4, 0)]
        public void CreateFloat_RejectsAMatWithoutSamples(int width, int height) {
            using var mosaic = new Mat(height, width, MatType.CV_16UC1);

            Assert.That(() => CfaLuminance.CreateFloat(mosaic, SensorType.RGGB, 1.0),
                Throws.ArgumentException.With.Message.Contains("has no samples").And.Property(nameof(ArgumentException.ParamName)).EqualTo("mosaic"));
        }

        /// <summary>
        /// The HocusFocus analysis debayers on threads of its own to be independent of the thread pool.
        /// </summary>
        [Test]
        [NonParallelizable]
        public void Debayering_OnASchedulerWithItsOwnThreads_DoesNotWaitForTheThreadPool() {
            const int size = 1024;
            var mosaic = Mosaic(size, size, SensorType.RGGB);
            using var source = BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray16, null, mosaic, size * sizeof(ushort));
            using var busy = new BusyThreadPool();

            var luminance = OnItsOwnThreads(() => CfaLuminance.CreateFloat(mosaic, size, size, SensorType.RGGB, 1d / 65535).Dispose());
            var colour = OnItsOwnThreads(() => FastDebayer.TryDebayer(source, saveColorChannels: true, saveLumChannel: true, SensorType.RGGB));

            Assert.That(luminance.Wait(TimeSpan.FromSeconds(10)), Is.True, "the luminance waited for the thread pool");
            Assert.That(colour.Wait(TimeSpan.FromSeconds(10)), Is.True, "the colour image waited for the thread pool");

            static Task OnItsOwnThreads(Action action) {
                return Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.None, new OwnThreadScheduler());
            }
        }

        private sealed class OwnThreadScheduler : TaskScheduler {

            protected override void QueueTask(Task task) {
                new Thread(() => TryExecuteTask(task)) { IsBackground = true }.Start();
            }

            protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => TryExecuteTask(task);

            protected override IEnumerable<Task> GetScheduledTasks() => [];
        }

        private static ushort[] Mosaic(int width, int height, SensorType pattern) {
            var full = SyntheticFrames.Bayer(Math.Max(width, 16), Math.Max(height, 16), pattern == SensorType.Monochrome ? SensorType.RGGB : pattern, 16, seed: (width * 31) + height);
            var mosaic = new ushort[width * height];

            for (var y = 0; y < height; y++) {
                Array.Copy(full, y * Math.Max(width, 16), mosaic, y * width, width);
            }

            // Saturated samples in the first cell exercise the largest sums
            mosaic[0] = ushort.MaxValue;

            if (mosaic.Length > 1) {
                mosaic[1] = ushort.MaxValue;
            }

            return mosaic;
        }

        private static ushort[] UpstreamLuminance(ushort[] mosaic, int width, int height, SensorType pattern) {
            var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray16, null, mosaic, width * sizeof(ushort));
            source.Freeze();

            return ImageUtility.Debayer(source, System.Drawing.Imaging.PixelFormat.Format16bppGrayScale, saveColorChannels: false, saveLumChannel: true, pattern).Data.Lum;
        }

        private static Mat ConvertTo(ushort[] luminance, int width, int height, double scale) {
            var result = new Mat();

            using var source = Mat.FromPixelData(height, width, MatType.CV_16UC1, luminance);
            source.ConvertTo(result, MatType.CV_32F, scale);

            return result;
        }

        private static int[] Bits(Mat image) {
            image.GetArray(out float[] values);

            return values.Select(BitConverter.SingleToInt32Bits).ToArray();
        }
    }
}
