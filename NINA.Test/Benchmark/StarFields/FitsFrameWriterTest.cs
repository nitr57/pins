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
using NINA.Image.FileFormat.FITS;
using System.Text;

namespace NINA.Test.Benchmark.StarFields {

    [TestFixture]
    public class FitsFrameWriterTest {
        private const int W = 7;
        private const int H = 3;

        private static readonly SensorSpec Sensor = new(0, "TEST", W, H, 3.76, Synthetic: true);

        private string path = null!;

        [SetUp]
        public void SetUp() {
            path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".fits");
        }

        [TearDown]
        public void TearDown() {
            File.Delete(path);
        }

        [Test]
        public void Card_RightAlignsNumbersAndBooleans() {
            FitsFrameWriter.Card("NAXIS1", 4144, "width").Should().Be("NAXIS1  =                 4144 / width".PadRight(80));
            FitsFrameWriter.Card("EXPTIME", 79.4).Should().Be("EXPTIME =                 79.4".PadRight(80));
            FitsFrameWriter.Card("SIMPLE", true).Should().Be("SIMPLE  =                    T".PadRight(80));
        }

        [Test]
        public void Card_QuotesAndPadsStrings() {
            FitsFrameWriter.Card("BAYERPAT", "RGGB").Should().Be("BAYERPAT= 'RGGB    '".PadRight(80));
            FitsFrameWriter.Card("OBJECT", "it's").Should().Be("OBJECT  = 'it''s   '".PadRight(80));
        }

        [Test]
        public void Card_TruncatesTo80Characters() {
            FitsFrameWriter.Card("KEY", 1, new string('x', 100)).Should().HaveLength(80);
            FitsFrameWriter.CommentCard(new string('y', 100)).Should().Be("COMMENT " + new string('y', 72));
        }

        [TestCase(1, 2880)]
        [TestCase(35, 2880)]
        [TestCase(36, 5760)]
        public void Header_EndsWithEndAndPadsWithSpaces(int cards, int expectedLength) {
            var header = FitsFrameWriter.Header(Enumerable.Repeat(FitsFrameWriter.CommentCard("x"), cards));
            var text = Encoding.ASCII.GetString(header);

            header.Should().HaveCount(expectedLength);
            text.Substring(cards * 80, 80).Should().Be("END".PadRight(80));
            text[((cards + 1) * 80)..].Should().MatchRegex("^ *$");
        }

        [Test]
        public void Write_EncodesBigEndianWithBzeroAndPadsTheData() {
            var image = new float[W * H];
            image[W + 3] = 1e6f;
            var header = MinimalHeader();

            var (min, max) = FitsFrameWriter.Write(path, Sensor, mono: true, image, seed: 1, header, defects: null, Threads(1));

            var bytes = File.ReadAllBytes(path);
            bytes.Should().HaveCount(2880 + 2880);
            bytes.AsSpan(0, 2880).ToArray().Should().Equal(header);
            bytes.AsSpan(2880 + W * H * 2).IndexOfAnyExcept((byte)0).Should().Be(-1);

            var values = Decode(bytes);
            values[W + 3].Should().Be(65535, "the ADC clips a full well");
            values.Where((_, i) => i != W + 3).Should().OnlyContain(v => Math.Abs(v - 900) < 175, "offset 300 + sky 450 e- / gain 0.75, within 6 sigma");
            min.Should().Be(values.Min());
            max.Should().Be(values.Max());
        }

        [Test]
        public void Write_IsIndependentOfTheThreadCount() {
            var other = path + ".parallel";
            var image = Enumerable.Range(0, W * H).Select(i => (float)(i * 37)).ToArray();

            try {
                FitsFrameWriter.Write(path, Sensor, mono: false, image, seed: 99, MinimalHeader(), defects: null, Threads(1));
                FitsFrameWriter.Write(other, Sensor, mono: false, image, seed: 99, MinimalHeader(), defects: null, Threads(4));

                File.ReadAllBytes(other).Should().Equal(File.ReadAllBytes(path));
            } finally {
                File.Delete(other);
            }
        }

