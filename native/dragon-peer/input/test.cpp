#include "synergy/input.hpp"
#include "peer_exit.hpp"
#include <stdexcept>

using namespace synergy;

namespace {
volatile sig_atomic_t stopping=0;
void request_stop(int){stopping=1;}

enum class Peer { Clean, HeaderFailure, LateStop, IgnoresTerm };
bool check_peer_exit(Peer mode){
    // Set the disposition before fork so the parent cannot beat the fixture
    // to installing its handler. No peer binary, credentials or network.
    struct sigaction action{}, previous{};
    action.sa_handler=mode==Peer::IgnoresTerm?SIG_IGN:SIG_DFL;
    sigemptyset(&action.sa_mask);
    if(sigaction(SIGTERM,&action,&previous))return false;
    const auto child=fork();
    if(child==0){
        if(mode==Peer::Clean)_exit(0);
        alarm(5);
        for(;;)pause();
    }
    sigaction(SIGTERM,&previous,nullptr);
    if(child<0)return false;
    stopping=0;
    if(mode==Peer::LateStop){
        action.sa_handler=request_stop;
        sigaction(SIGALRM,&action,&previous);
        ualarm(50000,0); // Interrupt the graceful wait as an operator Stop would.
    }
    int status=0;
    const bool failed=mode==Peer::HeaderFailure||mode==Peer::IgnoresTerm;
    const bool ok=dragon_input::reap_peer(child,failed,stopping,status);
    if(mode==Peer::LateStop){
        ualarm(0,0);
        sigaction(SIGALRM,&previous,nullptr);
        if(!stopping)return false;
    }
    int unused=0;
    if(!ok||waitpid(child,&unused,WNOHANG)!=-1||errno!=ECHILD)return false;
    if(mode==Peer::Clean)return WIFEXITED(status)&&WEXITSTATUS(status)==0;
    return WIFSIGNALED(status)&&WTERMSIG(status)==(mode==Peer::IgnoresTerm?SIGKILL:SIGTERM);
}
}

int main(){
    Config cfg;
    cfg.name="fixture-tv";
    auto sink=make_input(true);
    Bytes reply;
    Session session(cfg,*sink,[&](const Bytes& bytes){reply=bytes;},[](Action){});
    Bytes greeting={'S','y','n','e','r','g','y',0,1,0,8};
    auto rejects=[&](const Bytes& msg){
        try{session.accept_dragon_greeting(msg);}
        catch(const std::runtime_error&){return true;}
        return false;
    };
    auto wrong=greeting;
    wrong.back()=4;
    if(!rejects(wrong)||!rejects({})||!reply.empty())return 1;
    session.accept_dragon_greeting(greeting);
    Bytes expected=greeting;
    expected.insert(expected.end(),{0,0,0,10});
    expected.insert(expected.end(),cfg.name.begin(),cfg.name.end());
    if(reply!=expected||!rejects(greeting))return 1;
    if(!session.handle({'Q','I','N','F'},1)||!session.ready()||reply.size()!=18)return 1;
    if(!session.handle({'C','I','N','N',0,1,0,2,0,0,0,1,0,0},2))return 1;
    if(!session.handle({'D','M','D','N',1},3)||session.pressed()!=1)return 1;
    session.release();
    if(session.pressed()||session.active())return 1;
    if(!check_peer_exit(Peer::Clean))return 2;
    if(!check_peer_exit(Peer::HeaderFailure))return 3;
    if(!check_peer_exit(Peer::LateStop))return 4;
    if(!check_peer_exit(Peer::IgnoresTerm))return 5;
    return 0;
}
