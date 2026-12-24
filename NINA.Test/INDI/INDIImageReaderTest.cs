#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.INDI;
using NINA.INDI.Protocol;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml.Linq;

namespace NINA.Test.INDI {

    /// <summary>
    /// The receive loop of an image connection decodes images from the received bytes (INDIImageReader). Most tests run a
    /// stream through the loop with and without that reader, as on the main connection, and both have to hand over the
    /// same elements with the same image bytes, wherever the reads split the stream.
    /// </summary>
    [TestFixture]
    public class INDIImageReaderTest {
        private INDIClient client = null!;

        [SetUp]
        public void SetUp() {
            // Never connects: the tests call its receive loop
            client = new INDIClient(1, startServer: false);
        }

        [TearDown]
        public void TearDown() {
            client.Dispose();
        }

        // 100, 101 and 102 bytes end in two, one and no padding characters
        private static IEnumerable<TestCaseData> Images() {
            foreach (int length in new[] { 1, 2, 3, 4, 100, 101, 102 }) {
                yield return new TestCaseData(Image(Bytes(length)), Bytes(length)).SetArgDisplayNames($"{length} bytes from indiserver 2.2");
                yield return new TestCaseData(WrappedImage(Bytes(length)), Bytes(length)).SetArgDisplayNames($"{length} bytes from a libindi driver");
            }

            // White space inside the groups of four characters
            var lines = string.Join("\r\n", Convert.ToBase64String(Bytes(100)).Chunk(7).Select(line => new string(line)));
            var blanks = string.Join(" \t", Convert.ToBase64String(Bytes(100)).ToCharArray());
            yield return new TestCaseData(Vector(Blob("size=\"100\" format=\".fits\"", lines)), Bytes(100)).SetArgDisplayNames("lines of 7 characters");
            yield return new TestCaseData(Vector(Blob("size=\"100\" format=\".fits\"", blanks)), Bytes(100)).SetArgDisplayNames("blanks and tabs");

            var otherNames = Image(Bytes(100)).Replace("\"CCD Simulator\"", "\"Caméra &amp; 1\"").Replace("<oneBLOB name=\"CCD1\"", "<oneBLOB name=\"Image\"");
            yield return new TestCaseData(otherNames, Bytes(100)).SetArgDisplayNames("a device name to unescape and a BLOB named unlike its vector");

            var noName = Image(Bytes(100)).Replace("<oneBLOB name=\"CCD1\"", "<oneBLOB");
            yield return new TestCaseData(noName, Bytes(100)).SetArgDisplayNames("a BLOB without a name");
        }

        [TestCaseSource(nameof(Images))]
        public void AnImage_IsDecodedFromTheBytes_WhereverTheReadsSplitIt(string xml, byte[] image) {
            Assert.That(Receive(xml, withReader: false).Elements.Single(), Does.EndWith(Convert.ToHexString(image)));

            Assert.That(ReadsWithAnotherResult(xml, decodedFromBytes: 1), Is.Empty);
        }

        [Test]
        public void ImagesRightBehindEachOther_AreAllDecodedFromTheBytes_InOrder() {
            var xml = Image(Bytes(100, seed: 1)) + Image(Bytes(100, seed: 2), name: "CCD2") + WrappedImage(Bytes(101, seed: 3));
            Assert.That(Receive(xml, withReader: false).Elements, Has.Count.EqualTo(3));

            Assert.That(ReadsWithAnotherResult(xml, decodedFromBytes: 3), Is.Empty);
        }

        private static IEnumerable<TestCaseData> ElementsForTheScanner() {
            var image = Bytes(100);
            var base64 = Convert.ToBase64String(image);
            var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) {
                zlib.Write(image);
            }

            foreach (var size in new[] { "1", "3", "50", "99", "101", "200", "5000000", "2147483647", "99999999999", "0", "-100", "+100", " 100", "1e2", "" }) {
                yield return Case($"size '{size}'", Vector(Blob($"size=\"{size}\" format=\".fits\"", base64)));
            }

