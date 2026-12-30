#region "copyright"

/*
    Copyright © 2016 - 2026 Stefan Berg <isbeorn86+NINA@googlemail.com> and the N.I.N.A. contributors

    This file is part of N.I.N.A. - Nighttime Imaging 'N' Astronomy.

    This Source Code Form is subject to the terms of the Mozilla Public
    License, v. 2.0. If a copy of the MPL was not distributed with this
    file, You can obtain one at http://mozilla.org/MPL/2.0/.
*/

#endregion "copyright"

using NINA.Core.Utility;
using NINA.Image.ImageData;
using NINA.Image.Interfaces;
using NINA.Image.Pipeline;
using System;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;

namespace NINA.Image.FileFormat.FITS {

    /// <summary>
    /// Specification:
    /// https://fits.gsfc.nasa.gov/fits_standard.html
    /// http://archive.stsci.edu/fits/fits_standard/fits_standard.html
    /// </summary>
    public class FITS {

        public FITS(ushort[] data, int width, int height) {
            this.Header = new FITSHeader(width, height);
            this.Data = new FITSData(data);
        }


        public static Task<IImageData> Load(Uri filePath, bool isBayered, IImageDataFactory imageDataFactory, CancellationToken ct) {
            return Task.Run<IImageData>(() => LoadInternal(File.ReadAllBytes(filePath.LocalPath), filePath.LocalPath, isBayered, imageDataFactory, ct), ct);
        }

        /// <summary>
        /// Loads a FITS image that is already in memory, e.g. a frame an INDI camera sent, without writing it to a file.
        /// </summary>
        public static Task<IImageData> Load(byte[] fits, bool isBayered, IImageDataFactory imageDataFactory, CancellationToken ct) {
            return Task.Run<IImageData>(() => LoadInternal(fits, "memory", isBayered, imageDataFactory, ct), ct);
        }

