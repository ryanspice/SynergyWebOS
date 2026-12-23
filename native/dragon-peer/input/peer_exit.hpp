#pragma once

#include "synergy/config.hpp"
#include <cerrno>
#include <csignal>
#include <poll.h>
#include <sys/wait.h>
#include <unistd.h>

namespace dragon_input {
// Called after releasing input and closing the private socket. Before the first
// Core frame the peer can still be awaiting presence, unaware of socket EOF.
inline bool reap_peer(pid_t child, bool failed, const volatile sig_atomic_t& stopping, int& status){
    if(child<=0)return false;
    auto deadline=synergy::monotonic_ms()+1000;
    int sent=0;
    bool timed_out=false;
    for(;;){
        const auto waited=waitpid(child,&status,WNOHANG);
        if(waited==child)return !timed_out;
        if(waited<0&&errno!=EINTR)return false;
        const auto now=synergy::monotonic_ms();
        if(!sent&&(failed||stopping||now>=deadline)){
            timed_out=!failed&&!stopping;
            sent=SIGTERM;
            if(kill(child,sent)<0&&errno!=ESRCH)return false;
            deadline=now+500;
        }else if(now>=deadline){
            if(sent==SIGKILL)return false;
            sent=SIGKILL;
            if(kill(child,sent)<0&&errno!=ESRCH)return false;
            deadline=now+1000;
        }
        // Observe Stop even if it arrived just before entering the wait.
        poll(nullptr,0,20);
    }
}
}
