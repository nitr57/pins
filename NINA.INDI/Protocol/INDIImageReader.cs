#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Core.Utility;
using System;
using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NINA.INDI.Protocol {

    /// <summary>
    /// Takes the images out of the bytes received on an image connection. The base64 text of a <c>setBLOBVector</c> with
    /// one uncompressed FITS image is decoded while it arrives, straight into the array the camera gets, so the image
    /// never exists as a string. Everything else goes to the XML scanner: other elements, other formats, several BLOBs
    /// in one vector, and an image whose <c>size</c> attribute is missing or wrong.
    /// </summary>
    /// <param name="handleImage">Receives the vector without its payload, and the decoded image.</param>
    /// <param name="handleText">Receives the bytes for the XML scanner, in the order they arrived.</param>
    internal sealed class INDIImageReader(
        Action<XElement, INDIProtocolParser.DecodedBlob> handleImage,
        Action<ReadOnlySpan<byte>> handleText) {

        // Far more than the tags around an image need
        private const int MaxTagsLength = 16 * 1024;

        // Enough for a 250 MP camera. The array is allocated before the data arrives, so a wrong size must not ask for more.
        private const int MaxImageLength = 512 * 1024 * 1024;

        private static ReadOnlySpan<byte> VectorStart => "<setBLOBVector"u8;
        private static ReadOnlySpan<byte> WhiteSpace => " \t\r\n"u8;

        // The image being received, null between two elements
        private byte[] image;
        private int decoded;
        private XElement vector;
        private byte[] openingTags;

        /// <summary>
        /// Reads the received bytes and returns the ones at their end that make sense only with more bytes; the next call
        /// has to start with them. Modifies the bytes. Must not be called while the scanner holds an incomplete element.
        /// </summary>
        public ReadOnlySpan<byte> Read(Span<byte> bytes) {
            while (true) {
                if (image == null) {
                    // Skip the line break behind the last element
                    int start = bytes.IndexOf((byte)'<');
                    if (start < 0) {
                        return default;
                    }

                    bytes = bytes[start..];
                    int end = EndOfTwoTags(bytes);
                    if (end == 0 && MayStartImage(bytes)) {
                        return bytes;
                    }

                    if (end == 0 || !TryStartImage(bytes[..end])) {
                        handleText(bytes);
                        return default;
                    }

                    bytes = bytes[end..];
                }

                if (decoded < image.Length) {
                    int end = bytes.IndexOf((byte)'<');
                    var text = end < 0 ? bytes : bytes[..end];
                    text = text[..RemoveWhiteSpace(text)];

                    // Without the end, up to four characters wait: they may be the last ones, the only ones with padding
                    int length = end < 0 ? Math.Max(0, text.Length - 1) / 4 * 4 : text.Length;
                    var status = Base64.DecodeFromUtf8(text[..length], image.AsSpan(decoded), out _, out int written, isFinalBlock: end >= 0);
                    if (status != OperationStatus.Done || (end >= 0 && decoded + written != image.Length)) {
                        GiveBack(text, end < 0 ? default : bytes[end..]);
                        return default;
                    }

                    decoded += written;
                    if (end < 0) {
                        return text[length..];
                    }

                    bytes = bytes[end..];
                }

                int closed = EndOfTwoTags(bytes);
                if (closed == 0 && bytes.Length <= MaxTagsLength) {
                    return bytes;
                }

                if (closed == 0 || !AreClosingTags(bytes[..closed])) {
                    GiveBack(default, bytes);
                    return default;
                }

                bytes = bytes[closed..];
                var blob = vector.Element("oneBLOB");
                var received = new INDIProtocolParser.DecodedBlob(blob.Attribute("name")?.Value ?? string.Empty, blob.Attribute("format").Value, image);
                image = null;
                handleImage(vector, received);
            }
        }

        // An image has two tags in front of it and two behind it. Returns where the second one ends, 0 while it is incomplete.
        // A first tag that closes itself is a whole element, which must not wait for the next one.
        private static int EndOfTwoTags(ReadOnlySpan<byte> bytes) {
            int first = bytes.IndexOf((byte)'>') + 1;
            if (first > 1 && bytes[first - 2] == '/') {
                return first;
            }

            int second = bytes[first..].IndexOf((byte)'>') + 1;
            return second == 0 ? 0 : first + second;
        }

        private static bool MayStartImage(ReadOnlySpan<byte> bytes) {
            return bytes.Length <= MaxTagsLength && (bytes.StartsWith(VectorStart) || VectorStart.StartsWith(bytes));
        }

        private bool TryStartImage(ReadOnlySpan<byte> tags) {
            if (!tags.StartsWith(VectorStart)) {
                return false;
            }

            XElement element;
            try {
                element = XElement.Parse(Encoding.UTF8.GetString(tags) + "</oneBLOB></setBLOBVector>");
            } catch (XmlException) {
                return false;
            }

            var blob = element.Element("oneBLOB");
            if (blob?.Attribute("format")?.Value != ".fits"
                || !int.TryParse(blob.Attribute("size")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int size)
                || size is 0 or > MaxImageLength) {
                return false;
            }

            vector = element;
            openingTags = tags.ToArray();
            image = GC.AllocateUninitializedArray<byte>(size);
            decoded = 0;
            return true;
        }

        private static bool AreClosingTags(ReadOnlySpan<byte> tags) {
            var blobEnd = "</oneBLOB>"u8;
            return tags.StartsWith(blobEnd) && tags[blobEnd.Length..].TrimStart(WhiteSpace).SequenceEqual("</setBLOBVector>"u8);
        }

        // Moves the characters together and returns how many there are. indiserver 2.2 sends the text of an image in one line,
        // libindi's drivers write it with a line break after every 72 characters.
        private static int RemoveWhiteSpace(Span<byte> text) {
            int length = 0;
            foreach (var range in ((ReadOnlySpan<byte>)text).SplitAny(WhiteSpace)) {
                var part = text[range];
                part.CopyTo(text[length..]);
                length += part.Length;
            }

            return length;
        }

        // The element is not an image for this reader after all, so the scanner gets it from its start. The decoded bytes
        // encode back to the characters they came from; only the white space is gone, which base64 ignores.
        private void GiveBack(ReadOnlySpan<byte> text, ReadOnlySpan<byte> rest) {
            Logger.Debug($"INDI: an image of '{vector.Attribute("device")?.Value}' is not one BLOB of {image.Length} bytes as announced, reading it as XML");
            handleText(openingTags);

            // Groups of 3 bytes become 4 characters each, so only the last part can end in padding
            const int partLength = 3 * 64 * 1024;
            var part = new byte[partLength / 3 * 4];
            for (int i = 0; i < decoded; i += partLength) {
                Base64.EncodeToUtf8(image.AsSpan(i, Math.Min(partLength, decoded - i)), part, out _, out int length);
                handleText(part.AsSpan(0, length));
            }

            image = null;
            handleText(text);
            handleText(rest);
        }
    }
}
