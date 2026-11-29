#pragma once
#include <windows.h>
#include <cstdint>
#include <cstddef>
#include <cstring>
#include <limits>

namespace truckradio {
struct alignas(8) Frame {
    uint32_t magic = 0x31525254;
    uint16_t protocol = 1, size = 128;
    uint32_t game = 1, pid = 0;
    int64_t sequence = 0, heartbeat = 0;
    uint8_t session[16]{};
    uint16_t major = 1, minor = 61, patch = 0, build = 0;
    uint32_t flags = 0, reserved = 0;
    double x = 0, z = 0;
    int64_t load = 0, teleport = 0;
    uint8_t padding[24]{};
    uint64_t end = 0x31444e4552525455ULL;
};
static_assert(sizeof(Frame) == 128 && alignof(Frame) == 8);
#define TR_OFFSET(field, value) static_assert(offsetof(Frame, field) == value)
TR_OFFSET(magic,0); TR_OFFSET(protocol,4); TR_OFFSET(size,6); TR_OFFSET(game,8);
TR_OFFSET(pid,12); TR_OFFSET(sequence,16); TR_OFFSET(heartbeat,24); TR_OFFSET(session,32);
TR_OFFSET(major,48); TR_OFFSET(minor,50); TR_OFFSET(patch,52); TR_OFFSET(build,54);
TR_OFFSET(flags,56); TR_OFFSET(reserved,60); TR_OFFSET(x,64); TR_OFFSET(z,72);
TR_OFFSET(load,80); TR_OFFSET(teleport,88); TR_OFFSET(padding,96); TR_OFFSET(end,120);
#undef TR_OFFSET

// RFC/network UUID byte order; never memcpy a Windows GUID to the wire.
inline void encodeGuid(const GUID& g, uint8_t* b) {
    for (int i=0; i<4; ++i) b[i] = uint8_t(g.Data1 >> (24-8*i));
    b[4]=uint8_t(g.Data2>>8); b[5]=uint8_t(g.Data2);
    b[6]=uint8_t(g.Data3>>8); b[7]=uint8_t(g.Data3);
    std::memcpy(b+8,g.Data4,8);
}

class Publisher {
    HANDLE mapping_ = nullptr;
    Frame* memory_ = nullptr;
    int64_t sequence_ = 0, heartbeat_ = -1;
    ULONGLONG epoch_ = 0;
public:
    Publisher() = default;
    Publisher(const Publisher&) = delete;
    Publisher& operator=(const Publisher&) = delete;
    ~Publisher() { close(); }
    bool open(const wchar_t* name) {
        if (mapping_) return false;
        mapping_ = CreateFileMappingW(INVALID_HANDLE_VALUE,nullptr,PAGE_READWRITE,0,sizeof(Frame),name);
        const auto error=GetLastError();
        if (!mapping_ || error==ERROR_ALREADY_EXISTS) { close(); return false; }
        memory_=static_cast<Frame*>(MapViewOfFile(mapping_,FILE_MAP_WRITE,0,0,sizeof(Frame)));
        if (!memory_) { close(); return false; }
        sequence_=0; heartbeat_=-1; epoch_=GetTickCount64();
        return true;
    }
    bool publish(Frame frame) {
        constexpr auto limit=std::numeric_limits<int64_t>::max();
        if (!memory_ || sequence_>limit-2 || heartbeat_==limit) return false;
        auto elapsed=GetTickCount64()-epoch_;
        if (elapsed>static_cast<ULONGLONG>(limit)) return false;
        frame.heartbeat=static_cast<int64_t>(elapsed);
        if (frame.heartbeat<=heartbeat_) frame.heartbeat=heartbeat_+1;
        auto* sequence=reinterpret_cast<volatile LONG64*>(&memory_->sequence);
        InterlockedExchange64(sequence,sequence_+1);
        std::memcpy(memory_,&frame,offsetof(Frame,sequence));
        std::memcpy(reinterpret_cast<char*>(memory_)+24,reinterpret_cast<const char*>(&frame)+24,sizeof(Frame)-24);
        InterlockedExchange64(sequence,sequence_+2);
        sequence_+=2; heartbeat_=frame.heartbeat;
        return true;
    }
    void close() {
        if (memory_) UnmapViewOfFile(memory_);
        if (mapping_) CloseHandle(mapping_);
        memory_=nullptr; mapping_=nullptr;
    }
};
}
