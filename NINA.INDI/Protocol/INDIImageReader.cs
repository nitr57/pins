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
    /// in one vector, and an image whose <c>size</c> attribute is missing or wrong. So does whatever follows such an
    /// element in the same read.
    /// </summary>
    /// <param name="handleImage">Receives the vector without its payload, and the decoded image.</param>
    /// <param name="scanXml">Receives the bytes for the XML scanner in the order they arrived, at most one receive buffer at once.</param>
    internal sealed class INDIImageReader(
        Action<XElement, INDIProtocolParser.DecodedBlob> handleImage,
        Action<ReadOnlySpan<byte>> scanXml) {

        // Unfinished tags up to this length wait for the next read, longer ones go to the scanner; an image has a few hundred
        // bytes of them. They wait in the receive buffer (1 MB) and must never fill it: a read into a full buffer returns 0,
        // which the receive loop takes for a closed connection.
        private const int MaxUnfinishedTags = 16 * 1024;

        private static readonly SearchValues<byte> Base64Text = SearchValues.Create(
            "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/= \t\r\n"u8);

        private static ReadOnlySpan<byte> WhiteSpace => " \t\r\n"u8;
        private static ReadOnlySpan<byte> VectorStart => "<setBLOBVector"u8;

        // The image being received, null between two elements, and how many of its bytes are decoded
        private byte[] image;
        private int decoded;

        // Its opening tags, parsed and as received
        private XElement vector;
        private byte[] openingTags;

        /// <summary>
        /// Reads received bytes and returns the unfinished rest at their end, which the next call has to start with.
        /// Changes the bytes. Must not be called while the XML scanner holds an unfinished element.
        /// </summary>
        public ReadOnlySpan<byte> Read(Span<byte> bytes) {
            // A step that returns false leaves the unfinished rest in "bytes", or nothing if the scanner got it all
            while (ReadOpeningTags(ref bytes) && ReadPayload(ref bytes) && ReadClosingTags(ref bytes)) {
                var blob = vector.Element("oneBLOB");
                var name = blob.Attribute("name")?.Value ?? string.Empty;
                var received = new INDIProtocolParser.DecodedBlob(name, blob.Attribute("format").Value, image);
                image = null;
                handleImage(vector, received);
            }

            return bytes;
        }

        private bool ReadOpeningTags(ref Span<byte> bytes) {
            if (image != null) {
                return true;
            }

            // Skip what stands between two elements, as the scanner does
            int start = bytes.IndexOf((byte)'<');
            if (start < 0) {
                bytes = default;
                return false;
            }

            bytes = bytes[start..];
            int end = EndOfTwoTags(bytes);
            if (end == 0 && MayStartImage(bytes)) {
                return false;
            }

            if (end == 0 || !TryStartImage(bytes[..end])) {
                scanXml(bytes);
                bytes = default;
                return false;
            }

            bytes = bytes[end..];
            return true;
        }

        private bool ReadPayload(ref Span<byte> bytes) {
            if (decoded == image.Length) {
                return true;
            }

            int end = bytes.IndexOfAnyExcept(Base64Text);
            bool complete = end >= 0;
            var text = complete ? bytes[..end] : bytes;
            var rest = complete ? bytes[end..] : default;
            text = text[..RemoveWhiteSpace(text)];

            // Only the last group of four can contain padding, so up to four characters wait until the text is complete
            int length = complete ? text.Length : Math.Max(0, text.Length - 1) / 4 * 4;
            var status = Base64.DecodeFromUtf8(text[..length], image.AsSpan(decoded), out _, out int written, isFinalBlock: complete);
            if (status != OperationStatus.Done || (complete && decoded + written != image.Length)) {
                GiveBack(text, rest);
                bytes = default;
                return false;
            }

            decoded += written;
            bytes = complete ? rest : text[length..];
            return complete;
        }

        private bool ReadClosingTags(ref Span<byte> bytes) {
            int end = EndOfTwoTags(bytes);
            if (end == 0 && bytes.Length <= MaxUnfinishedTags) {
                return false;
            }

            if (end == 0 || !AreClosingTags(bytes[..end])) {
                GiveBack(default, bytes);
                bytes = default;
                return false;
            }

            bytes = bytes[end..];
            return true;
        }

        // An image has two tags in front of it and two behind it. Returns where the second one ends, 0 while it is unfinished.
        // A first tag that closes itself is a whole element, which must not wait for the next one. A '>' in an attribute value
        // counts as the end of a tag: the text up to there does not parse, so the scanner gets the element.
        private static int EndOfTwoTags(ReadOnlySpan<byte> bytes) {
            int first = bytes.IndexOf((byte)'>') + 1;
            if (first > 1 && bytes[first - 2] == '/') {
                return first;
            }

            int second = bytes[first..].IndexOf((byte)'>') + 1;
            return second == 0 ? 0 : first + second;
        }

        private static bool MayStartImage(ReadOnlySpan<byte> bytes) {
            return bytes.Length <= MaxUnfinishedTags && (bytes.StartsWith(VectorStart) || VectorStart.StartsWith(bytes));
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
                || size == 0) {
                return false;
            }

            try {
                image = GC.AllocateUninitializedArray<byte>(size);
            } catch (OutOfMemoryException) {
                // A wrong size can ask for more than there is, although the image itself is small enough for the scanner
                return false;
            }

            decoded = 0;
            vector = element;
            openingTags = tags.ToArray();
            return true;
        }

        private static bool AreClosingTags(ReadOnlySpan<byte> tags) {
            var blobEnd = "</oneBLOB>"u8;
            return tags.StartsWith(blobEnd) && tags[blobEnd.Length..].TrimStart(WhiteSpace).SequenceEqual("</setBLOBVector>"u8);
        }

        // Moves the characters together and returns how many there are. indiserver 2.2 sends the text of an image in one line,
        // libindi's drivers write it with a line break after every 72 characters. Base64.DecodeFromUtf8 skips white space too,
        // but for text in parts it reports the wrong number of consumed characters when white space splits a group of four.
        private static int RemoveWhiteSpace(Span<byte> text) {
            int length = 0;
            foreach (var range in text.SplitAny(WhiteSpace)) {
                var part = text[range];
                part.CopyTo(text[length..]);
                length += part.Length;
            }

            return length;
        }

        // The element is not an image for this reader after all, so the scanner gets it from its start. The decoded bytes
        // encode back to the characters they came from; only the white space between them is gone, which base64 ignores.
        private void GiveBack(ReadOnlySpan<byte> text, ReadOnlySpan<byte> rest) {
            Logger.Debug($"INDI: an image of '{vector.Attribute("device")?.Value}' is not one BLOB of {image.Length} bytes as announced, "
                + "reading it as XML");
            scanXml(openingTags);

            // Groups of 3 bytes become 4 characters each, so only the last part can end in padding
            const int partLength = 3 * 64 * 1024;
            var part = new byte[partLength / 3 * 4];
            for (int i = 0; i < decoded; i += partLength) {
                Base64.EncodeToUtf8(image.AsSpan(i, Math.Min(partLength, decoded - i)), part, out _, out int length);
                scanXml(part.AsSpan(0, length));
            }

            image = null;
            scanXml(text);
            scanXml(rest);
        }
    }
}
