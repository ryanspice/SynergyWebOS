#include "pad_profile.hpp"
#include "bridge_wire.hpp"
#include <openssl/ssl.h>
#include <openssl/err.h>
#include <openssl/x509.h>
#include <openssl/x509v3.h>
#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cstddef>
#include <csignal>
#include <cstdint>
#include <cstring>
#include <deque>
#include <fstream>
#include <filesystem>
#include <iostream>
#include <limits>
#include <memory>
#include <optional>
#include <span>
#include <sstream>
#include <stdexcept>
#include <string>
#include <vector>
#ifdef _WIN32
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <xinput.h>
using Socket=SOCKET;
using PollFd=WSAPOLLFD;
using AddressLength=int;
constexpr Socket InvalidSocket=INVALID_SOCKET;
#else
#include <arpa/inet.h>
#include <netinet/tcp.h>
#include <fcntl.h>
#include <poll.h>
#include <sys/socket.h>
#include <unistd.h>
#include <cerrno>
using Socket=int;
using PollFd=pollfd;
using AddressLength=socklen_t;
constexpr Socket InvalidSocket=-1;
#endif

namespace {
using bridge_wire::Bytes;
using bridge_wire::Framer;
using bridge_wire::PadCoalescer;
using bridge_wire::PadSample;
using bridge_wire::Queue;
using bridge_wire::QueueLimit;
using bridge_wire::framed;
using synergy::bridge::GamepadState;
using synergy::bridge::Slots;
constexpr std::int64_t ControllerRefreshMs=100;

enum class Reason { Configuration, Tls, Frame, Transport, Backpressure, Capture, Stopped };
constexpr const char* label(Reason reason){
    switch(reason){
        case Reason::Configuration:return "CONFIG";
        case Reason::Tls:return "TLS";
        case Reason::Frame:return "FRAME";
        case Reason::Transport:return "TRANSPORT";
        case Reason::Backpressure:return "BACKPRESSURE";
        case Reason::Capture:return "CAPTURE";
        case Reason::Stopped:return "STOPPED";
    }
    return "UNKNOWN";
}
struct BridgeError : std::runtime_error {
    Reason reason;
    BridgeError(Reason r,const char* what):std::runtime_error(what),reason(r){}
};
[[noreturn]] void fail(Reason reason,const char* message){throw BridgeError(reason,message);}
void report(const char* prefix,const std::exception& error){
    if(const auto* bridge=dynamic_cast<const BridgeError*>(&error))
        std::cerr<<prefix<<" ["<<label(bridge->reason)<<"] "<<bridge->what()<<'\n';
    else
        std::cerr<<prefix<<" "<<error.what()<<'\n';
}

std::atomic<bool> running=true;
std::int64_t now_ms(){return std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now().time_since_epoch()).count();}
void close_socket(Socket s){if(s!=InvalidSocket){
#ifdef _WIN32
    closesocket(s);
#else
    close(s);
#endif
}}
struct OwnedSocket {
    Socket value=InvalidSocket;
    explicit OwnedSocket(Socket s):value(s){}
    ~OwnedSocket(){close_socket(value);}
    OwnedSocket(const OwnedSocket&)=delete;
    OwnedSocket& operator=(const OwnedSocket&)=delete;
};
void nonblocking(Socket s){
#ifdef _WIN32
    u_long value=1;if(ioctlsocket(s,FIONBIO,&value)!=0)fail(Reason::Transport,"Cannot set nonblocking socket");
#else
    int value=fcntl(s,F_GETFL,0);if(value<0||fcntl(s,F_SETFL,value|O_NONBLOCK)<0)fail(Reason::Transport,"Cannot set nonblocking socket");
#endif
}
bool would_block(){
#ifdef _WIN32
    const int error=WSAGetLastError();return error==WSAEWOULDBLOCK||error==WSAEINPROGRESS||error==WSAEINTR;
#else
    return errno==EAGAIN||errno==EWOULDBLOCK||errno==EINPROGRESS||errno==EINTR;
#endif
}
int poll_sockets(PollFd* fds,int count,int timeout){
#ifdef _WIN32
    return WSAPoll(fds,static_cast<ULONG>(count),timeout);
#else
    return poll(fds,static_cast<nfds_t>(count),timeout);
#endif
}
void wait_socket(Socket socket,short events,std::int64_t deadline,const char* timeout){
    while(running){
        const auto left=deadline-now_ms();if(left<=0)fail(Reason::Transport,timeout);
        PollFd item{socket,events,0};
        int result=poll_sockets(&item,1,static_cast<int>(std::min<std::int64_t>(left,250)));
        if(result<0&&!would_block())fail(Reason::Transport,"Socket poll failed");
        if(result>0){
            if(item.revents&events)return;
            if(item.revents&(POLLERR|POLLHUP|POLLNVAL))fail(Reason::Transport,"Socket closed");
        }
    }
    fail(Reason::Stopped,"Bridge stopped");
}
unsigned number(const std::string& text,unsigned low,unsigned high){
    std::size_t used=0;unsigned long value=std::stoul(text,&used);
    if(used!=text.size()||value<low||value>high)fail(Reason::Configuration,"Invalid numeric argument");
    return static_cast<unsigned>(value);
}
struct Options {
    std::string ca,cert,key,pin,listen="127.0.0.1",fixture,controllers;
    std::string upstream_cert,upstream_key,upstream_pin,upstream_host="127.0.0.1";
    unsigned port=24801,upstream_port=24800;
};
bool valid_pin(const std::string& pin){
    return pin.size()==64&&pin.find_first_not_of("0123456789abcdefABCDEF")==std::string::npos;
}
Options options(int argc,char** argv){
    Options o;
    for(int i=1;i<argc;++i){
        const std::string key=argv[i];
        if(i+1>=argc)fail(Reason::Configuration,"Option requires a value");
        const std::string value=argv[++i];
        if(key=="--ca")o.ca=value;else if(key=="--cert")o.cert=value;
        else if(key=="--key")o.key=value;else if(key=="--client-sha256")o.pin=value;
        else if(key=="--listen")o.listen=value;else if(key=="--fixture")o.fixture=value;
        else if(key=="--controllers")o.controllers=value;
        else if(key=="--port")o.port=number(value,1,65535);
        else if(key=="--upstream-port")o.upstream_port=number(value,1,65535);
        else if(key=="--upstream-host"){
            if(value.empty())fail(Reason::Configuration,"Empty upstream host");
            o.upstream_host=value;
        }
        else if(key=="--upstream-cert"||key=="--upstream-key"||key=="--upstream-server-sha256"){
            if(value.empty())fail(Reason::Configuration,"Empty upstream TLS option");
            if(key=="--upstream-cert")o.upstream_cert=value;
            else if(key=="--upstream-key")o.upstream_key=value;
            else o.upstream_pin=value;
        }
        else fail(Reason::Configuration,"Unknown option");
    }
    if(o.ca.empty()||o.cert.empty()||o.key.empty()||o.pin.size()!=64)fail(Reason::Configuration,"CA, server certificate/key and exact client SHA-256 pin required");
    if(!valid_pin(o.pin))fail(Reason::Configuration,"Invalid client certificate pin");
    if(!o.upstream_cert.empty()||!o.upstream_key.empty()||!o.upstream_pin.empty()){
        if(o.upstream_cert.empty()||o.upstream_key.empty()||!valid_pin(o.upstream_pin))
            fail(Reason::Configuration,"Upstream TLS requires client certificate/key and exact server SHA-256 pin");
    }
    in_addr address{};if(inet_pton(AF_INET,o.listen.c_str(),&address)!=1)fail(Reason::Configuration,"Listen address must be numeric IPv4");
    const auto ip=ntohl(address.s_addr);
    const bool loop=(ip>>24)==127;
    // 0xac1 is the top 12 bits of 172.16.0.0/12; 0xc0a8 is 192.168.0.0/16.
    if(!loop&&(ip>>24)!=10&&(ip>>20)!=0xac1&&(ip>>16)!=0xc0a8)fail(Reason::Configuration,"Listen address must be private LAN or loopback");
    if(!o.fixture.empty()&&!loop)fail(Reason::Configuration,"Synthetic fixture capture is loopback-only");
    in_addr upstream{};if(inet_pton(AF_INET,o.upstream_host.c_str(),&upstream)!=1)fail(Reason::Configuration,"Upstream host must be numeric IPv4");
    const auto upstream_ip=ntohl(upstream.s_addr);
    // Dragon may bind its Core listener to a LAN/Tailscale address instead of
    // loopback. A non-loopback upstream is allowed only with pinned upstream
    // TLS; plaintext relay stays loopback-only.
    if((upstream_ip>>24)!=127&&o.upstream_pin.empty())
        fail(Reason::Configuration,"Non-loopback upstream requires upstream TLS pinning");
#ifndef _WIN32
    if(o.fixture.empty())fail(Reason::Configuration,"Real capture requires Windows XInput; Linux supports loopback fixtures only");
#endif
    return o;
}

