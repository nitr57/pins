// SPDX-License-Identifier: MPL-2.0

using System.Runtime.CompilerServices;

// Explicit because GenerateAssemblyInfo is off, which also drops <InternalsVisibleTo> items.
[assembly: InternalsVisibleTo("NINA.Test")]
