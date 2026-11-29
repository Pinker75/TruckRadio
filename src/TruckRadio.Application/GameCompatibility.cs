// SPDX-License-Identifier: MPL-2.0
namespace TruckRadio.Application;

public static class GameCompatibility
{
    public static bool IsCandidate(Version version) => version.Major == 1 && version.Minor >= 14;

    public static string Describe(Version version) => version == new Version(1, 61, 1, 9)
        ? $"ETS2 {version} · проверена на практике"
        : $"ETS2 {version} · версия не проверена на практике";
}
