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
using NINA.Image.Interfaces;
using System;
using System.Threading;

namespace NINA.Image.Pipeline {

    /// <summary>
    /// Chooses between the pins image pipeline and the upstream NINA code paths.
    /// </summary>
    /// <remarks>
    /// The upstream classes stay compiled and unchanged. They are the reference that the pins
    /// pipeline must match, so equivalence tests and benchmarks run both paths side by side.
    /// The pins pipeline runs only once an implementation is registered (NINA.Performance).
    /// Setting the environment variable <c>PINS_LEGACY_IMAGE_PIPELINE=1</c> makes the
    /// upstream paths the default for the whole process, as a fallback in the field.
    /// </remarks>
    public static class ImagePipeline {
        private static readonly bool legacyByEnvironment =
            Environment.GetEnvironmentVariable("PINS_LEGACY_IMAGE_PIPELINE") == "1";

        private static readonly AsyncLocal<bool?> scopedOverride = new();

        private static volatile IImagePipeline registered;

        /// <summary>
        /// Gets the pins pipeline for the current call, or <see langword="null"/> when the upstream code paths run.
        /// </summary>
        public static IImagePipeline Current => (scopedOverride.Value ?? !legacyByEnvironment) ? registered : null;

        /// <summary>
        /// Gets whether the pins pipeline handles the current call.
        /// </summary>
        public static bool Optimized => Current != null;

        /// <summary>
        /// Converts a camera image array in [x, y] order into exposure data, through the pins pipeline when it is
        /// active and through <see cref="IExposureDataFactory.CreateFlipped2DExposureData"/> otherwise.
        /// </summary>
        public static IExposureData CreateFlipped2DExposureData(IExposureDataFactory factory, Array flipped2DArray, int bitDepth, bool isBayered, ImageMetaData metaData) {
            return Current?.CreateFlipped2DExposureData(factory, flipped2DArray, bitDepth, isBayered, metaData)
                ?? factory.CreateFlipped2DExposureData(flipped2DArray, bitDepth, isBayered, metaData);
        }

        /// <summary>
        /// Makes the pins pipeline available to the whole process.
        /// </summary>
        public static void Register(IImagePipeline implementation) {
            ArgumentNullException.ThrowIfNull(implementation);

            registered = implementation;
        }

        /// <summary>
        /// Selects a pipeline for the current async flow until the returned scope is disposed.
        /// </summary>
        /// <remarks>
        /// Tests and benchmarks use this to run the upstream reference and the pins pipeline
        /// on the same input. The choice flows into awaited calls and parallel work started
        /// inside the scope, and does not affect other threads.
        /// </remarks>
        /// <param name="optimized"><see langword="true"/> for the pins pipeline, <see langword="false"/> for the upstream code paths.</param>
        /// <returns>A scope that restores the previous choice when disposed.</returns>
        /// <exception cref="InvalidOperationException">The pins pipeline is requested but not registered.</exception>
        public static IDisposable Use(bool optimized) {
            if (optimized && registered == null) {
                // Otherwise a comparison would silently run the upstream code on both sides
                throw new InvalidOperationException("No pins image pipeline is registered. Call ImagePipeline.Register first.");
            }

            var previous = scopedOverride.Value;
            scopedOverride.Value = optimized;

            return new Scope(previous);
        }

        private sealed class Scope(bool? previous) : IDisposable {
            private bool disposed;

            public void Dispose() {
                if (disposed) {
                    return;
                }

                disposed = true;
                scopedOverride.Value = previous;
            }
        }
    }
}