            yield return Case("no size", Vector(Blob("format=\".fits\"", base64)));
            yield return Case("no format", Vector(Blob("size=\"100\"", base64)));
            yield return Case("zlib compressed", Vector(Blob("size=\"100\" format=\".fits.z\"", Convert.ToBase64String(compressed.ToArray()))));
            yield return Case("zlib compressed, with the size of the compressed data", Vector(Blob($"size=\"{compressed.Length}\" format=\".fits.z\"", Convert.ToBase64String(compressed.ToArray()))));
            yield return Case("tile compressed", Vector(Blob("size=\"100\" format=\".fits.fz\"", base64)));
            yield return Case("another format", Vector(Blob("size=\"100\" format=\".xisf\"", base64)));
            yield return Case("two BLOBs", Vector(Blob("size=\"100\" format=\".fits\"", base64) + Blob("size=\"100\" format=\".fits\"", base64, name: "CCD2")));
            yield return Case("two BLOBs, the second one empty", Vector(Blob("size=\"100\" format=\".fits\"", base64) + "<oneBLOB name=\"CCD2\" size=\"0\" format=\".fits\"/>"));
            yield return Case("no payload", Vector(Blob("size=\"100\" format=\".fits\"", "")));
            yield return Case("a BLOB that closes itself", Vector("<oneBLOB name=\"CCD1\" size=\"0\" format=\".fits\"/>"));
            yield return Case("no BLOB", Vector(""));
            yield return Case("a vector that closes itself", "<setBLOBVector device=\"CCD Simulator\" name=\"CCD1\" state=\"Busy\"/>");
            yield return Case("not base64", Vector(Blob("size=\"100\" format=\".fits\"", "not base64!")));
            yield return Case("a wrong character", Vector(Blob("size=\"100\" format=\".fits\"", base64[..60] + "*" + base64[61..])));
            yield return Case("a control character", Vector(Blob("size=\"100\" format=\".fits\"", base64[..60] + "\u0001" + base64[60..])));
            yield return Case("a missing character", Vector(Blob("size=\"100\" format=\".fits\"", base64[..^1])));
            yield return Case("padding in the middle", Vector(Blob("size=\"100\" format=\".fits\"", base64[..40] + "QQ==" + base64[40..])));
            yield return Case("white space that matters to XML", Vector(Blob("size=\"100\" format=\".fits\"", base64 + "]] >")));
            yield return Case("a '>' right behind the image", Vector(Blob("size=\"100\" format=\".fits\"", base64 + ">")));
            yield return Case("a CDATA section", Vector(Blob("size=\"100\" format=\".fits\"", $"<![CDATA[{base64}]]>")));
            yield return Case("a '>' in an attribute of the vector", Image(image).Replace("\"CCD Simulator\"", "\"a>b\""));
            yield return Case("a '>' in an attribute of the BLOB", Image(image).Replace("<oneBLOB ", "<oneBLOB label=\"a>b\" "));
            yield return Case("a comment before the BLOB", Vector("<!-- image -->" + Blob("size=\"100\" format=\".fits\"", base64)));
            yield return Case("another element", "<setNumberVector device=\"CCD Simulator\" name=\"CCD_TEMPERATURE\" state=\"Ok\"><oneNumber name=\"CCD_TEMPERATURE_VALUE\">-10</oneNumber></setNumberVector>");
            yield return Case("another element that closes itself", "<message device=\"CCD Simulator\" message=\"cooling to -10 °C\"/>");

            static TestCaseData Case(string name, string xml) => new TestCaseData(xml).SetArgDisplayNames(name);
        }

        [TestCaseSource(nameof(ElementsForTheScanner))]
        public void AnythingElse_ReachesTheScannerUnchanged_WhereverTheReadsSplitIt(string xml) {
            Assert.That(Receive(xml, withReader: false).Elements, Has.Count.EqualTo(1));

            Assert.That(ReadsWithAnotherResult(xml, decodedFromBytes: 0), Is.Empty);
        }

        [Test]
        public void AnyMixture_IsHandedOverAsWithoutTheReader() {
            var random = new Random(1);
            var images = Images().Select(c => (string)c.Arguments[0]!).ToArray();
            var others = ElementsForTheScanner().Select(c => (string)c.Arguments[0]!).ToArray();

            for (int i = 0; i < 500; i++) {
                var elements = Enumerable.Range(0, 8).Select(_ => random.GetItems(random.Next(2) == 0 ? images : others, 1)[0]);
                var xml = string.Concat(elements.Select(element => random.Next(2) == 0 ? element : element.TrimEnd()));
                var reads = Enumerable.Range(0, 20).Select(_ => random.Next(1, 600)).ToArray();

                Assert.That(Receive(xml, withReader: true, reads).Elements, Is.EqualTo(Receive(xml, withReader: false).Elements),
                    $"round {i}, reads of {string.Join(", ", reads)}");
            }
        }

