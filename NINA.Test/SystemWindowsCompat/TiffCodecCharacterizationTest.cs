#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NUnit.Framework;
using System.Buffers.Binary;
using System.Windows.Media.Imaging;
using MediaPixelFormats = System.Windows.Media.PixelFormats;

namespace NINA.Test.SystemWindowsCompat {

    /// <summary>
    /// Pins what the compat TIFF codec does today with the two settings <c>BaseImageData.SaveTiff</c> passes: the
    /// compression and the FITS header cards in <c>BitmapMetadata.Title</c>. Both are dropped, which is why a TIFF
    /// saved and loaded on Linux has no metadata (see <c>FileFormatEquivalenceTest</c>). A fix changes these tests.
    /// </summary>
    [TestFixture]
    public class TiffCodecCharacterizationTest {

        private const ushort CompressionTag = 259;
        private const ushort ImageDescriptionTag = 270;
        private const ushort SoftwareTag = 305;

        [TestCase(TiffCompressOption.None)]
        [TestCase(TiffCompressOption.Lzw)]
        [TestCase(TiffCompressOption.Zip)]
        public void Encoder_IgnoresCompressionAndMetadata(TiffCompressOption compression) {
            var tags = FirstDirectoryTags(Encode(compression, new BitmapMetadata("tiff") { Title = "SIMPLE  =                    T", ApplicationName = "N.I.N.A." }));

            Assert.That(tags[CompressionTag], Is.EqualTo(5u), "always LZW, OpenCV's default");
            Assert.That(tags.ContainsKey(ImageDescriptionTag), Is.False, "the title is not written");
            Assert.That(tags.ContainsKey(SoftwareTag), Is.False, "the application name is not written");
        }

        [Test]
        public void Decoder_LeavesTheMetadataNull() {
            var bytes = Encode(TiffCompressOption.None, new BitmapMetadata("tiff") { Title = "SIMPLE  =                    T" });

            var decoder = new TiffBitmapDecoder(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);

            Assert.That(decoder.Frames[0].Metadata, Is.Null);
            Assert.That(CompatTestPixels.SourceBytes(decoder.Frames[0]), Is.EqualTo(Pixels()));
        }

        private static byte[] Pixels() {
            return CompatTestPixels.RandomBytes(4 * 2 * 3, seed: 41);
        }

        private static byte[] Encode(TiffCompressOption compression, BitmapMetadata metadata) {
            using var source = BitmapSource.Create(4, 3, 96, 96, MediaPixelFormats.Gray16, null, Pixels(), 8);
            source.Freeze();
            var encoder = new TiffBitmapEncoder { Compression = compression };
            encoder.Frames.Add(BitmapFrame.Create(source, null, metadata, null));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }

        /// <summary>
        /// Tag → first value (or offset) of the first image file directory of a TIFF.
        /// </summary>
        private static Dictionary<ushort, uint> FirstDirectoryTags(byte[] tiff) {
            bool little = tiff[0] == (byte)'I';
            ushort U16(int offset) => little ? BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(offset)) : BinaryPrimitives.ReadUInt16BigEndian(tiff.AsSpan(offset));
            uint U32(int offset) => little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(offset)) : BinaryPrimitives.ReadUInt32BigEndian(tiff.AsSpan(offset));

            Assert.That(U16(2), Is.EqualTo(42), "a classic TIFF");
            int directory = (int)U32(4);
            var tags = new Dictionary<ushort, uint>();
            for (int i = 0; i < U16(directory); i++) {
                int entry = directory + 2 + (12 * i);
                ushort type = U16(entry + 2);
                tags[U16(entry)] = type == 3 ? U16(entry + 8) : U32(entry + 8);
            }

            return tags;
        }
    }
}
