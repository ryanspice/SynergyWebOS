// Development-only TV input sink. The only connection is a private socketpair
// to the paired Dragon peer. There is no network listener or daemon IPC here.
#include "synergy/input.hpp"
#include <algorithm>
#include <array>
#include <cerrno>
#include <csignal>
#include <cstdio>
#include <cstring>
#include <grp.h>
#include <poll.h>
#include <stdexcept>
#include <sys/prctl.h>
#include <sys/socket.h>
#include <sys/wait.h>
#include <unistd.h>

namespace {
using namespace synergy;
volatile sig_atomic_t stopping=0;
void stop(int){stopping=1;}
bool unprivileged(){
    if(geteuid()==0&&(setgroups(0,nullptr)||setgid(99)||setuid(99)))return false;
    return getuid()!=0&&geteuid()!=0&&prctl(PR_SET_NO_NEW_PRIVS,1,0,0,0)==0;
}
void send_all(int fd,const Bytes& b){
    size_t off=0;
    while(off<b.size()&&!stopping){
        auto n=send(fd,b.data()+off,b.size()-off,MSG_NOSIGNAL);
        if(n<0&&errno==EINTR)continue;
        if(n<=0)throw std::runtime_error("send");
        off+=static_cast<size_t>(n);
    }
}
struct Counts {
    unsigned enter=0,leave=0,motion=0,buttons=0,down=0,up=0,alive=0;
    ~Counts(){
        std::fprintf(stderr,"TV input totals: enter=%u leave=%u motion=%u buttons=%u down=%u up=%u keepalive=%u\n",enter,leave,motion,buttons,down,up,alive);
    }
};
int receive(int fd,Config cfg){
    // This fixed-size header is local to the two processes. Use the screen
    // extent the primary already assigned, without changing the layout.
    unsigned char size[4]{};
    if(recv(fd,size,sizeof size,MSG_WAITALL)!=static_cast<ssize_t>(sizeof size))return 1;
    cfg.width=size[0]*256+size[1]; cfg.height=size[2]*256+size[3];
    if(cfg.width<1||cfg.width>32767||cfg.height<1||cfg.height>32767)return 1;
    auto input=make_input(cfg.dry_run,{},cfg.width,cfg.height);
    if(!unprivileged())return 1;
    std::fprintf(stderr,"TV input backend ready: %s\n",cfg.dry_run?"dry run":"webOS");
    Counts counts;
    Bytes replies;
    auto flush=[&]{send_all(fd,replies);replies.clear();};
    Session session(cfg,*input,[&](const Bytes& b){
        auto framed=frame(b);
        replies.insert(replies.end(),framed.begin(),framed.end());
        if(replies.size()>=256||b!=Bytes{'C','N','O','P'})flush();
    },[](Action){});
    session.defer_repeats(true);
    FrameDecoder decoder(true);
    std::array<uint8_t,16384> buf{};
    bool greeting=true,closed=false;
    auto last=monotonic_ms();
    while(!stopping&&!closed){
        const auto now=monotonic_ms();
        if(now-last>(session.ready()?15000:5000))throw std::runtime_error("idle");
        session.tick(now);
        pollfd item{fd,POLLIN,0};
        int ready=poll(&item,1,100);
        if(ready<0&&errno==EINTR)continue;
        if(ready<0)throw std::runtime_error("poll");
        if(!ready)continue;
        auto n=read(fd,buf.data(),buf.size());
        if(n<0&&errno==EINTR)continue;
        if(n<=0)break;
        decoder.consume({buf.data(),static_cast<size_t>(n)},[&](Bytes&& b){
            if(stopping||closed)return;
            last=monotonic_ms();
            if(greeting){session.accept_dragon_greeting(b);greeting=false;return;}
            if(b.size()<4)throw std::runtime_error("short");
            const std::string cmd(b.begin(),b.begin()+4);
            // Validate and consume language metadata locally. Do not change
            // the user's webOS keyboard layout or retain the language value.
            if(cmd=="LSYN"){
                if(b.size()<8||b.size()>40||b[4]||b[5]||b[6]||b.size()!=8u+b[7])
                    throw std::runtime_error("invalid language field");
                return;
            }
            if(cmd=="QINF")std::fprintf(stderr,"TV input screen requested\n");
            if(cmd=="CIAK")std::fprintf(stderr,"TV input screen acknowledged\n");
            if(cmd=="CINN"&&counts.enter++==0)std::fprintf(stderr,"TV first pointer entry received\n");
            if(cmd=="COUT"&&counts.leave++==0)std::fprintf(stderr,"TV first pointer exit received\n");
            if(cmd=="DMMV"||cmd=="DMRM")++counts.motion;
            if(cmd=="DMDN"||cmd=="DMUP")++counts.buttons;
            if(cmd=="DKDN")++counts.down;
            if(cmd=="DKUP")++counts.up;
            if(cmd=="CALV")++counts.alive;
            // Dragon's language-bearing key down has the same three key
            // fields as DKDN. Keep the TV's own layout and discard metadata.
            if(cmd=="DKDL"&&b.size()>=14&&b.size()<=46&&
               b[10]==0&&b[11]==0&&b[12]==0&&b.size()==14u+b[13]){
                b.resize(10);b[3]='N';++counts.down;
            }
            try{
                if(!session.handle(b,last))closed=true;
                while(!stopping&&session.pending())session.pump(monotonic_ms(),32);
            }catch(...){
                const bool known=cmd=="DKDN"||cmd=="DKUP"||cmd=="DKDL"||cmd=="DKRP"||cmd=="CINN"||
                    cmd=="DMMV"||cmd=="DSOP"||cmd=="EUNK"||cmd=="EBSY"||cmd=="EBAD"||cmd=="EICV";
                std::fprintf(stderr,"TV input command refused: %s size=%zu\n",known?cmd.c_str():"other",b.size());
                throw;
            }
        },256*1024);
        flush();
    }
    session.release();
    return session.ready()?0:1;
}
}