        [Test]
        public void AfterAnImageForTheScanner_TheNextReadIsDecodedFromTheBytesAgain() {
            var wrongSize = Vector(Blob("size=\"99\" format=\".fits\"", Convert.ToBase64String(Bytes(100, seed: 1))));
            var xml = wrongSize + Image(Bytes(100, seed: 2));

            // The first read ends between the images; what follows in the same read goes to the scanner as well
            var (elements, decodedFromBytes) = Receive(xml, withReader: true, wrongSize.Length, int.MaxValue);

            Assert.That(elements, Is.EqualTo(Receive(xml, withReader: false).Elements));
            Assert.That(decodedFromBytes, Is.EqualTo(1));
        }

        [Test]
        public void WhiteSpaceBetweenElements_DoesNotFillTheReceiveBuffer() {
            // More than the receive loop reads at once; a full buffer looks like a closed connection
            var xml = new string('\n', 1_500_000) + Image(Bytes(100));

            var (elements, decodedFromBytes) = Receive(xml, withReader: true, 400_000);

            Assert.That(elements, Has.Count.EqualTo(1));
            Assert.That(decodedFromBytes, Is.EqualTo(1));
        }

        [Test]
        public void TagsThatDoNotFitTheReceiveBuffer_AreLeftToTheScanner() {
            // The receive loop reads up to 1 MB at once
            var xml = Image(Bytes(100)).Replace("state=\"Ok\"", $"state=\"Ok\" message=\"{new string('x', 1_500_000)}\"");

            var (elements, decodedFromBytes) = Receive(xml, withReader: true);

            Assert.That(elements, Is.EqualTo(Receive(xml, withReader: false).Elements));
            Assert.That(decodedFromBytes, Is.Zero);
        }

        [Test]
        public void AnImageFarLongerThanItsSize_IsLeftToTheScanner() {
            var opening = "<setBLOBVector device=\"CCD Simulator\" name=\"CCD1\" state=\"Ok\"><oneBLOB name=\"CCD1\" size=\"3\" format=\".fits\">";
            var xml = opening + Convert.ToBase64String(Bytes(1_500_000)) + "</oneBLOB></setBLOBVector>";

            // After 5 characters the reader has decoded 3 bytes and waits for the closing tags
            var (elements, decodedFromBytes) = Receive(xml, withReader: true, opening.Length + 5, int.MaxValue);

            Assert.That(elements, Is.EqualTo(Receive(xml, withReader: false).Elements));
            Assert.That(decodedFromBytes, Is.Zero);
        }

        [Test]
        public void ASessionThatEndsInTheMiddleOfAnImage_HandsOverNothing() {
            var xml = Image(Bytes(100));

            for (int length = 1; length < xml.TrimEnd().Length; length++) {
                Assert.That(Receive(xml[..length], withReader: true, 30).Elements, Is.Empty, $"ended after {length} characters");
            }
        }

        [Test]
        public void AnImage_TakesLittleMoreMemoryThanItsBytes() {
            var image = Bytes(20_000_000);
            var stream = new MemoryStream(Encoding.ASCII.GetBytes(WrappedImage(image)));
            byte[]? received = null;

            long before = GC.GetAllocatedBytesForCurrentThread();
            client.ReceiveLoop(
                stream,
                CancellationToken.None,
                _ => Assert.Fail("read by the scanner"),
                "test connection",
                (_, blob) => received = blob.Data);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(received.AsSpan().SequenceEqual(image), Is.True);
            Assert.That(allocated, Is.LessThan(1.5 * image.Length), "the text of the image alone would take 2.7 times its size");
        }

        // Splits the stream into two reads at every position, and into reads of up to 9 bytes. Returns the read lengths with
        // which the loop hands over something else than without the reader, or decodes another number of images from the bytes.
        private List<string> ReadsWithAnotherResult(string xml, int decodedFromBytes) {
            // The stream ends with the last element, which is missing if the loop waits for more behind it
            xml = xml.TrimEnd();
            var expected = Receive(xml, withReader: false).Elements;

            return Enumerable.Range(1, xml.Length).Select(first => new[] { first, int.MaxValue })
                .Concat(Enumerable.Range(1, 9).Select(length => new[] { length }))
                .AsParallel()
                .WithDegreeOfParallelism(4) // Every receive loop allocates 3 MB of buffers
                .Where(reads => {
                    var result = Receive(xml, withReader: true, reads);
                    return result.DecodedFromBytes != decodedFromBytes || !result.Elements.SequenceEqual(expected);
                })
                .Select(reads => string.Join(", ", reads))
                .ToList();
        }