// Fixture mode is re-read while focused because the loopback tests atomically
// replace the fixture to drive capture changes.  This intentional live-reload
// behavior is why the file is not cached between 8 ms samples.
std::array<GamepadState,4> capture(const Options& o){
    std::array<GamepadState,4> result{};
    if(!o.fixture.empty()){
        std::ifstream file(o.fixture);if(!file)fail(Reason::Capture,"Cannot read synthetic controller fixture");
        std::string line;unsigned lines=0;
        while(std::getline(file,line)){
            if(++lines>4||line.size()>256)fail(Reason::Capture,"Invalid fixture size");
            std::istringstream row(line);int slot,connected,buttons,lx,ly,rx,ry,lt,rt;std::string extra;
            if(!(row>>slot>>connected>>buttons>>lx>>ly>>rx>>ry>>lt>>rt)||(row>>extra)||slot<0||slot>3||connected<0||connected>1||buttons<0||buttons>65535||
               lx<-32768||lx>32767||ly<-32768||ly>32767||rx<-32768||rx>32767||ry<-32768||ry>32767||lt<0||lt>255||rt<0||rt>255)
                fail(Reason::Capture,"Invalid controller fixture state");
            GamepadState state{};state.connected=connected!=0;state.buttons=static_cast<std::uint16_t>(buttons);
            state.lx=static_cast<std::int16_t>(lx);state.ly=static_cast<std::int16_t>(ly);state.rx=static_cast<std::int16_t>(rx);state.ry=static_cast<std::int16_t>(ry);
            state.lt=static_cast<std::uint8_t>(lt);state.rt=static_cast<std::uint8_t>(rt);
            result[static_cast<std::size_t>(slot)]=state;
        }
        return result;
    }
#ifdef _WIN32
    auto flip=[](SHORT value){return static_cast<std::int16_t>(value==std::numeric_limits<SHORT>::min()?32767:-static_cast<int>(value));};
    for(DWORD slot=0;slot<4;++slot){
        XINPUT_STATE state{};
        const DWORD error=XInputGetState(slot,&state);
        if(error==ERROR_DEVICE_NOT_CONNECTED)continue;
        if(error!=ERROR_SUCCESS)fail(Reason::Capture,"XInput capture failed");
        auto& out=result[slot];const auto& in=state.Gamepad;
        out.connected=true;out.buttons=static_cast<std::uint16_t>(in.wButtons&0xf3ffu);
        out.lx=in.sThumbLX;out.ly=flip(in.sThumbLY);out.rx=in.sThumbRX;out.ry=flip(in.sThumbRY);
        out.lt=in.bLeftTrigger;out.rt=in.bRightTrigger;
    }
#endif
    return result;
}

