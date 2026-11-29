// Laboratory writer for the unchanged MIT upstream layout (see plugin/LICENSE).
// Never calls scs_telemetry_init and never opens a game mapping.
#include <cstddef>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <limits>
#include "scs-telemetry-common.hpp"

int main(int argc, char** argv) {
    if (argc != 2) return 2;
    std::printf("{\"revision\":%d,\"structSize\":%zu,\"mapSize\":%d,\"activeOffset\":%zu,\"pausedOffset\":%zu,\"timestampOffset\":%zu,\"revisionOffset\":%zu,\"gameOffset\":%zu,\"xOffset\":%zu,\"yOffset\":%zu,\"zOffset\":%zu}\n",
        PLUGIN_REVID, sizeof(scsTelemetryMap_t), SCS_PLUGIN_MMF_SIZE,
        offsetof(scsTelemetryMap_t, sdkActive), offsetof(scsTelemetryMap_t, paused),
        offsetof(scsTelemetryMap_t, time), offsetof(scsTelemetryMap_t, scs_values.telemetry_plugin_revision),
        offsetof(scsTelemetryMap_t, scs_values.game), offsetof(scsTelemetryMap_t, truck_dp.coordinateX),
        offsetof(scsTelemetryMap_t, truck_dp.coordinateY), offsetof(scsTelemetryMap_t, truck_dp.coordinateZ));
    for (int test = 0; test < 6; ++test) {
        alignas(scsTelemetryMap_t) char data[SCS_PLUGIN_MMF_SIZE] = {};
        auto* t = reinterpret_cast<scsTelemetryMap_t*>(data);
        t->sdkActive = true;
        t->paused = test == 3;
        t->time = 123456789ULL;
        t->scs_values.telemetry_plugin_revision = test == 2 ? 999 : PLUGIN_REVID;
        t->scs_values.game = test == 1 ? ATS : ETS2;
        t->scs_values.version_major = 1;
        t->scs_values.version_minor = 61;
        t->truck_dp.coordinateX = test == 4 ? 0.0 : 12345.125;
        t->truck_dp.coordinateY = test == 4 ? 0.0 : 67.5;
        t->truck_dp.coordinateZ = test == 4 ? 0.0 : -98765.75;
        if (test == 5) t->truck_dp.coordinateX = std::numeric_limits<double>::quiet_NaN();
        const char* names[] = {"ets2", "ats", "unknown-revision", "paused", "origin", "nonfinite"};
        std::ofstream out(std::string(argv[1]) + "/" + names[test] + ".bin", std::ios::binary);
        out.write(data, sizeof(data));
        if (!out) return 3;
    }
    return 0;
}
