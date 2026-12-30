#include "synergy/client.hpp"
#include "synergy/input.hpp"
#include "synergy/tls.hpp"
#include <arpa/inet.h>
#include <sys/socket.h>
#include <netinet/tcp.h>
#include <poll.h>
#include <unistd.h>
#include <fcntl.h>
#include <sys/eventfd.h>
#include <cerrno>
#include <cstdlib>
#include <array>
#include <algorithm>
#include <deque>
namespace synergy {
    namespace {
        struct Fd {
            int n=-1;
            explicit Fd(int f):n(f){
            }
            ~Fd(){
                if(n>=0)close(n);
            }
            Fd(const Fd&)=delete;
            Fd& operator=(const Fd&)=delete;
        }
        ;
        bool retryable_socket_error(int error){
            return error==EAGAIN||error==EWOULDBLOCK||error==EINTR;
        }
        void wait_socket(int fd,short events,int64_t deadline,const std::atomic<bool>& run,int wake,const std::function<void()>& heartbeat={}){
            while(run.load()){
                if(heartbeat)heartbeat();
                if(monotonic_ms()>=deadline)throw std::runtime_error("Socket deadline expired");
                std::array<pollfd,2> p{{{fd,events,0},{wake,POLLIN,0}}};
                auto timeout=std::max<int64_t>(0,deadline-monotonic_ms());
                if(heartbeat)timeout=std::min<int64_t>(timeout,100);
                int n=poll(p.data(),p.size(),static_cast<int>(timeout));
                if(n<0&&errno!=EINTR)throw std::runtime_error("Socket poll failed");
                if(n>0){
                    if(!run.load()||p[1].revents)throw std::runtime_error("Stopped");
                    if(p[0].revents&events)return;
                    if(p[0].revents&(POLLERR|POLLHUP|POLLNVAL))throw std::runtime_error("Socket disconnected");
                }
            }
            throw std::runtime_error("Stopped");
        }
        void send_bytes(int fd,std::span<const uint8_t> b,const std::atomic<bool>& run,int wake){
            size_t at=0;
            auto deadline=monotonic_ms()+3000;
            while(at<b.size()){
                wait_socket(fd,POLLOUT,deadline,run,wake);
                auto n=send(fd,b.data()+at,b.size()-at,MSG_NOSIGNAL);
                if(n<0&&retryable_socket_error(errno))continue;
                if(n<=0)throw std::runtime_error("Socket send failed");
                at+=static_cast<size_t>(n);
            }
        }
        // Narrow internal timing seam.  The production policy is the fixed
        // constant; only fixtures set the variable so the public configuration
        // contract (and every saved file) stays unchanged.
        int64_t stability_window_ms(){
            constexpr int64_t Default=10000;
            const char* text=std::getenv("SYNERGY_STABILITY_WINDOW_MS");
            if(!text||!*text)return Default;
            int64_t value=0;
            for(const char* c=text;*c;++c){
                if(*c<'0'||*c>'9')return Default;
                value=value*10+(*c-'0');
                if(value>60000)return Default;
            }
            return value>=200?value:Default;
        }
    }
    Client::Client(Platform& platform):platform_(platform),wake_(eventfd(0,EFD_CLOEXEC|EFD_NONBLOCK)){
        if(wake_<0)throw std::runtime_error("Cannot create client cancellation wakeup");
    }
    Client::~Client(){stop();close(wake_);}
    void Client::state(std::string s,std::string error){
        std::lock_guard lock(mutex_);
        if(state_!=s||error_!=error){
            log_.push_back(s+(error.empty()?"":": "+error));
            while(log_.size()>100)log_.pop_front();
        }
        state_=std::move(s);
        error_=std::move(error);
    }
    void Client::publish(std::string s,std::string error,int64_t retry_ms,unsigned attempt_delta){
        std::lock_guard lock(mutex_);
        attempts_+=attempt_delta;
        retry_delay_ms_=retry_ms;
        if(state_!=s||error_!=error){
            log_.push_back(s+(error.empty()?"":": "+error));
            while(log_.size()>100)log_.pop_front();
        }
        state_=std::move(s);
        error_=std::move(error);
    }
    void Client::start(const Config& c,bool once){
        c.validate();
        if(running())throw std::runtime_error("Client already running; Stop or explicitly Restart first");
        if(worker_.joinable())worker_.join();
        uint64_t pending;
        while(read(wake_,&pending,sizeof pending)<0&&errno==EINTR){}
#ifndef SYNERGY_WEBOS
        if(!c.dry_run)throw std::runtime_error("Real input is disabled in desktop builds");
#endif
        {
            std::lock_guard lock(mutex_);
            active_=c;
            have_active_=true;
            attempts_=0;
            retry_delay_ms_=0;
            // Publish the first state here so a snapshot taken immediately after
            // start() can never report a running client as stopped.
            if(state_!="connecting"||!error_.empty()){
                log_.push_back("connecting");
                while(log_.size()>100)log_.pop_front();
            }
            state_="connecting";
            error_.clear();
        }
        events_=0;
        ingress_peak_=0;
        running_=true;
        try{
            worker_=std::thread(&Client::loop,this,c,once);
        }
        catch(...){
            running_=false;
            throw;
        }
    }
    void Client::stop(){
        running_=false;
        const uint64_t wake=1;
        ssize_t written;
        do {written=write(wake_,&wake,sizeof wake);} while(written<0&&errno==EINTR);
        platform_.cancel();
        if(worker_.joinable())worker_.join();
        publish("stopped","",0,0);
    }
    Json Client::snapshot()const{
        std::lock_guard lock(mutex_);
        auto j=Json::object();
        j.set("running",Json::boolean(running()));
        j.set("state",Json::string(state_));
        j.set("error",Json::string(error_));
        j.set("active_config",have_active_?active_.json():Json());
        j.set("input_events",Json::number(static_cast<double>(events_.load())));
        j.set("peak_ingress_bytes",Json::number(static_cast<double>(ingress_peak_.load())));
        j.set("connection_attempts",Json::number(static_cast<double>(attempts_)));
        j.set("next_retry_ms",Json::number(static_cast<double>(retry_delay_ms_)));
        auto log=Json::array();
        for(const auto& l:log_)log.add(Json::string(l));
        j.set("log",log);
        return j;
    }
    void Client::loop(Config config,bool once){
        unsigned backoff=1;
        const auto stability=stability_window_ms();
        while(running()){
            Attempt attempt;
            publish("connecting","",0,1);
            std::string failure;
            try{
                session(config,attempt);
                if(running()&&!attempt.returned_to_host)failure="Server closed the session";
            }
            catch(const std::exception& e){
                failure=e.what();
            }
            platform_.cancel();
            // Only time spent protocol-ready is stability evidence.  A connect
            // or handshake that failed slowly must keep the progression, while
            // a ready session held past the stability window restarts it at 1s.
            // A ready but unfocused connection still counts as healthy.
            if(!once&&attempt.ready_at&&monotonic_ms()-*attempt.ready_at>=stability)backoff=1;
            // One publish carries state, error and delay so a snapshot can never
            // pair "disconnected" with a delay that is not yet or no longer set.
            // It happens before the one-shot break so the last error is visible.
            // An intentional return gives the user time to clear the edge.
            // Share the interruptible Stop wait without escalating retry delays.
            const int64_t delay=attempt.returned_to_host?4000:static_cast<int64_t>(backoff)*1000;
            if(running())publish("disconnected",failure,once?0:delay,0);
            if(once)break;
            auto until=monotonic_ms()+delay;
            while(running()&&monotonic_ms()<until){
                pollfd wake{wake_,POLLIN,0};
                const int result=poll(&wake,1,static_cast<int>(std::max<int64_t>(0,until-monotonic_ms())));
                if(result>0)break;
                if(result<0&&errno!=EINTR)break;
            }
            backoff=attempt.returned_to_host?1u:std::min(30u,backoff*2);
        }
        {
            std::lock_guard lock(mutex_);
            retry_delay_ms_=0;
        }
        running_=false;
    }
    void Client::session(const Config& config,Attempt& attempt){
        sockaddr_storage storage{
        }
        ;
        socklen_t len=0;
        int family=AF_INET;
        auto* v4=reinterpret_cast<sockaddr_in*>(&storage);
        if(inet_pton(AF_INET,config.server.c_str(),&v4->sin_addr)==1){
            v4->sin_family=AF_INET;
            v4->sin_port=htons(static_cast<uint16_t>(config.port));
            len=sizeof(sockaddr_in);
        }
        else{
            family=AF_INET6;
            auto* v6=reinterpret_cast<sockaddr_in6*>(&storage);
            v6->sin6_family=AF_INET6;
            v6->sin6_port=htons(static_cast<uint16_t>(config.port));
            if(inet_pton(AF_INET6,config.server.c_str(),&v6->sin6_addr)!=1)throw std::runtime_error("Invalid numeric IP");
            len=sizeof(sockaddr_in6);
        }
        Fd socket_fd(socket(family,SOCK_STREAM|SOCK_CLOEXEC|SOCK_NONBLOCK,0));
        if(socket_fd.n<0)throw std::runtime_error("Cannot create socket");
        int code=connect(socket_fd.n,reinterpret_cast<sockaddr*>(&storage),len);
        if(code<0&&errno!=EINPROGRESS)throw std::runtime_error("Desktop connection failed");
        wait_socket(socket_fd.n,POLLOUT,monotonic_ms()+5000,running_,wake_);
        int error=0;
        socklen_t es=sizeof error;
        if(getsockopt(socket_fd.n,SOL_SOCKET,SO_ERROR,&error,&es)!=0||error)throw std::runtime_error("Desktop connection refused/unavailable");
        int yes=1;
        setsockopt(socket_fd.n,IPPROTO_TCP,TCP_NODELAY,&yes,sizeof yes);
        std::unique_ptr<TlsClient> tls;
        Session* active_protocol=nullptr;
        if(config.input_bridge)tls=std::make_unique<TlsClient>(socket_fd.n,config,[&](short events,int64_t deadline){
            wait_socket(socket_fd.n,events,deadline,running_,wake_,[&]{
                if(active_protocol)active_protocol->expire_gamepads(monotonic_ms());
            });
        });
        auto input=make_input(config.dry_run,[this]{
            ++events_;}
        ,config.width,config.height);
        platform_.cancel();
        auto gen=platform_.generation();
        auto write_bytes=[&](std::span<const uint8_t> data){
            if(tls)tls->send(data);
            else send_bytes(socket_fd.n,data,running_,wake_);
        };
        // Combine only replies to motion already in the receive queue. Each
        // position still reaches Input, and the peer gets one frame per move.
        // Never wait for another packet or delay a button, key or keepalive.
        const Bytes ack=frame(Bytes{'C','N','O','P'});
        Bytes replies;
        constexpr size_t MaxMotionReplies=32;
        replies.reserve(MaxMotionReplies*ack.size());
        bool motion=false;
        auto flush_motion=[&]{
            if(replies.empty())return;
            write_bytes(replies);
            replies.clear();
        };
        Session protocol(config,*input,[&](const Bytes& p){
            if(motion&&p.size()==4&&std::equal(p.begin(),p.end(),"CNOP")){
                replies.insert(replies.end(),ack.begin(),ack.end());
                if(replies.size()>=MaxMotionReplies*ack.size())flush_motion();
            }else{
                flush_motion();
                write_bytes(frame(p));
            }}
        ,[&](Action a){
            platform_.action(a,config.dry_run,gen);}
        ,[&]{
            platform_.reset_cycle(gen);}
        );
        protocol.defer_repeats(true);
        active_protocol=&protocol;
        state("handshaking");
        FrameDecoder decoder(true);
        std::optional<int64_t> partial_at;
        auto handshake_started=monotonic_ms();
        auto last_frame=monotonic_ms();
        std::array<uint8_t,16384> buffer{
        }
        ;
        struct Packet {Bytes payload;int64_t received;};
        std::deque<Packet> backlog;
        size_t backlog_bytes=0;
        int64_t repeat_received=0;
        constexpr int64_t SliceMs=4;
        constexpr size_t MaxBacklog=4096;
        constexpr size_t MaxIngressBytes=256*1024;
        while(running()){
            auto now=monotonic_ms();
            if(!attempt.ready_at&&protocol.ready())attempt.ready_at=now;
            protocol.expire_gamepads(now);
            if(!protocol.ready()&&now-handshake_started>5000)throw std::runtime_error("Server handshake deadline exceeded");
            // Only a fully negotiated, unfocused bridge can wait out a
            // transient outage. Anchor to the last real Core frame, never
            // to a pad refresh, poll wakeup or partial packet.
            const auto grace=config.input_bridge&&protocol.ready()&&!protocol.active()?5000:0;
            const auto idle_deadline=last_frame+config.idle_timeout_ms+grace;
            if(protocol.ready()&&now>idle_deadline)throw std::runtime_error("Server idle/handshake timeout");
            if(partial_at&&now-*partial_at>5000)throw std::runtime_error("Incomplete frame deadline exceeded");
            const bool busy=protocol.pending()||!backlog.empty();
            auto deadline=std::min(handshake_started+5001,last_frame+5001);
            if(protocol.ready())deadline=idle_deadline+1;
            if(partial_at)deadline=std::min(deadline,*partial_at+5001);
            deadline=protocol.next_gamepad_deadline(deadline);
            if(!busy&&!decoder.partial())deadline=protocol.next_deadline(deadline);
            const short read_event=tls?tls->receive_event():POLLIN;
            std::array<pollfd,2> p{{{socket_fd.n,read_event,0},{wake_,POLLIN,0}}};
            const bool buffered=tls&&tls->pending();
            const int timeout=(busy||buffered)?0:static_cast<int>(std::max<int64_t>(0,deadline-now));
            int n=poll(p.data(),p.size(),timeout);
            if(n<0){
                if(errno==EINTR)continue;
                throw std::runtime_error("Socket read poll failed");
            }
            if(!running()||p[1].revents)break;
            if(buffered||(n>0&&(p[0].revents&read_event))){
                auto count=tls?tls->receive(buffer):recv(socket_fd.n,buffer.data(),buffer.size(),0);
                if(count<0&&retryable_socket_error(errno))count=-1;
                else if(count<=0)throw std::runtime_error("Desktop disconnected");
                if(count>0){
                    now=monotonic_ms();
                    size_t controller_frames=0;
                    const auto completed=decoder.consume(std::span<const uint8_t>(buffer.data(),static_cast<size_t>(count)),[&](Bytes&& payload){
                        if(backlog.size()>=MaxBacklog)throw std::runtime_error("Receive frame budget exceeded");
                        if(config.input_bridge&&payload.size()>=4&&
                           std::equal(payload.begin(),payload.begin()+4,"DGPD"))++controller_frames;
                        backlog_bytes+=payload.capacity();
                        ingress_peak_=std::max(ingress_peak_.load(),backlog_bytes);
                        backlog.push_back({std::move(payload),now});
                    },MaxIngressBytes-backlog_bytes);
                    ingress_peak_=std::max(ingress_peak_.load(),backlog_bytes+decoder.retained_bytes());
                    if(!decoder.partial())partial_at.reset();
                    else if(!partial_at||completed)partial_at=now;
                    // Locally generated pad refreshes cannot establish Core
                    // liveness. Count even discarded classic bodies as activity.
                    if(completed>controller_frames)last_frame=now;
                }
            }
            else if(p[0].revents&(POLLERR|POLLHUP|POLLNVAL))throw std::runtime_error("Desktop disconnected");
            const auto slice_end=monotonic_ms()+SliceMs;
            while(running()&&(protocol.pending()||!backlog.empty())&&monotonic_ms()<slice_end){
                if(protocol.pending())protocol.pump(repeat_received,1);
                else {
                    auto packet=std::move(backlog.front());backlog.pop_front();
                    // Keep the packet charged until handle() and its reply finish.
                    const auto bytes=packet.payload.capacity();
                    bool before=protocol.active();
                    motion=packet.payload.size()==8 &&
                        (std::equal(packet.payload.begin(),packet.payload.begin()+4,"DMMV") ||
                         std::equal(packet.payload.begin(),packet.payload.begin()+4,"DMRM"));
                    if(!motion)flush_motion();
                    if(!protocol.handle(packet.payload,packet.received,monotonic_ms())){
                        attempt.returned_to_host=protocol.return_requested();
                        return;
                    }
                    motion=false;
                    backlog_bytes-=bytes;
                    if(protocol.pending())repeat_received=packet.received;
                    if(before&&!protocol.active()){
                        platform_.cancel();gen=platform_.generation();
                    }
                    state(protocol.active()?"active":protocol.ready()?"connected":"handshaking");
                }
            }
            if(running())flush_motion();
            // Packet timestamps drive ordered hold state. Never expire a hold
            // ahead of an already-received release or unfinished wire frame.
            if(running()&&!protocol.pending()&&backlog.empty()&&!decoder.partial())protocol.tick(monotonic_ms());
        }
    }
}