        [Test]
        public void Write_AppliesDefectsAcrossBandsIndependentlyOfTheThreadCount() {
            // 4 bands of 64 rows
            var sensor = new SensorSpec(1, "BANDS", 1024, 256, 3.76, Synthetic: true);
            var defects = SensorDefects.Create(sensor, 0, skyAdu: 600);

            var bytes = WriteTwice(sensor, new float[sensor.W * sensor.H], defects);

            defects.Overrides.Should().NotBeEmpty();
            defects.Overrides.Should().Contain(o => o.Index >= 64 * sensor.W, "an override lies beyond the first band");

            foreach (var (index, value) in defects.Overrides) {
                Decode(bytes, index).Should().Be(value);
            }
        }

        [Test]
        public void Write_KeepsTheRandomSequenceAcrossBandsAndThePoissonBranch() {
            // Rows 60 to 69 expect 10 e- and take the Poisson branch; they straddle the first band boundary
            var sensor = new SensorSpec(1, "BANDS", 1024, 256, 3.76, Synthetic: true);
            var image = new float[sensor.W * sensor.H];
            Array.Fill(image, -440f, 60 * sensor.W, 10 * sensor.W);

            var bytes = WriteTwice(sensor, image, defects: null);

            var poissonRows = Enumerable.Range(60 * sensor.W, 10 * sensor.W).Select(i => (double)Decode(bytes, i));
            poissonRows.Average().Should().BeApproximately(300 + 10 / 0.75, 1, "10 e- over the 300 ADU offset");
        }

                [Test]
        public async Task Write_ReadsBackThroughNinaFits() {
            FitsFrameWriter.Write(path, Sensor, mono: true, new float[W * H], seed: 5, MinimalHeader(), defects: null, Threads(1));
            var factory = new ImageDataFactoryTestUtility().ImageDataFactory;

            var data = await FITS.Load(new Uri(path), isBayered: false, factory, CancellationToken.None);

            data.Properties.Width.Should().Be(W);
            data.Properties.Height.Should().Be(H);
            data.Data.FlatArray.Should().Equal(Decode(File.ReadAllBytes(path)));
        }

        private static byte[] MinimalHeader() {
            return FitsFrameWriter.Header([
                FitsFrameWriter.Card("SIMPLE", true),
                FitsFrameWriter.Card("BITPIX", 16),
                FitsFrameWriter.Card("NAXIS", 2),
                FitsFrameWriter.Card("NAXIS1", W),
                FitsFrameWriter.Card("NAXIS2", H),
                FitsFrameWriter.Card("BZERO", 32768),
                FitsFrameWriter.Card("BSCALE", 1),
            ]);
        }

        // Writes the frame with 1 and with 4 threads, checks that the files are identical and returns the bytes
        private byte[] WriteTwice(SensorSpec sensor, float[] image, SensorDefects? defects) {
            var header = FitsFrameWriter.Header([FitsFrameWriter.Card("SIMPLE", true)]);
            var other = path + ".parallel";

            try {
                FitsFrameWriter.Write(path, sensor, mono: true, image, seed: 3, header, defects, Threads(1));
                FitsFrameWriter.Write(other, sensor, mono: true, image, seed: 3, header, defects, Threads(4));

                var bytes = File.ReadAllBytes(path);
                File.ReadAllBytes(other).Should().Equal(bytes);

                return bytes;
            } finally {
                File.Delete(other);
            }
        }

        private static int Decode(byte[] bytes, long index) {
            return ((bytes[2880 + 2 * index] << 8) | bytes[2880 + 2 * index + 1]) ^ 0x8000;
        }

        private static ushort[] Decode(byte[] bytes) {
            var values = new ushort[W * H];

            for (var i = 0; i < values.Length; i++) {
                values[i] = (ushort)(((bytes[2880 + 2 * i] << 8) | bytes[2880 + 2 * i + 1]) ^ 0x8000);
            }

            return values;
        }

        private static ParallelOptions Threads(int threads) {
            return new ParallelOptions { MaxDegreeOfParallelism = threads };
        }
    }
}
