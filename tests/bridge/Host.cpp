#include <windows.h>
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>
#include <fstream>
#include <thread>
#include "scssdk_telemetry.h"
#include "Protocol.h"

namespace {
struct Event { scs_telemetry_event_callback_t callback=nullptr; scs_context_t context=nullptr; } events[7];
struct Channel { std::string name; scs_value_type_t type; scs_telemetry_channel_callback_t callback; scs_context_t context; };
std::vector<Channel> channels;
std::string endpoint;
int failAt=0,registrations=0;
DWORD owner=0;
bool wrongThread=false;
SCSAPI_VOID logMessage(scs_log_type_t,const scs_string_t message) { endpoint=message; }
SCSAPI_RESULT registerEvent(scs_event_t id,scs_telemetry_event_callback_t callback,scs_context_t context) {
    wrongThread|=GetCurrentThreadId()!=owner;
    if(++registrations==failAt) return SCS_RESULT_generic_error;
    if(id<1||id>6||events[id].callback) return SCS_RESULT_invalid_parameter;
    events[id]={callback,context}; return SCS_RESULT_ok;
}
SCSAPI_RESULT unregisterEvent(scs_event_t id) { wrongThread|=GetCurrentThreadId()!=owner; events[id]={}; return SCS_RESULT_ok; }
SCSAPI_RESULT registerChannel(scs_string_t name,scs_u32_t index,scs_value_type_t type,scs_u32_t flags,scs_telemetry_channel_callback_t callback,scs_context_t context) {
    wrongThread|=GetCurrentThreadId()!=owner;
    if(++registrations==failAt) return SCS_RESULT_generic_error;
    if(index!=SCS_U32_NIL||flags!=3||channels.size()>=3) return SCS_RESULT_invalid_parameter;
    channels.push_back({name,type,callback,context}); return SCS_RESULT_ok;
}
SCSAPI_RESULT unregisterChannel(scs_string_t name,scs_u32_t,scs_value_type_t) {
    wrongThread|=GetCurrentThreadId()!=owner;
    for(auto i=channels.begin();i!=channels.end();++i) if(i->name==name) { channels.erase(i);return SCS_RESULT_ok; }
    return SCS_RESULT_not_found;
}
void emit(unsigned id,const void* info=nullptr) { if(events[id].callback) events[id].callback(id,info,events[id].context); }
void configuration(bool empty=false,bool malformed=false) {
    scs_named_value_t attributes[3]{};
    if(!empty) {
        attributes[0].name="head.position"; attributes[0].index=SCS_U32_NIL;
        attributes[0].value.type=malformed?SCS_VALUE_TYPE_double:SCS_VALUE_TYPE_fvector;
        attributes[0].value.value_fvector={0,0,0};
    }
    scs_telemetry_configuration_t config{"truck",attributes}; emit(5,&config);
}
void update(int n,const std::string& mode) {
    scs_telemetry_frame_start_t start{};
    if(mode=="load"||(mode=="stress"&&n%10000==0)) start.flags=SCS_TELEMETRY_FRAME_START_FLAG_timer_restart;
    emit(1,&start);
    if(mode=="ferry"||mode=="train"||(mode=="stress"&&n%15000==0)) {
        scs_telemetry_gameplay_event_t game{mode=="ferry"?"player.use.ferry":"player.use.train",nullptr}; emit(6,&game);
    }
    scs_value_t values[3]{};
    values[0].type=SCS_VALUE_TYPE_dplacement; values[0].value_dplacement.position.x=n; values[0].value_dplacement.position.z=-n;
    if(mode=="origin") values[0].value_dplacement.position={0,0,0};
    values[1].type=values[2].type=SCS_VALUE_TYPE_fplacement;
    if(mode=="head") {
        values[0].value_dplacement.orientation={0.25f,0.125f,0.0625f};
        values[1].value_fplacement.position={1,2,3}; values[1].value_fplacement.orientation={0.125f,0.0625f,0.03125f};
        values[2].value_fplacement.position={4,5,6};
    }
    if(mode=="nan") values[0].value_dplacement.position.y=__builtin_nan("");
    if(mode=="type") values[0].type=SCS_VALUE_TYPE_double;
    if(mode!="pause") for(unsigned i=0;i<channels.size();++i) {
        if(mode=="missing"&&i==2) continue;
        auto& c=channels[i]; c.callback(c.name.c_str(),SCS_U32_NIL,mode=="null"&&i==2?nullptr:&values[i],c.context);
    }
    emit(2);
}
unsigned eventTotal() { unsigned n=0; for(auto& e:events) n+=e.callback!=nullptr; return n; }
}