// Reads controllers.cfg at most twice a second while the TV has focus, so the
// tray can reroute or retune a connected pad without restarting the bridge.
class PadControl {
    std::filesystem::path path_;
    pad_profile::Filter filter_;
    std::string last_="v1\n";
    std::int64_t next_=0;
public:
    explicit PadControl(const Options& o){
        if(!o.controllers.empty())path_=std::filesystem::path(o.controllers);
#ifdef _WIN32
        else if(o.fixture.empty()){
            wchar_t base[MAX_PATH]{};
            const auto size=GetEnvironmentVariableW(L"LOCALAPPDATA",base,MAX_PATH);
            if(size&&size<MAX_PATH)path_=std::filesystem::path(base)/L"DragonConnect"/L"controllers.cfg";
        }
#endif
    }
    void apply(std::array<GamepadState,4>& states,std::int64_t now){
        if(!path_.empty()&&now>=next_){
            next_=now+500;
            std::string text="v1\n";std::error_code error;
            if(std::filesystem::exists(path_,error)||error){
                std::ifstream file(path_,std::ios::binary);
                std::array<char,1025> bytes{};file.read(bytes.data(),static_cast<std::streamsize>(bytes.size()));
                text.assign(bytes.data(),static_cast<std::size_t>(file.gcount()));
            }
            // A partial or invalid file keeps the last good settings.
            if(text!=last_)if(const auto next=pad_profile::parse(text)){filter_.set(*next);last_=text;}
        }
        filter_.apply(states);
    }
};