        // Runs the stream through the receive loop in reads of the given lengths, the last one repeated. Returns what the
        // loop hands over, in order, and how many images among it were decoded from the bytes.
        private (List<string> Elements, int DecodedFromBytes) Receive(string xml, bool withReader, params int[] reads) {
            var elements = new List<(XElement Element, List<INDIProtocolParser.DecodedBlob> Blobs)>();
            int decodedFromBytes = 0;
            using var session = new CancellationTokenSource();
            using var stream = new SplitStream(Encoding.UTF8.GetBytes(xml), reads.Length == 0 ? [int.MaxValue] : reads, session);

            client.ReceiveLoop(stream, session.Token, HandleElement, "test connection", withReader ? HandleImage : null);

            // Only now, so an image that a later one has overwritten is noticed
            return (elements.Select(e => Describe(e.Element, e.Blobs)).ToList(), decodedFromBytes);

            void HandleElement(string text) {
                var element = XElement.Parse(text);
                elements.Add((element, INDIProtocolParser.DecodeBlobs(element)));
            }

            void HandleImage(XElement vector, INDIProtocolParser.DecodedBlob image) {
                decodedFromBytes++;
                vector.Element("oneBLOB")!.Value = Convert.ToBase64String(image.Data);
                elements.Add((vector, [image]));
            }
        }

        // The element with its payload, but without white space, which the reader drops from base64 text; then every decoded BLOB
        private static string Describe(XElement element, List<INDIProtocolParser.DecodedBlob> blobs) {
            return string.Concat(element.ToString().Where(c => !char.IsWhiteSpace(c)))
                + string.Concat(blobs.Select(b => $" | {b.Name} {b.Format} {(b.Data == null ? "no data" : Convert.ToHexString(b.Data))}"));
        }

        private static byte[] Bytes(int length, int seed = 0) {
            var bytes = new byte[length];
            new Random(seed).NextBytes(bytes);
            return bytes;
        }

        // As indiserver 2.2.6 sends it
        private static string Image(byte[] image, string name = "CCD1") {
            return $"<setBLOBVector device=\"CCD Simulator\" name=\"{name}\" state=\"Ok\" timeout=\"60\" timestamp=\"2026-12-24T13:49:00\">\n"
                + $"    <oneBLOB name=\"{name}\" size=\"{image.Length}\" format=\".fits\" len=\"{image.Length}\">\n"
                + $"{Convert.ToBase64String(image)}\n    </oneBLOB>\n</setBLOBVector>\n";
        }

        // As a driver of libindi writes it: a line break after every 72 characters
        private static string WrappedImage(byte[] image) {
            var base64 = Convert.ToBase64String(image);
            return "<setBLOBVector\n  device='CCD Simulator'\n  name='CCD1'\n  state='Ok'\n  timeout='60'\n  timestamp='2026-12-24T13:49:00'\n>\n"
                + $"  <oneBLOB\n    name='CCD1'\n    size='{image.Length}'\n    enclen='{base64.Length}'\n    format='.fits'>\n"
                + string.Concat(base64.Chunk(72).Select(line => new string(line) + "\n"))
                + "  </oneBLOB>\n</setBLOBVector>\n";
        }

        private static string Vector(string content) {
            return $"<setBLOBVector device=\"CCD Simulator\" name=\"CCD1\" state=\"Ok\">\n{content}</setBLOBVector>\n";
        }

        private static string Blob(string attributes, string payload, string name = "CCD1") {
            return $"<oneBLOB name=\"{name}\" {attributes}>\n{payload}\n</oneBLOB>\n";
        }

        // Cancels the session with the last byte, as Disconnect does. The loop logs an error when a stream just ends, which
        // would be thousands of lines here.
        private sealed class SplitStream(byte[] bytes, int[] reads, CancellationTokenSource session) : MemoryStream(bytes) {
            private int read;

            public override int Read(byte[] buffer, int offset, int count) {
                int length = reads[Math.Min(read, reads.Length - 1)];
                read++;
                int received = base.Read(buffer, offset, Math.Min(count, length));

                if (Position == Length) {
                    session.Cancel();
                }

                return received;
            }
        }
    }
}
