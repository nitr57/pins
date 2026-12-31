#region "copyright"

/*
    Copyright © 2026 Nico Trost <nico.trost57@gmail.com> and the PI.N.S. contributors

    This file is part of PI 'N' Stars.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace NINA.INDI.Catalogue {

    /// <summary>One device of an INDI driver file.</summary>
    internal sealed record IndiDriverFileEntry(string Program, string Label, string Manufacturer, string Group);

    /// <summary>
    /// Reads the driver files INDI and its driver packages install to share/indi. The files are data of other packages:
    /// a DTD is refused, the size is limited, and a file that is no well-formed XML throws, so the caller skips it.
    /// </summary>
    internal static class IndiDriverFileReader {
        internal const long MaxFileSize = 4 * 1024 * 1024;

        /// <exception cref="XmlException">Not well-formed, or with a DTD.</exception>
        /// <exception cref="InvalidDataException">Larger than <see cref="MaxFileSize"/>.</exception>
        public static IReadOnlyList<IndiDriverFileEntry> Read(string file) {
            using var stream = File.OpenRead(file);

            if (stream.Length > MaxFileSize) {
                throw new InvalidDataException($"larger than {MaxFileSize} bytes");
            }

            var settings = new XmlReaderSettings {
                // some files have several root elements
                ConformanceLevel = ConformanceLevel.Fragment,
                DtdProcessing = DtdProcessing.Prohibit,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                MaxCharactersInDocument = MaxFileSize,
                XmlResolver = null
            };

            var entries = new List<IndiDriverFileEntry>();
            using var reader = XmlReader.Create(stream, settings);
            reader.Read();

            while (!reader.EOF) {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName is "devGroup" or "device") {
                    // ReadFrom moves the reader behind the element
                    AddDevices((XElement)XNode.ReadFrom(reader), entries);
                } else {
                    reader.Read();
                }
            }

            return entries;
        }

        private static void AddDevices(XElement element, List<IndiDriverFileEntry> entries) {
            string group = element.Name.LocalName == "devGroup" ? Attribute(element, "group") : string.Empty;

            foreach (var device in element.DescendantsAndSelf().Where(e => e.Name.LocalName == "device")) {
                // Files of older driver packages name the program in an attribute
                string program = device.Elements().FirstOrDefault(e => e.Name.LocalName == "driver")?.Value.Trim()
                    ?? Attribute(device, "driver");

                if (program.Length == 0) {
                    continue;
                }

                entries.Add(new IndiDriverFileEntry(
                    program,
                    Attribute(device, "label"),
                    Attribute(device, "manufacturer"),
                    group));
            }
        }

        private static string Attribute(XElement element, string name) {
            return element.Attribute(name)?.Value.Trim() ?? string.Empty;
        }
    }
}