using Context=std::unique_ptr<SSL_CTX,decltype(&SSL_CTX_free)>;
using Stream=std::unique_ptr<SSL,decltype(&SSL_free)>;
Context context(const SSL_METHOD* method,const std::string& cert,const std::string& key){
    Context ctx(SSL_CTX_new(method),SSL_CTX_free);
    if(!ctx)fail(Reason::Tls,"Cannot create TLS context");
    SSL_CTX_set_default_passwd_cb(ctx.get(),[](char*,int,int,void*){return 0;});
    if(SSL_CTX_set_min_proto_version(ctx.get(),TLS1_2_VERSION)!=1||
       SSL_CTX_use_certificate_chain_file(ctx.get(),cert.c_str())!=1||
       SSL_CTX_use_PrivateKey_file(ctx.get(),key.c_str(),SSL_FILETYPE_PEM)!=1||SSL_CTX_check_private_key(ctx.get())!=1)
        fail(Reason::Tls,"Invalid TLS pairing files");
    return ctx;
}
bool matches_pin(const X509* cert,const std::string& pin){
    std::array<unsigned char,32> digest{},expected{};
    unsigned size=0;
    if(!cert||X509_digest(cert,EVP_sha256(),digest.data(),&size)!=1||size!=digest.size())return false;
    auto nibble=[](char c){return c>='0'&&c<='9'?c-'0':c>='a'&&c<='f'?c-'a'+10:c-'A'+10;};
    for(std::size_t i=0;i<expected.size();++i)
        expected[i]=static_cast<unsigned char>((nibble(pin[2*i])<<4)|nibble(pin[2*i+1]));
    return CRYPTO_memcmp(expected.data(),digest.data(),digest.size())==0;
}
int verify_upstream(X509_STORE_CTX* verification,void* argument){
    X509* cert=X509_STORE_CTX_get0_cert(verification);
    const auto& pin=*static_cast<const std::string*>(argument);
    // The operator's exact leaf pin is the trust anchor for Dragon's
    // self-signed identity. Check it during TLS, before sending the client cert.
    if(matches_pin(cert,pin)&&X509_check_purpose(cert,X509_PURPOSE_SSL_SERVER,0)==1&&
       X509_cmp_current_time(X509_get0_notBefore(cert))<0&&X509_cmp_current_time(X509_get0_notAfter(cert))>0){
        X509_STORE_CTX_set_error(verification,X509_V_OK);
        return 1;
    }
    X509_STORE_CTX_set_error(verification,X509_V_ERR_APPLICATION_VERIFICATION);
    return 0;
}
Stream stream(SSL_CTX* ctx,Socket socket){
    Stream ssl(SSL_new(ctx),SSL_free);
    if(!ssl||static_cast<std::uint64_t>(socket)>static_cast<std::uint64_t>(std::numeric_limits<int>::max())||
       SSL_set_fd(ssl.get(),static_cast<int>(socket))!=1)
        fail(Reason::Tls,"Cannot create TLS stream");
    return ssl;
}
short tls_retry_event(int error,const char* failure){
    if(error==SSL_ERROR_WANT_READ)return POLLIN;
    if(error==SSL_ERROR_WANT_WRITE)return POLLOUT;
    fail(Reason::Tls,failure);
}
void authenticate(SSL* ssl,const Options& o,Socket socket){
    const auto deadline=now_ms()+5000;
    for(;;){
        ERR_clear_error();int rc=SSL_accept(ssl);if(rc==1)break;
        const int error=SSL_get_error(ssl,rc);
        wait_socket(socket,tls_retry_event(error,"TV TLS authentication failed"),deadline,"TV TLS handshake deadline");
    }
    X509* cert=SSL_get0_peer_certificate(ssl);
    if(!cert||SSL_get_verify_result(ssl)!=X509_V_OK)
        fail(Reason::Tls,"TV client certificate required");
    if(!matches_pin(cert,o.pin))fail(Reason::Tls,"TV certificate pin mismatch");
}
void authenticate_upstream(SSL* ssl,Socket socket){
    const auto deadline=now_ms()+5000;
    for(;;){
        ERR_clear_error();
        const int rc=SSL_connect(ssl);
        if(rc==1)return;
        wait_socket(socket,tls_retry_event(SSL_get_error(ssl,rc),"Upstream TLS authentication failed"),deadline,"Core TLS handshake deadline");
    }
}

void observe_frames(Framer& framer,std::span<const std::uint8_t> data,bridge_wire::FrameDeadline* deadline=nullptr){
    try{
        const bool completed=framer.consume(data);
        if(deadline)deadline->received(framer,completed,now_ms());
    }
    catch(const bridge_wire::FrameError& error){fail(Reason::Frame,error.what());}
}

