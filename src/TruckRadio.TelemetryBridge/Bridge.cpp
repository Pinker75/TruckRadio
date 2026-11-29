#include <windows.h>
#include <objbase.h>
#include <cstdio>
#include <cstring>
#include <limits>
#include "scssdk_telemetry.h"
#include "common/scssdk_telemetry_truck_common_channels.h"
#include "Protocol.h"
#include "HeadPosition.h"

namespace {
using namespace truckradio;
Publisher publisher;
Frame frame;
DWORD owner=0;
bool initialized=false, paused=true, configValid=false, worldValid=false, cabinValid=false, headValid=false;
scs_value_dplacement_t world{};
scs_value_fplacement_t cabin{},head{};
scs_value_fvector_t cabinConfig{},headConfig{};
scs_telemetry_unregister_from_event_t unregisterEvent=nullptr;
scs_telemetry_unregister_from_channel_t unregisterChannel=nullptr;
const char* channels[]={SCS_TELEMETRY_TRUCK_CHANNEL_world_placement,SCS_TELEMETRY_TRUCK_CHANNEL_cabin_offset,SCS_TELEMETRY_TRUCK_CHANNEL_head_offset};
const scs_value_type_t types[]={SCS_VALUE_TYPE_dplacement,SCS_VALUE_TYPE_fplacement,SCS_VALUE_TYPE_fplacement};
unsigned eventCount=0,channelCount=0;
bool sameThread() { return GetCurrentThreadId()==owner; }
void clearPosition() { worldValid=cabinValid=headValid=false; frame.flags&=~4u; }
void increment(int64_t& counter) {
    if (counter==std::numeric_limits<int64_t>::max()) { clearPosition(); initialized=false; }
    else ++counter;
}
bool actualVersion(Frame& result) {
    wchar_t path[32768]{};
    auto count=GetModuleFileNameW(nullptr,path,32768);
    if (!count || count>=32768) return false;
    DWORD ignored=0,size=GetFileVersionInfoSizeW(path,&ignored);
    if (!size || size>1024*1024) return false;
    auto* bytes=HeapAlloc(GetProcessHeap(),0,size);
    if (!bytes) return false;
    VS_FIXEDFILEINFO* info=nullptr; UINT length=0;
    bool ok=GetFileVersionInfoW(path,0,size,bytes)&&VerQueryValueW(bytes,L"\\",reinterpret_cast<void**>(&info),&length)
        &&length>=sizeof(VS_FIXEDFILEINFO)&&info->dwSignature==0xfeef04bd;
    if (ok) {
        result.major=HIWORD(info->dwFileVersionMS); result.minor=LOWORD(info->dwFileVersionMS);
        result.patch=HIWORD(info->dwFileVersionLS); result.build=LOWORD(info->dwFileVersionLS);
        ok=result.major==1&&result.minor>=14;
    }
    HeapFree(GetProcessHeap(),0,bytes); return ok;
}
void cleanup() {
    while (channelCount) { --channelCount; unregisterChannel(channels[channelCount],SCS_U32_NIL,types[channelCount]); }
    while (eventCount) unregisterEvent(eventCount--);
    publisher.close(); initialized=false; owner=0; clearPosition(); configValid=false;
}
SCSAPI_VOID channel(const scs_string_t, const scs_u32_t, const scs_value_t* const value,const scs_context_t context) {
    if (!initialized||!sameThread()) return;
    auto index=reinterpret_cast<uintptr_t>(context);
    if (index==0) { worldValid=value&&value->type==types[0]&&finite(value->value_dplacement); if(worldValid) world=value->value_dplacement; }
    if (index==1) { cabinValid=value&&value->type==types[1]&&finite(value->value_fplacement); if(cabinValid) cabin=value->value_fplacement; }
    if (index==2) { headValid=value&&value->type==types[2]&&finite(value->value_fplacement); if(headValid) head=value->value_fplacement; }
}
SCSAPI_VOID event(const scs_event_t id,const void* const info,const scs_context_t) {
    if (!initialized||!sameThread()) return;
    switch(id) {
    case SCS_TELEMETRY_EVENT_frame_start:
        if (!paused) clearPosition();
        if (info&&(static_cast<const scs_telemetry_frame_start_t*>(info)->flags&SCS_TELEMETRY_FRAME_START_FLAG_timer_restart)) {
            increment(frame.load); clearPosition();
        }
        break;
    case SCS_TELEMETRY_EVENT_frame_end: {
        double x=0,z=0;
        const bool valid=configValid&&worldValid&&cabinValid&&headValid&&headPosition(world,cabin,head,cabinConfig,headConfig,x,z);
        frame.flags=1u|(paused?2u:0u)|(valid?4u:0u);
        frame.x=valid?x:0; frame.z=valid?z:0;
        publisher.publish(frame); break;
    }
    case SCS_TELEMETRY_EVENT_paused: paused=true; break;
    case SCS_TELEMETRY_EVENT_started: paused=false; clearPosition(); break;
    case SCS_TELEMETRY_EVENT_configuration: {
        const auto* configuration=static_cast<const scs_telemetry_configuration_t*>(info);
        if(!configuration||!configuration->id||std::strcmp(configuration->id,"truck")) break;
        clearPosition(); configValid=false; cabinConfig={}; headConfig={};
        bool found=false, cabinOk=true;
        const auto* attr=configuration->attributes;
        if (!attr) break;
        for(unsigned i=0; i<4096&&attr[i].name; ++i) {
            if(!std::strcmp(attr[i].name,"head.position")) {
                found=attr[i].value.type==SCS_VALUE_TYPE_fvector&&finite(attr[i].value.value_fvector);
                if(found) headConfig=attr[i].value.value_fvector;
            }
            if(!std::strcmp(attr[i].name,"cabin.position")) {
                cabinOk=attr[i].value.type==SCS_VALUE_TYPE_fvector&&finite(attr[i].value.value_fvector);
                if(cabinOk) cabinConfig=attr[i].value.value_fvector;
            }
        }
        configValid=found&&cabinOk;
        increment(frame.load); break;
    }
    case SCS_TELEMETRY_EVENT_gameplay: {
        const auto* gameplay=static_cast<const scs_telemetry_gameplay_event_t*>(info);
        if(gameplay&&gameplay->id&&(!std::strcmp(gameplay->id,"player.use.ferry")||!std::strcmp(gameplay->id,"player.use.train"))) {
            increment(frame.teleport); clearPosition();
        }
        break;
    }
    }
}
}

