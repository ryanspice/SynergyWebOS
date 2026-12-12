#include "synergy/input.hpp"
#include <stdexcept>

using namespace synergy;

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
    return session.pressed()||session.active();
}