void relay(SSL* ssl,Socket tv,Socket core,SSL* upstream,const Options& o){
    Queue to_tv,to_core;Framer observed,delivered,client_frames;
    PadCoalescer pads;
    bridge_wire::PadClassicArbiter arbiter;
    std::array<GamepadState,4> previous{};
    std::array<std::int64_t,4> refreshed{};
    bool initialized=false;std::uint32_t previous_capture=0;std::uint64_t sequence=0;

    // A controller packet handed to OpenSSL is frozen here.  Its exact bytes
    // are retried until completion; focus loss never cancels or replaces it.
    struct Inflight { PadSample sample; Bytes bytes; };
    std::optional<Inflight> inflight;

    // Session diagnostics: write-call and retry counts plus peak queue depth.
    // Printed once when the session ends, including on failure, so hosts and
    // fixtures can record CPU/write behaviour without a profiler.
    struct Stats {
        unsigned long long classic_writes=0,pad_writes=0,tls_retries=0,classic_retries=0;
        std::size_t peak_queue=0;
        ~Stats(){
            std::cerr<<"Relay stats: classic_writes="<<classic_writes<<" controller_writes="<<pad_writes
                <<" tls_retries="<<tls_retries<<" classic_write_retries="<<classic_retries
                <<" peak_queue_bytes="<<peak_queue<<'\n';
        }
    } stats;

    enum class Write { None,Classic,Pad };Write pending=Write::None;
    bool write_ready=true;short read_want=POLLIN,write_want=POLLOUT;
    bool core_write_waiting=false;
    short core_read_want=POLLIN,core_write_want=POLLOUT,core_ready=0;
    // A classic write length is frozen when the write is selected and stays
    // fixed across OpenSSL WANT_READ/WANT_WRITE retries.  The delivered framer
    // and to_tv queue do not change while a write is pending, so neither the
    // buffer address nor its contents move under the in-flight operation.  The
    // frozen bytes are kept (bounded by one receive chunk) purely so the
    // invariant is checked on every retry instead of being assumed.
    std::size_t classic_len=0;
    const std::uint8_t* classic_data=nullptr;
    Bytes classic_frozen;
    std::int64_t next_sample=0;
    PadControl pad_control(o);
    std::int64_t tv_progress=now_ms(),core_progress=now_ms();
    bridge_wire::FrameDeadline core_frame,tv_frame;
    std::array<std::uint8_t,16384> buffer{},core_buffer{};
    while(running){
        const auto now=now_ms();
        const bool focus=observed.active&&delivered.active&&observed.capture==delivered.capture;

        if(!focus){
            // Only unsent samples are discarded; an in-flight TLS write keeps
            // its buffer stable until it completes or the transport fails.
            pads.focus_lost();initialized=false;previous_capture=0;
        }else if(previous_capture!=observed.capture){
            pads.focus_lost();previous={};refreshed={};initialized=false;previous_capture=observed.capture;
        }

        if(focus&&now>=next_sample){
            auto states=capture(o);
            pad_control.apply(states,now);
            for(std::size_t slot=0;slot<Slots;++slot){
                if(!initialized||states[slot]!=previous[slot]||(states[slot].connected&&now-refreshed[slot]>=ControllerRefreshMs)){
                    try{pads.observe(static_cast<std::uint8_t>(slot),observed.capture,states[slot],now);}
                    catch(const bridge_wire::PadQueueOverflow&){fail(Reason::Backpressure,"Controller event queue budget exceeded");}
                    previous[slot]=states[slot];refreshed[slot]=now;
                }
            }
            initialized=true;next_sample=now+bridge_wire::ControllerSampleIntervalMs;
        }
        // Never replay presses that sat in the queue long enough to be stale;
        // safety edges (release/neutral/disconnect) survive pruning.
        pads.prune_stale(now);

        // Transport progress, partial-frame progress and the overall transfer
        // budget are independent policies.  Bytes arriving reset the stall
        // timer even if the frame has not reached a boundary yet.
        if(core_frame.stalled(now))fail(Reason::Frame,"Partial classic frame stalled");
        if(core_frame.expired(now))fail(Reason::Frame,"Classic frame transfer deadline");
        if(tv_frame.stalled(now))fail(Reason::Frame,"Partial client frame stalled");
        if(tv_frame.expired(now))fail(Reason::Frame,"Client frame transfer deadline");

        if(pending==Write::None&&to_tv.empty()&&pads.empty()&&!inflight)tv_progress=now;
        if(to_core.empty())core_progress=now;
        stats.peak_queue=std::max(stats.peak_queue,to_tv.bytes);
        const auto budget=bridge_wire::relay_progress_ms(observed.active||delivered.active||inflight.has_value());
        if(now-tv_progress>=budget)fail(Reason::Backpressure,"TV write stalled");
        if(now-core_progress>=budget)fail(Reason::Backpressure,"Core write stalled");

        // Select the next TLS write.  An in-flight controller write resumes
        // first so it is never replaced mid-transmission.
        if(pending==Write::None){
            if(inflight){pending=Write::Pad;}  // finish the frozen write first
            else{
                const auto choice=arbiter.choose(focus&&delivered.boundary()&&!pads.empty(),!to_tv.empty());
                if(choice==bridge_wire::PadClassicArbiter::Choice::Pad){
                    auto sample=pads.take_next();
                    if(sequence==std::numeric_limits<std::uint64_t>::max())fail(Reason::Capture,"Controller sequence exhausted");
                    synergy::bridge::GamepadPacket p{static_cast<std::uint8_t>(sample->slot),sample->capture,++sequence,sample->state};
                    const auto encoded=synergy::bridge::encode_gamepad(p);
                    if(!encoded)fail(Reason::Capture,"Invalid captured controller state");
                    inflight=Inflight{*sample,framed(*encoded)};
                    write_ready=true;pending=Write::Pad;
                }else if(choice==bridge_wire::PadClassicArbiter::Choice::Classic){
                    // Expose the next classic frame boundary as the scheduling
                    // opportunity so sustained classic traffic cannot keep the
                    // delivered framer permanently mid-frame and starve the
                    // controller path.  The length, address and bytes are frozen
                    // for this write so a retry can never re-derive a different
                    // operation from newer queue contents.
                    const auto front=to_tv.front();
                    classic_len=bridge_wire::classic_write_to_boundary(delivered,front);
                    classic_data=front.data();
                    classic_frozen.assign(front.begin(),front.begin()+static_cast<std::ptrdiff_t>(classic_len));
                    pending=Write::Classic;write_ready=true;
                }
            }
        }

        // WritePending: attempt once, then wait for the requested readiness
        // instead of retrying a backpressured socket on every loop iteration.
        if(pending!=Write::None&&write_ready){
            std::span<const std::uint8_t> data;
            if(pending==Write::Pad){
                data=std::span<const std::uint8_t>(inflight->bytes);++stats.pad_writes;
            }else{
                data=to_tv.front().subspan(0,classic_len);++stats.classic_writes;
                // Verify the retry invariant rather than trusting it: the same
                // address, length and bytes must survive every retry even while
                // further classic data queues behind this write.
                if(data.data()!=classic_data||data.size()!=classic_len||
                   !std::equal(classic_frozen.begin(),classic_frozen.end(),data.begin()))
                    fail(Reason::Tls,"Classic write buffer changed across retry");
            }
            ERR_clear_error();const int rc=SSL_write(ssl,data.data(),static_cast<int>(data.size()));
            if(rc>0){
                if(static_cast<std::size_t>(rc)!=data.size())fail(Reason::Tls,"Unexpected partial TLS write");
                if(pending==Write::Classic){observe_frames(delivered,data);to_tv.consume(static_cast<std::size_t>(rc));}
                else{pads.mark_sent(inflight->sample);inflight.reset();}
                pending=Write::None;write_ready=true;write_want=POLLOUT;tv_progress=now_ms();
            }else{
                ++stats.tls_retries;if(pending==Write::Classic)++stats.classic_retries;
                write_want=tls_retry_event(SSL_get_error(ssl,rc),"TV TLS write failed");
                write_ready=false;
            }
        }

        if(!to_core.empty()&&core_read_want!=POLLOUT&&
           (!core_write_waiting||(core_ready&core_write_want))){
            // Queue::front stays at the same address and length across TLS write retries.
            const auto data=to_core.front();
            if(upstream)ERR_clear_error();
            const int rc=upstream?SSL_write(upstream,data.data(),static_cast<int>(data.size())):
                static_cast<int>(send(core,reinterpret_cast<const char*>(data.data()),static_cast<int>(data.size()),0));
            if(rc>0){
                core_write_waiting=false;core_write_want=POLLOUT;
                to_core.consume(static_cast<std::size_t>(rc));core_progress=now_ms();
            }else if(upstream){
                core_write_waiting=true;
                core_write_want=tls_retry_event(SSL_get_error(upstream,rc),"Upstream TLS write failed");
            }else if(rc==0||!would_block())fail(Reason::Transport,"Upstream write failed");
        }

        const bool can_read_tv=pending==Write::None&&to_core.bytes<=QueueLimit-buffer.size();
        const bool buffered=can_read_tv&&SSL_pending(ssl)>0;
        short tv_events=0;
        if(can_read_tv)tv_events|=read_want;
        if(pending!=Write::None&&!write_ready)tv_events|=write_want;
        const bool can_read_core=!core_write_waiting&&to_tv.bytes<=QueueLimit-core_buffer.size();
        const bool core_buffered=upstream&&can_read_core&&core_read_want==POLLIN&&SSL_pending(upstream)>0;
        short core_events=can_read_core?core_read_want:0;
        if(!to_core.empty()&&core_read_want!=POLLOUT)core_events|=core_write_want;
        std::array<PollFd,2> fds{{{tv,tv_events,0},{core,core_events,0}}};
        // Drain immediately when unblocked work remains.  A write that returned
        // WANT_WRITE is excluded so a backpressured socket is never spun on.
        const bool more_work=pending==Write::None&&(!to_tv.empty()||(focus&&delivered.boundary()&&!pads.empty()));
        int timeout=buffered||core_buffered||more_work?0:focus?static_cast<int>(std::max<std::int64_t>(0,std::min<std::int64_t>(next_sample-now_ms(),250))):250;
        core_ready=0;
        const int rc=poll_sockets(fds.data(),2,timeout);
        if(rc<0){if(would_block())continue;fail(Reason::Transport,"Relay poll failed");}
        core_ready=fds[1].revents;
        constexpr short closed=POLLERR|POLLHUP|POLLNVAL;
        if((fds[0].revents&closed)&&(fds[1].revents&closed))fail(Reason::Transport,"Both relay sockets closed");
        if(fds[0].revents&closed)fail(Reason::Transport,"TV relay socket closed");
        if(fds[1].revents&closed)fail(Reason::Transport,"Core relay socket closed");
        if(pending!=Write::None&&(fds[0].revents&write_want))write_ready=true;

        if(can_read_tv&&(buffered||(fds[0].revents&read_want))){
            ERR_clear_error();const int count=SSL_read(ssl,buffer.data(),static_cast<int>(buffer.size()));
            if(count>0){
                const std::span<const std::uint8_t> data(buffer.data(),static_cast<std::size_t>(count));
                observe_frames(client_frames,data,&tv_frame);
                to_core.push(Bytes(data.begin(),data.end()));read_want=POLLIN;
            }else{
                read_want=tls_retry_event(SSL_get_error(ssl,count),"TV TLS read closed");
            }
        }
        if(can_read_core&&(core_buffered||(core_ready&core_read_want))){
            if(upstream)ERR_clear_error();
            const int count=upstream?SSL_read(upstream,core_buffer.data(),static_cast<int>(core_buffer.size())):
                static_cast<int>(recv(core,reinterpret_cast<char*>(core_buffer.data()),static_cast<int>(core_buffer.size()),0));
            if(count>0){
                core_read_want=POLLIN;
                const std::span<const std::uint8_t> data(core_buffer.data(),static_cast<std::size_t>(count));
                observe_frames(observed,data,&core_frame);to_tv.push(Bytes(data.begin(),data.end()));
            }else if(upstream){
                core_read_want=tls_retry_event(SSL_get_error(upstream,count),"Upstream TLS read closed");
            }else if(count==0||!would_block())fail(Reason::Transport,"Upstream closed");
        }
    }
}

