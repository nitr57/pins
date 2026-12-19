#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Image.ImageData;
using NINA.Image.Pipeline;
using NINA.Performance;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NINA.Test.Image.Pipeline {

    /// <summary>
    /// Exposure data to image data: the ASCOM 2D array flip and the flat array paths.
    /// </summary>
    [TestFixture]
    [Parallelizable(ParallelScope.All)]
    public class ExposureDataEquivalenceTest {

        private static readonly string[] ElementTypes = ["byte", "short", "ushort", "uint", "int"];

        private static readonly (int Width, int Height)[] FlipSizes = [(1, 1), (1, 4), (4, 1), (2, 2), (5, 3), (3, 5), (64, 48), (65, 47), (37, 130), (130, 129)];

        // No case asks the profile for 32-bit data: Flipped2DExposureData reads Create32BitData before it assigns it, so
        // upstream never produces 32-bit data here and such a case repeats the 16-bit one.
        private static IEnumerable<TestCaseData> FlipCases() {
            foreach (var type in ElementTypes) {
                foreach (var (width, height) in FlipSizes) {
                    yield return new TestCaseData(type, width, height);
                }
            }
        }

        /// <summary>
        /// The pins pipeline produces the bits upstream produces. Both sides go through the helper
        /// <see cref="NINA.Equipment.Equipment.MyCamera.AscomCamera"/> calls. Out-of-range int and uint values are
        /// clamped by pins (<see cref="KnownUpstreamBugs.CameraValuesWrap"/>), so upstream gets them already clamped;
        /// signed 16-bit values wrap on both sides.
        /// </summary>
        [TestCaseSource(nameof(FlipCases))]
        public async Task Flipped2DExposureData_ToImageData_IsIdentical(string elementType, int width, int height) {
            var source = Create2DArray(elementType, width, height);
            var reference = elementType is "int" or "uint" ? ClampTo16Bit(source) : source;
            var sourceBytes = AsBytes(source);
            var referenceBytes = AsBytes(reference);

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var environment = new PipelineTestEnvironment();
                var input = (Array)(ImagePipeline.Optimized ? source : reference).Clone();

                var exposure = ImagePipeline.CreateFlipped2DExposureData(environment.ExposureDataFactory, input, bitDepth: 16, isBayered: width % 2 == 0, TestMetaData.Create());
                var imageData = await exposure.ToImageData();

                return (
                    Exposure: (exposure.BitDepth, Type: exposure.GetType()),
                    ImageData: ImageDataSnapshot.Of(imageData),
                    InputBytes: AsBytes(input));
            }, PipelineStage.Flip);

            Assert.That(upstream.Exposure.Type, Is.EqualTo(typeof(Flipped2DExposureData)), "upstream flips in the factory");
            Assert.That(pins.Exposure.Type, Is.EqualTo(typeof(ImageArrayExposureData)), "pins flips in its own pass");
            Assert.That(pins.Exposure.BitDepth, Is.EqualTo(upstream.Exposure.BitDepth), "bit depth");
            ImageDataSnapshot.AssertEqual(upstream.ImageData, pins.ImageData, $"{elementType}[{width},{height}]");
            Equivalence.AssertSequenceEqual(referenceBytes, upstream.InputBytes, "upstream left the camera array unchanged");
            Equivalence.AssertSequenceEqual(sourceBytes, pins.InputBytes, "pins left the camera array unchanged");
        }

        /// <summary>
        /// Out-of-range int and uint values are clamped by pins, which logs how many it clamped, and still wrap upstream.
        /// </summary>
        [TestCase("int")]
        [TestCase("uint")]
        [NonParallelizable]
        public async Task Flipped2DExposureData_ClampsOutOfRangeValues(string elementType) {
            // Camera arrays are [x, y] and the expected pixels row-major. Six values: no other test in this class logs "of 6"
            Array source = elementType == "int"
                ? new int[,] { { -5, 70000, 1 }, { 65535, 0, 2 } }
                : new uint[,] { { 70000, uint.MaxValue, 1 }, { 65535, 0, 2 } };
            ushort[] expectedPins = elementType == "int" ? [0, 65535, 65535, 0, 1, 2] : [65535, 65535, 65535, 0, 1, 2];
            ushort[] expectedUpstream = elementType == "int" ? [65531, 65535, 4464, 0, 1, 2] : [4464, 65535, 65535, 0, 1, 2];
            var sink = new CollectingLogEventSink();
            _ = NINA.Core.Utility.Logger.IsEnabled(NINA.Core.Enum.LogLevelEnum.ERROR);
            var originalLogger = Serilog.Log.Logger;
            Serilog.Log.Logger = new Serilog.LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();

            try {
                var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                    var environment = new PipelineTestEnvironment();
                    var exposure = ImagePipeline.CreateFlipped2DExposureData(environment.ExposureDataFactory, (Array)source.Clone(), 16, false, TestMetaData.Create());

                    return (await exposure.ToImageData()).Data.FlatArray;
                }, PipelineStage.Flip);

                Assert.That(pins, Is.EqualTo(expectedPins), "pins clamps");
                Assert.That(upstream, Is.EqualTo(expectedUpstream), KnownUpstreamBugs.CameraValuesWrap);
                var expectedLog = $"Clamped 2 of 6 camera values outside 0 to 65535 ({source.GetType().Name})";
                string[] messages;

                // Tests in other classes keep logging in parallel
                lock (sink.Events) {
                    messages = sink.Events.Select(e => e.RenderMessage()).ToArray();
                }

                Assert.That(
                    messages,
                    Has.Exactly(1).Matches<string>(m => m.Contains(expectedLog)),
                    "one warning per frame with the count");
            } finally {
                (Serilog.Log.Logger as IDisposable)?.Dispose();
                Serilog.Log.Logger = originalLogger;
            }
        }

        /// <summary>
        /// Arrays the pins pass does not handle go to upstream, which raises its usual errors.
        /// </summary>
        [Test]
        public void Flipped2DExposureData_RejectsUnsupportedArrays_TheSameWay() {
            var inputs = new Array[] { new ushort[2, 2, 2], new float[2, 2], new sbyte[2, 2], new long[2, 2], new ushort[4] };

            // No pins stage named: the pins flip hands these arrays to upstream
            var (upstream, pins) = Equivalence.RunBoth(() => {
                var environment = new PipelineTestEnvironment();

                return inputs.Select(input => {
                    try {
                        ImagePipeline.CreateFlipped2DExposureData(environment.ExposureDataFactory, input, 16, false, TestMetaData.Create());
                        return null;
                    } catch (Exception ex) {
                        return ex.GetType();
                    }
                }).ToArray();
            });

            Assert.That(upstream, Is.EqualTo(new[] {
                typeof(NotSupportedException), typeof(NotSupportedException), typeof(NotSupportedException),
                typeof(NotSupportedException), typeof(IndexOutOfRangeException)
            }), "upstream rejects 3D, float, sbyte, long and 1D arrays");
            Assert.That(pins, Is.EqualTo(upstream));
        }

        #region Tripwires: no pins hook yet

        // Flat arrays and bitmaps become image data without a pins stage, so these cases compare upstream with upstream.
        // They start comparing as soon as a hook reaches this conversion; then name its stage.

        [TestCase(1, 1)]
        [TestCase(7, 5)]
        [TestCase(640, 480)]
        public async Task ImageArrayExposureData_UShort_ToImageData_IsIdentical(int width, int height) {
            var pixels = SyntheticFrames.Mono(Math.Max(width, 16), Math.Max(height, 16), 16, seed: 3)[..(width * height)];

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var environment = new PipelineTestEnvironment();
                var exposure = environment.ExposureDataFactory.CreateImageArrayExposureData((ushort[])pixels.Clone(), width, height, 14, true, TestMetaData.Create());

                return ImageDataSnapshot.Of(await exposure.ToImageData());
            });

            ImageDataSnapshot.AssertEqual(upstream, pins, "ushort[] exposure");
            Equivalence.AssertSequenceEqual(pixels, upstream.FlatArray, "upstream keeps the pixels");
        }

        /// <summary>
        /// 32-bit data keeps the raw values; its 16-bit view clamps negative values and values above 65535.
        /// </summary>
        [TestCase(1, 1)]
        [TestCase(7, 5)]
        [TestCase(640, 480)]
        public async Task ImageArrayExposureData_Int_ToImageData_IsIdentical(int width, int height) {
            var random = new Random(width + height);
            var pixels = Enumerable.Range(0, width * height).Select(_ => random.Next(-70000, 140000)).ToArray();
            pixels[0] = int.MinValue;
            pixels[^1] = int.MaxValue;

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var environment = new PipelineTestEnvironment();
                var exposure = environment.ExposureDataFactory.CreateImageArrayExposureDataInt((int[])pixels.Clone(), width, height, 16, false, TestMetaData.Create());

                return ImageDataSnapshot.Of(await exposure.ToImageData());
            });

            ImageDataSnapshot.AssertEqual(upstream, pins, "int[] exposure");
            Equivalence.AssertSequenceEqual(pixels, upstream.FlatArrayInt, "upstream keeps the 32-bit pixels");
        }

        [TestCase("Gray16")]
        [TestCase("Gray8")]
        public async Task ImageArrayExposureData_FromBitmapSource_IsIdentical(string format) {
            const int width = 33;
            const int height = 21;
            var gray16 = format == "Gray16";
            var pixelFormat = gray16 ? PixelFormats.Gray16 : PixelFormats.Gray8;
            var stride = width * (gray16 ? 2 : 1);
            var bytes = new byte[stride * height];
            new Random(5).NextBytes(bytes);

            var (upstream, pins) = await Equivalence.RunBothAsync(async () => {
                var environment = new PipelineTestEnvironment();
                var source = BitmapSource.Create(width, height, 96, 96, pixelFormat, null, (byte[])bytes.Clone(), stride);
                var exposure = await environment.ExposureDataFactory.CreateImageArrayExposureDataFromBitmapSource(source);

                return ImageDataSnapshot.Of(await exposure.ToImageData());
            });

            ImageDataSnapshot.AssertEqual(upstream, pins, $"{format} bitmap");
        }

        #endregion

        /// <summary>
        /// A [width, height] array of the camera's element type with every value class the cast has to handle:
        /// the type's extremes, negative values for signed types and values above 65535 for 32-bit types.
        /// </summary>
        private static Array Create2DArray(string elementType, int width, int height) {
            var random = new Random((width * 7919) + height);
            Array array = elementType switch {
                "byte" => new byte[width, height],
                "short" => new short[width, height],
                "ushort" => new ushort[width, height],
                "uint" => new uint[width, height],
                "int" => new int[width, height],
                _ => throw new ArgumentOutOfRangeException(nameof(elementType))
            };

            for (var x = 0; x < width; x++) {
                for (var y = 0; y < height; y++) {
                    object value = elementType switch {
                        "byte" => (byte)random.Next(256),
                        "short" => (short)random.Next(short.MinValue, short.MaxValue + 1),
                        "ushort" => (ushort)random.Next(ushort.MaxValue + 1),
                        "uint" => (uint)random.Next(0, 300000),
                        _ => random.Next(-100000, 300000)
                    };
                    array.SetValue(value, x, y);
                }
            }

            object[] extremes = elementType switch {
                "byte" => [byte.MinValue, byte.MaxValue],
                "short" => [short.MinValue, short.MaxValue],
                "ushort" => [ushort.MinValue, ushort.MaxValue],
                "uint" => [uint.MinValue, uint.MaxValue],
                _ => [int.MinValue, int.MaxValue]
            };
            array.SetValue(extremes[0], 0, 0);
            array.SetValue(extremes[1], width - 1, height - 1);

            return array;
        }

        private static Array ClampTo16Bit(Array source) {
            var clamped = (Array)source.Clone();

            for (var x = 0; x < source.GetLength(0); x++) {
                for (var y = 0; y < source.GetLength(1); y++) {
                    long value = Convert.ToInt64(source.GetValue(x, y));
                    object inRange = Math.Clamp(value, 0, ushort.MaxValue);
                    clamped.SetValue(Convert.ChangeType(inRange, source.GetType().GetElementType()!), x, y);
                }
            }

            return clamped;
        }

        private static byte[] AsBytes(Array array) {
            var bytes = new byte[Buffer.ByteLength(array)];
            Buffer.BlockCopy(array, 0, bytes, 0, bytes.Length);

            return bytes;
        }

        private sealed class CollectingLogEventSink : Serilog.Core.ILogEventSink {
            public List<Serilog.Events.LogEvent> Events { get; } = [];

            public void Emit(Serilog.Events.LogEvent logEvent) {
                lock (Events) {
                    Events.Add(logEvent);
                }
            }
        }
    }
}