extern "C" SCSAPI_RESULT scs_telemetry_init(const scs_u32_t version,const scs_telemetry_init_params_t* const params) {
    if(owner) return SCS_RESULT_already_registered;
    if(version!=SCS_TELEMETRY_VERSION_1_01) return SCS_RESULT_unsupported;
    if(!params) return SCS_RESULT_invalid_parameter;
    const auto& p=*static_cast<const scs_telemetry_init_params_v101_t*>(params);
    if(!p.common.game_id||std::strcmp(p.common.game_id,"eut2")||SCS_GET_MAJOR_VERSION(p.common.game_version)!=1||
        SCS_GET_MINOR_VERSION(p.common.game_version)<14) return SCS_RESULT_unsupported;
    if(!p.register_for_event||!p.unregister_from_event||!p.register_for_channel||!p.unregister_from_channel) return SCS_RESULT_invalid_parameter;
    frame=Frame{};
    if(!actualVersion(frame)) return SCS_RESULT_unsupported;
    GUID guid{};
    if(FAILED(CoCreateGuid(&guid))) return SCS_RESULT_generic_error;
    encodeGuid(guid,frame.session); frame.pid=GetCurrentProcessId();
    char hex[33]{}; for(int i=0;i<16;++i) std::snprintf(hex+2*i,3,"%02x",frame.session[i]);
#ifdef TRUCKRADIO_LAB
    constexpr const char* category="Lab";
#else
    constexpr const char* category="Telemetry";
#endif
    char name[160]{}; wchar_t wideName[160]{};
    std::snprintf(name,sizeof(name),"Local\\TruckRadio.%s.v1.ets2.%lu.%s",category,static_cast<unsigned long>(frame.pid),hex);
    if(!MultiByteToWideChar(CP_UTF8,0,name,-1,wideName,160)||!publisher.open(wideName)) return SCS_RESULT_generic_error;
    owner=GetCurrentThreadId(); paused=true; configValid=false; clearPosition();
    unregisterEvent=p.unregister_from_event; unregisterChannel=p.unregister_from_channel;
    for(scs_event_t i=1;i<=6;++i) {
        if(p.register_for_event(i,event,nullptr)!=SCS_RESULT_ok) { cleanup(); return SCS_RESULT_generic_error; }
        ++eventCount;
    }
    for(unsigned i=0;i<3;++i) {
        if(p.register_for_channel(channels[i],SCS_U32_NIL,types[i],SCS_TELEMETRY_CHANNEL_FLAG_each_frame|SCS_TELEMETRY_CHANNEL_FLAG_no_value,channel,reinterpret_cast<scs_context_t>(static_cast<uintptr_t>(i)))!=SCS_RESULT_ok) {
            cleanup(); return SCS_RESULT_generic_error;
        }
        ++channelCount;
    }
    initialized=true; publisher.publish(frame);
    if(p.common.log) p.common.log(SCS_LOG_TYPE_message,name);
    return SCS_RESULT_ok;
}
extern "C" SCSAPI_VOID scs_telemetry_shutdown() {
    if(!owner||!sameThread()) return;
    frame.flags=8; frame.x=frame.z=0; publisher.publish(frame); cleanup();
}