// SO_SNDBUF is best effort: the kernel may refuse the request, round it up or
// (on Linux) double it, so the effective size is read back and reported instead
// of being described as a guaranteed limit.  Failure to bound the buffer is a
// hardening loss, not a session failure.
void bound_send_buffer(Socket tv){
    constexpr int Requested=16384;
    if(setsockopt(tv,SOL_SOCKET,SO_SNDBUF,reinterpret_cast<const char*>(&Requested),static_cast<AddressLength>(sizeof(Requested)))!=0){
        std::cerr<<"TV send buffer: 16384 request refused; kernel default retained\n";return;
    }
    int effective=0;AddressLength length=static_cast<AddressLength>(sizeof(effective));
    if(getsockopt(tv,SOL_SOCKET,SO_SNDBUF,reinterpret_cast<char*>(&effective),&length)!=0){
        std::cerr<<"TV send buffer: 16384 request applied; effective size unavailable\n";return;
    }
    std::cerr<<"TV send buffer: requested 16384, effective "<<effective<<" bytes (best effort)\n";
}
void low_latency(Socket socket){
    // Short TLS messages (including keepalive replies) must not wait for a
    // delayed ACK of the previous frame. Keep the existing bounded queues.
    const int yes=1;
    if(setsockopt(socket,IPPROTO_TCP,TCP_NODELAY,reinterpret_cast<const char*>(&yes),sizeof(yes))!=0)
        std::cerr<<"TCP_NODELAY unavailable; retaining default pacing\n";
}
void session(SSL_CTX* ctx,SSL_CTX* upstream_ctx,Socket tv,const Options& o){
    low_latency(tv);
    nonblocking(tv);
    // Bound the TV send buffer so a slow reader applies TCP backpressure
    // instead of the kernel absorbing an unbounded backlog.  This keeps the
    // relay within a small in-flight window and lets controller arbitration
    // interleave with classic delivery at the reader's pace.
    bound_send_buffer(tv);
    auto ssl=stream(ctx,tv);
    authenticate(ssl.get(),o,tv);
    OwnedSocket core(socket(AF_INET,SOCK_STREAM,IPPROTO_TCP));
    if(core.value==InvalidSocket)fail(Reason::Transport,"Cannot open upstream socket");
    nonblocking(core.value);sockaddr_in address{};address.sin_family=AF_INET;address.sin_port=htons(static_cast<std::uint16_t>(o.upstream_port));
    if(inet_pton(AF_INET,o.upstream_host.c_str(),&address.sin_addr)!=1)fail(Reason::Configuration,"Upstream host must be numeric IPv4");
    if(connect(core.value,reinterpret_cast<const sockaddr*>(&address),static_cast<AddressLength>(sizeof(address)))!=0&&!would_block())fail(Reason::Transport,"Upstream connect failed");
    wait_socket(core.value,POLLOUT,now_ms()+5000,"Core TCP connect deadline");
    int error=0;
#ifdef _WIN32
    int length=sizeof(error);
#else
    socklen_t length=sizeof(error);
#endif
    if(getsockopt(core.value,SOL_SOCKET,SO_ERROR,reinterpret_cast<char*>(&error),&length)!=0||error)fail(Reason::Transport,"Upstream unavailable");
    low_latency(core.value);
    Stream upstream(nullptr,SSL_free);
    if(upstream_ctx){
        upstream=stream(upstream_ctx,core.value);
        authenticate_upstream(upstream.get(),core.value);
    }
    relay(ssl.get(),tv,core.value,upstream.get(),o);
}
}

