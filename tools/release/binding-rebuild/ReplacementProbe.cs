// SPDX-License-Identifier: LGPL-2.1-or-later
using System;
using System.IO;
using System.Runtime.CompilerServices;

internal static class ReplacementProbe
{
    [ModuleInitializer]
    internal static void Loaded()
    {
        var path = Environment.GetEnvironmentVariable("TRUCKRADIO_LGPL_PROBE");
        if (!string.IsNullOrEmpty(path)) File.WriteAllText(path, "Modified LibVLCSharp loaded");
    }
}