int main(int argc,char** argv){
    if(argc<3||(std::strcmp(argv[1],"--dry-run")&&std::strcmp(argv[1],"--live")))return 2;
    synergy::Config cfg;
    cfg.dry_run=std::strcmp(argv[1],"--dry-run")==0;
    cfg.deskflow_126_repeat_compat=true;
    // No arbitrary command or extra switches are accepted. The peer receives
    // only the two identity files and the local channel on descriptor 5.
    if(argc!=12||std::strcmp(argv[2],"-primary")||std::strcmp(argv[4],"-expect-primary")||
       std::strcmp(argv[6],"-resume")||std::strcmp(argv[8],"-online")||
       std::strcmp(argv[10],"-input")||std::strcmp(argv[11],"session"))return 2;
    cfg.name=argv[7];
    int pair[2]{};
    if(socketpair(AF_UNIX,SOCK_STREAM,0,pair)!=0)return 1;
    const auto parent=getpid();
    const auto child=fork();
    if(child<0)return 1;
    if(!child){
        close(pair[0]);
        if(dup2(pair[1],5)<0||!unprivileged()||prctl(PR_SET_PDEATHSIG,SIGTERM)!=0||getppid()!=parent)_exit(1);
        if(pair[1]!=5)close(pair[1]);
        char peer[]="./synergy-dragon-peer";
        argv[1]=peer;
        execv(peer,argv+1);
        _exit(1);
    }
    close(pair[1]);close(3);close(4);
    struct sigaction action{};
    action.sa_handler=stop;
    sigaction(SIGTERM,&action,nullptr);sigaction(SIGINT,&action,nullptr);
    const timeval timeout{35,0};
    setsockopt(pair[0],SOL_SOCKET,SO_RCVTIMEO,&timeout,sizeof timeout);
    int result=1;
    try{result=receive(pair[0],cfg);}catch(const std::exception&){
        std::fprintf(stderr,"TV input sink stopped safely\n");
    }
    shutdown(pair[0],SHUT_RDWR);
    close(pair[0]);
    if(stopping)kill(child,SIGTERM);
    int status=0;
    pid_t waited;
    do{waited=waitpid(child,&status,0);}while(waited<0&&errno==EINTR);
    if(waited!=child)return 1;
    if(stopping&&result==0){
        std::fprintf(stderr,"TV input stopped locally and child reaped\n");
        return 0;
    }
    return result==0&&WIFEXITED(status)&&WEXITSTATUS(status)==0?0:1;
}