// Preserve a bounded, payload-free history even under CREATE_NO_WINDOW.
// Only BridgeError messages (constant strings) are eligible for persistence.
void session_end(const std::exception& error,std::int64_t started){
    report("Session end:",error);
#ifdef _WIN32
    const auto* reason=dynamic_cast<const BridgeError*>(&error);
    if(!reason)return;
    wchar_t base[MAX_PATH]{};
    const auto size=GetEnvironmentVariableW(L"LOCALAPPDATA",base,MAX_PATH);
    if(!size||size>=MAX_PATH)return;
    const auto dir=std::wstring(base)+L"\\DragonConnect";
    if(!CreateDirectoryW(dir.c_str(),nullptr)&&GetLastError()!=ERROR_ALREADY_EXISTS)return;
    const auto path=dir+L"\\bridge-events.log";
    WIN32_FILE_ATTRIBUTE_DATA info{};
    const bool reset=GetFileAttributesExW(path.c_str(),GetFileExInfoStandard,&info)&&
        (info.nFileSizeHigh||info.nFileSizeLow>=65536);
    std::ofstream log(std::filesystem::path(path),reset?std::ios::trunc:std::ios::app);
    const auto utc=std::chrono::system_clock::to_time_t(std::chrono::system_clock::now());
    log<<utc<<" duration_ms="<<now_ms()-started<<" ["<<label(reason->reason)<<"] "<<reason->what()<<'\n';
#else
    (void)started;
#endif
}