        [SecurityCritical]
        private static IImageData LoadInternal(byte[] bytes, string source, bool isBayered, IImageDataFactory imageDataFactory, CancellationToken ct) {
            IntPtr fitsPtr = IntPtr.Zero;
            IntPtr buffer = IntPtr.Zero;
            try {
                buffer = Marshal.AllocHGlobal(bytes.Length);
                Marshal.Copy(bytes, 0, buffer, bytes.Length);

                UIntPtr size = new UIntPtr((uint)bytes.Length);
                UIntPtr deltaSize = UIntPtr.Zero;

                CfitsioNative.fits_open_memory(out fitsPtr, string.Empty, CfitsioNative.IOMODE.READONLY, ref buffer, ref size, ref deltaSize, IntPtr.Zero, out var status);
                CfitsioNative.CheckStatus("fits_open_memory", status);

                try {
                    CfitsioNative.fits_read_key_long(fitsPtr, "NAXIS1");
                } catch {
                    // When NAXIS1 does not exist, try at the last HDU - e.g. when the image is tile compressed
                    CfitsioNative.fits_get_num_hdus(fitsPtr, out int hdunum, out status);
                    CfitsioNative.CheckStatus("fits_get_num_hdus", status);
                    if (hdunum > 1) {
                        CfitsioNative.fits_movabs_hdu(fitsPtr, hdunum, out var hdutypenow, out status);
                        CfitsioNative.CheckStatus("fits_movabs_hdu", status);
                    }
                }

                // Check if the image is compressed
                var compressionFlag = CfitsioNative.fits_is_compressed_image(fitsPtr, out status);
                CfitsioNative.CheckStatus("fits_is_compressed_image", status);
                if (compressionFlag > 0) {
                    // When the image is compresse, we decompress it into a temporary file
                    var tempFile = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".fits");
                    try {
                        CfitsioNative.fits_create_diskfile(out var ptr, tempFile, out status);
                        CfitsioNative.CheckStatus("fits_create_diskfile", status);

                        try {
                            CfitsioNative.fits_img_decompress(fitsPtr, ptr, out status);
                            CfitsioNative.CheckStatus("fits_img_decompress", status);
                        } catch {
                            CfitsioNative.fits_close_file(ptr, out _);
                            throw;
                        }

                        // Closing flushes the decompressed copy, so its status counts
                        CfitsioNative.fits_close_file(ptr, out status);
                        CfitsioNative.CheckStatus("fits_close_file", status);

                        // Free resources for current file. ffclos frees the handle even when it fails, so both are
                        // cleared before the check: the finally at the end must not close or free them again.
                        CfitsioNative.fits_close_file(fitsPtr, out status);
                        fitsPtr = IntPtr.Zero;
                        Marshal.FreeHGlobal(buffer);
                        buffer = IntPtr.Zero;
                        CfitsioNative.CheckStatus("fits_close_file", status);

                        // Read the temp file once in memory
                        bytes = File.ReadAllBytes(tempFile);
                    } finally {
                        try {
                            File.Delete(tempFile);
                        } catch (Exception ex) {
                            Logger.Warning($"{nameof(FITS)} - could not delete the temporary decompressed file {tempFile}: {ex.Message}");
                        }
                    }

                    buffer = Marshal.AllocHGlobal(bytes.Length);
                    size = new UIntPtr((uint)bytes.Length);
                    deltaSize = UIntPtr.Zero;

                    Marshal.Copy(bytes, 0, buffer, bytes.Length);
                    fitsPtr = IntPtr.Zero;
                    CfitsioNative.fits_open_memory(out fitsPtr, string.Empty, CfitsioNative.IOMODE.READONLY, ref buffer, ref size, ref deltaSize, IntPtr.Zero, out status);
                    CfitsioNative.CheckStatus("fits_open_memory", status);
                }

                var dimensions = (int)CfitsioNative.fits_read_key_long(fitsPtr, "NAXIS");
                if (dimensions > 2) {
                    Logger.Warning("Reading debayered FITS images not supported. Reading the first axis to get a monochrome image");
                }

                var width = (int)CfitsioNative.fits_read_key_long(fitsPtr, "NAXIS1");
                var height = (int)CfitsioNative.fits_read_key_long(fitsPtr, "NAXIS2");
                var bitPix = (CfitsioNative.BITPIX)(int)CfitsioNative.fits_read_key_long(fitsPtr, "BITPIX");

                // firstpix must be sized to the file's actual NAXIS: cfitsio interprets the start
                // coordinate against the on-disk dimensionality, so a hardcoded 2 reads past the
                // array (cfitsio error 308) for 3-axis debayered frames (e.g. V4L2 colour cameras).
                // Reading width*height elements from {1,1,1} yields the first plane as a mono image.
                var pixels = CfitsioNative.read_ushort_pixels(fitsPtr, bitPix, Math.Max(dimensions, 2), width * height);

                //Translate CFITSio into N.I.N.A. FITSHeader
                FITSHeader header = new FITSHeader(width, height);
                CfitsioNative.fits_get_hdrspace(fitsPtr, out var numKeywords, out var numMoreKeywords, out status);
                CfitsioNative.CheckStatus("fits_get_hdrspace", status);
                for (int headerIdx = 1; headerIdx <= numKeywords; ++headerIdx) {
                    CfitsioNative.fits_read_keyn(fitsPtr, headerIdx, out var keyName, out var keyValue, out var keyComment);

                    if (string.IsNullOrEmpty(keyValue) || keyName.Equals("COMMENT") || keyName.Equals("HISTORY")) {
                        continue;
                    }

                    if (keyValue.Equals("T")) {
                        header.Add(keyName, true, keyComment);
                    } else if (keyValue.Equals("F")) {
                        header.Add(keyName, false, keyComment);
                    } else if (keyValue.StartsWith("'")) {
                        // Treat as a string
                        keyValue = $"{keyValue.TrimStart('\'').TrimEnd('\'', ' ').Replace(@"''", @"'")}";
                        header.Add(keyName, keyValue, keyComment);

                    } else if (keyValue.Contains(".")) {
                        if (double.TryParse(keyValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) {
                            header.Add(keyName, value, keyComment);
                        }
                    } else {
                        if (int.TryParse(keyValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) {
                            header.Add(keyName, value, keyComment);
                        } else {
                            // Treat as a string
                            keyValue = $"{keyValue.TrimStart('\'').TrimEnd('\'', ' ').Replace(@"''", @"'")}";
                            header.Add(keyName, keyValue, keyComment);
                        }
                    }
                }

                var metaData = new ImageMetaData();
                try {
                    metaData = header.ExtractMetaData();
                } catch (Exception ex) {
                    Logger.Error(ex.Message);
                }
                return imageDataFactory.CreateBaseImageData(pixels, width, height, 16, isBayered, metaData);

            } catch (AccessViolationException ex) {
                Logger.Error($"{nameof(FITS)} - Access Violation Exception occurred during cfitsio load!", ex);
                // Finally blocks are not executed after corrupted state exception
                if (fitsPtr != IntPtr.Zero) {
                    try {
                        CfitsioNative.fits_close_file(fitsPtr, out var status);
                    } catch (Exception) { }
                }
                if (buffer != IntPtr.Zero) {
                    Marshal.FreeHGlobal(buffer);
                }
                throw new Exception($"Unable to load FITS file from {source}");
            } finally {
                if (fitsPtr != IntPtr.Zero) {
                    CfitsioNative.fits_close_file(fitsPtr, out var status);
                }
                if (buffer != IntPtr.Zero) {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }

        public FITSHeader Header { get; }

        public FITSData Data { get; }

        /// <summary>
        /// Fills FITS Header Cards using all available ImageMetaData information
        /// </summary>
        /// <param name="metaData"></param>
        public void PopulateHeaderCards(ImageMetaData metaData) {
            this.Header.PopulateFromMetaData(metaData);
        }

        public void Write(Stream s) {
            this.Header.Write(s);

            var pipeline = ImagePipeline.Current;

            if (pipeline != null) {
                pipeline.WriteFitsData(this.Data.Data, s);
            } else {
                this.Data.Write(s);
            }

            long remainingBlockPadding = (long)Math.Ceiling((double)s.Position / (double)BLOCKSIZE) * (long)BLOCKSIZE - s.Position;
            byte zeroByte = 0;
            //Pad remaining FITS block with zero values
            for (int i = 0; i < remainingBlockPadding; i++) {
                s.WriteByte(zeroByte);
            }
        }

        /* Header card size Specification: http://archive.stsci.edu/fits/fits_standard/node29.html#SECTION00912100000000000000 */
        public const int HEADERCARDSIZE = 80;
        /* Blocksize specification: http://archive.stsci.edu/fits/fits_standard/node13.html#SECTION00810000000000000000 */
        public const int BLOCKSIZE = 2880;
        public const int BITPIX_BYTE = 8;
        public const int BITPIX_SHORT = 16;
        public const int BITPIX_INT = 32;
        public const int BITPIX_LONG = 64;
        public const int BITPIX_FLOAT = -32;
        public const int BITPIX_DOUBLE = -64;
    }
}