int main(int argc,char** argv) {
    SetErrorMode(SEM_FAILCRITICALERRORS|SEM_NOGPFAULTERRORBOX);
    if(argc<2) return 2;
    if(std::string(argv[1])=="fixture") {
        if(argc!=3) return 2;
        truckradio::Frame f; f.pid=4242; f.sequence=2; f.heartbeat=3; f.patch=1; f.build=9; f.flags=5; f.x=123.25;f.z=-456.5;
        GUID guid{0x00112233,0x4455,0x6677,{0x88,0x99,0xaa,0xbb,0xcc,0xdd,0xee,0xff}}; truckradio::encodeGuid(guid,f.session);
        std::ofstream out(argv[2],std::ios::binary); out.write(reinterpret_cast<const char*>(&f),sizeof(f)); return out?0:3;
    }
    HMODULE dll=LoadLibraryA(argv[1]); if(!dll) return 3;
    using Init=scs_result_t(*)(scs_u32_t,const scs_telemetry_init_params_t*);
    using Shutdown=void(*)();
    auto init=reinterpret_cast<Init>(GetProcAddress(dll,"scs_telemetry_init"));
    auto shutdown=reinterpret_cast<Shutdown>(GetProcAddress(dll,"scs_telemetry_shutdown"));
    if(!init||!shutdown) return 4;
    owner=GetCurrentThreadId();
    scs_telemetry_init_params_v101_t params{};
    params.common.game_name="Synthetic ETS2"; params.common.game_id="eut2";
    params.common.game_version=SCS_MAKE_VERSION(1,14); params.common.log=logMessage;
    params.register_for_event=registerEvent; params.unregister_from_event=unregisterEvent;
    params.register_for_channel=registerChannel; params.unregister_from_channel=unregisterChannel;
    const std::string mode=argc>2?argv[2]:"normal";
    if(mode=="ats") params.common.game_id="ats";
    if(mode=="schema") params.common.game_version=SCS_MAKE_VERSION(1,13);
    if(mode=="badparams") params.register_for_channel=nullptr;
    if(mode.rfind("fail",0)==0) failAt=std::stoi(mode.substr(4));
    auto result=init(mode=="api"?SCS_TELEMETRY_VERSION_1_00:SCS_TELEMETRY_VERSION_1_01,&params);
    // Endpoint has backslash; print as a plain line to avoid ambiguous JSON escaping.
    std::printf("%d %u %zu %d\n%s\n",result,eventTotal(),channels.size(),wrongThread,endpoint.c_str()); std::fflush(stdout);
    if(result!=SCS_RESULT_ok) { shutdown(); FreeLibrary(dll); return eventTotal()||!channels.empty()?5:0; }
    configuration(); emit(4); // Config load counter=1, then started.
    int n=0;
    char command[80]{};
    while(std::fgets(command,sizeof(command),stdin)) {
        std::string cmd=command; while(!cmd.empty()&&(cmd.back()=='\n'||cmd.back()=='\r')) cmd.pop_back();
        if(cmd=="close") break;
        if(cmd=="shutdown") { shutdown(); std::puts("STOPPED");std::fflush(stdout); continue; }
        if(cmd=="reinit") {
            shutdown(); registrations=0; endpoint.clear(); result=init(SCS_TELEMETRY_VERSION_1_01,&params);
            std::printf("%d\n%s\n",result,endpoint.c_str()); std::fflush(stdout); configuration();emit(4); continue;
        }
        if(cmd=="doubleinit") { std::printf("%d\n",init(SCS_TELEMETRY_VERSION_1_01,&params));std::fflush(stdout);continue; }
        if(cmd=="stress") {
            std::puts("FIRST");std::fflush(stdout);
            if(!std::fgets(command,sizeof(command),stdin)||std::string(command).rfind("SEEN",0)!=0) return 6;
            for(int i=1;i<=100000;++i) { update(i,"stress"); if(i%64==0) Sleep(0); }
            std::puts("DONE");std::fflush(stdout);continue;
        }
        if(cmd=="removed") configuration(true);
        if(cmd=="badconfig") configuration(false,true);
        if(cmd=="config") configuration();
        if(cmd=="pause") emit(3);
        if(cmd=="resume") emit(4);
        if(cmd=="wrongthread") { std::thread worker([] {update(999,"normal");}); worker.join(); }
        else update(++n,cmd);
        std::puts("FRAME");std::fflush(stdout);
    }
    shutdown(); shutdown();
    std::printf("CLOSED %u %zu %d\n",eventTotal(),channels.size(),wrongThread);std::fflush(stdout);
    FreeLibrary(dll); return 0;
}