int main(int argc,char** argv){
    if(argc==2&&(std::string(argv[1])=="--help"||std::string(argv[1])=="--version")){
        std::cout<<"Synergy input bridge 0.4.2\n--ca PEM --cert PEM --key PEM --client-sha256 HEX [--listen PRIVATE_IPV4] [--port 24801] [--upstream-port 24800] [--fixture FILE] [--controllers FILE]\nOptional upstream TLS: --upstream-cert PEM --upstream-key PEM --upstream-server-sha256 HEX [--upstream-host IPV4]\nXInput forwarding while TV focus is captured; PC-side controller suppression is not provided.\n";return 0;
    }
#ifdef _WIN32
    WSADATA data{};if(WSAStartup(MAKEWORD(2,2),&data)!=0)return 2;
    struct Cleanup{~Cleanup(){WSACleanup();}} cleanup;
#else
    std::signal(SIGPIPE,SIG_IGN);
#endif
    std::signal(SIGINT,[](int){running=false;});std::signal(SIGTERM,[](int){running=false;});
    try{
        auto o=options(argc,argv);
        auto ctx=context(TLS_server_method(),o.cert,o.key);
        if(SSL_CTX_load_verify_locations(ctx.get(),o.ca.c_str(),nullptr)!=1)
            fail(Reason::Tls,"Invalid TV trust CA");
        SSL_CTX_set_verify(ctx.get(),SSL_VERIFY_PEER|SSL_VERIFY_FAIL_IF_NO_PEER_CERT,nullptr);
        Context upstream_ctx(nullptr,SSL_CTX_free);
        if(!o.upstream_pin.empty()){
            upstream_ctx=context(TLS_client_method(),o.upstream_cert,o.upstream_key);
            SSL_CTX_set_verify(upstream_ctx.get(),SSL_VERIFY_PEER,nullptr);
            SSL_CTX_set_options(upstream_ctx.get(),SSL_OP_NO_RENEGOTIATION);
            SSL_CTX_set_cert_verify_callback(upstream_ctx.get(),verify_upstream,&o.upstream_pin);
        }
        OwnedSocket listener(socket(AF_INET,SOCK_STREAM,IPPROTO_TCP));
        if(listener.value==InvalidSocket)fail(Reason::Transport,"Cannot open listener");
        int yes=1;
#ifdef _WIN32
        // SO_REUSEADDR lets another process hijack the listening endpoint on
        // Windows; services that own their port must use SO_EXCLUSIVEADDRUSE.
        constexpr int option=SO_EXCLUSIVEADDRUSE;
#else
        constexpr int option=SO_REUSEADDR;
#endif
        if(setsockopt(listener.value,SOL_SOCKET,option,reinterpret_cast<const char*>(&yes),static_cast<AddressLength>(sizeof(yes)))!=0)
            fail(Reason::Transport,"Cannot configure listener");
        sockaddr_in address{};address.sin_family=AF_INET;address.sin_port=htons(static_cast<std::uint16_t>(o.port));
        if(inet_pton(AF_INET,o.listen.c_str(),&address.sin_addr)!=1||bind(listener.value,reinterpret_cast<const sockaddr*>(&address),static_cast<AddressLength>(sizeof(address)))!=0||listen(listener.value,1)!=0)
            fail(Reason::Transport,"Cannot bind private listener");
        nonblocking(listener.value);
        std::cout<<"Bridge ready; input capture is focus-gated. PC controller suppression is not provided.\n"<<std::flush;
        while(running){
            PollFd item{listener.value,POLLIN,0};int rc=poll_sockets(&item,1,250);
            if(rc<0){if(would_block())continue;fail(Reason::Transport,"Listener poll failed");}
            if(!(item.revents&POLLIN))continue;
            OwnedSocket tv(accept(listener.value,nullptr,nullptr));if(tv.value==InvalidSocket)continue;
            const auto started=now_ms();
            try{session(ctx.get(),upstream_ctx.get(),tv.value,o);}catch(const std::exception& error){session_end(error,started);}
        }
        return 0;
    }catch(const std::exception& error){report("Bridge error:",error);return 2;}
}
