#include "synergy/protocol.hpp"
#include "synergy/i18n.hpp"
#include <iostream>
#include <stdexcept>

using namespace synergy;
namespace {
void check(bool ok,const char* reason){
    if(!ok)throw std::runtime_error(reason);
}
struct Recording final : Input {
    std::set<int> keys,buttons;
    bool pad=false;
    int escapes=0;
    void key(int code,int value)override{
        if(value)keys.insert(code);else keys.erase(code);
        if(code==1&&value)++escapes;
    }
    void button(int code,int value)override{
        if(value)buttons.insert(code);else buttons.erase(code);
    }
    bool gamepad(uint8_t,const bridge::GamepadState& state)override{pad=state.connected;return true;}
    void move(int,int)override{}
    void wheel(int,int)override{}
};
struct Fixture {
    Recording input;
    int actions=0;
    Session session;
    explicit Fixture(Config c={}):session(c,input,[](const Bytes&){},[this](Action){++actions;}){
        session.handle({'S','y','n','e','r','g','y',0,1,0,6},0);
        session.handle({'Q','I','N','F'},1);
    }
    void enter(uint8_t mask=0){session.handle({'C','I','N','N',0,1,0,1,0,0,0,1,0,mask},2);}
    bool down(uint8_t key,uint8_t mask,uint8_t button){
        return session.handle({'D','K','D','N',0xef,key,0,mask,0,button},3);
    }
    bool escape(uint8_t mask){return down(0x1b,mask,1);}
};
void profiles(){
    Config c=Config::from_json(Json::object());
    check(c.release_shortcut=="alt-escape"&&c.json().get("release_shortcut").empty(),"legacy default");
    for(const auto& option:release_shortcuts){
        check(c.release_shortcut==option.id,"cycle order");
        auto restored=Config::from_json(Json::parse(c.json().dump()));
        check(restored.release_shortcut==option.id,"round trip");
        Fixture f(restored);f.enter();
        bool keep=f.down(option.key==88?0xc9:0x1b,option.key?static_cast<uint8_t>(option.modifiers):4,option.key==88?88:1);
        check(keep==(option.key==0),"configured chord");
        check(f.session.return_requested()==!keep,"return marker");
        if(option.id!="alt-escape"){
            Fixture other(restored);other.enter();
            check(other.escape(4)&&other.input.escapes==1,"old binding still active");
        }
        c.release_shortcut=next_release_shortcut(c.release_shortcut);
    }
    check(c.release_shortcut==default_release_shortcut,"cycle must wrap");
    for(auto bad:{R"({"release_shortcut":"escape"})",R"({"release_shortcut":true})"}){
        bool rejected=false;
        try{(void)Config::from_json(Json::parse(bad));}catch(const std::runtime_error&){rejected=true;}
        check(rejected,"invalid shortcut accepted");
    }
    check(catalog_valid(),"translation catalog");
}
void release(){
    Config c;c.input_bridge=true;
    Fixture f(c);f.enter();
    const auto pad=bridge::encode_gamepad({0,1,1,{.connected=true}});
    check(pad.has_value(),"pad fixture");
    f.session.handle(Bytes(pad->begin(),pad->end()),3);
    f.session.handle({'D','M','D','N',1},3);
    f.session.handle({'D','K','D','N',0,'a',0,0,0,30},3);
    f.down(0xe9,4,56);
    check(f.input.pad&&!f.input.buttons.empty()&&f.input.keys.size()==2,"held inputs");
    check(!f.escape(0)&&f.session.return_requested(),"physical Alt");
    f.session.tick(6000);
    check(!f.session.active()&&!f.session.pressed()&&!f.input.pad&&f.input.buttons.empty()&&
          f.input.keys.empty()&&!f.input.escapes&&!f.actions,"neutralize without Escape or delayed Home");
    check(!f.session.handle({'C','I','N','N',0,1,0,1,0,0,0,2,0,0},6001),"queued re-entry");
    Fixture right;right.enter();right.down(0xea,4,100);
    check(!right.escape(0),"right Alt");
}
void navigation(){
    Fixture idle;check(idle.escape(4)&&!idle.session.return_requested(),"inactive packet");
    Fixture stale;stale.enter(4);
    check(stale.escape(0)&&stale.input.escapes==1,"cleared inherited Alt");
    Fixture plain;plain.enter();check(plain.escape(0)&&plain.input.escapes==1,"plain Escape");
    check(plain.escape(4)&&!plain.session.return_requested(),"held Escape cannot arm a chord");
    for(uint8_t mask:std::array<uint8_t,4>{5,6,12,36}){
        Fixture extra;extra.enter();
        check(extra.escape(mask)&&!extra.session.return_requested(),"extra modifiers");
    }
    Fixture repeat;repeat.enter(4);
    check(repeat.session.handle({'D','K','R','P',0xef,0x1b,0,4,0,2,0,1},3),"repeat");
    check(repeat.session.handle({'D','K','U','P',0xef,0x1b,0,4,0,1},4),"key up");
    check(!repeat.session.return_requested(),"repeat or key up triggered return");
    Fixture cycle;cycle.enter();cycle.down(0xe9,4,56);
    check(cycle.down(9,4,15)&&cycle.actions==1&&!cycle.session.return_requested(),"Alt+Tab");
    Fixture close;close.enter();
    check(!close.session.handle({'C','B','Y','E'},4)&&!close.session.return_requested(),"normal close");
}
}
int main()try{
    profiles();release();navigation();
    std::cout<<"PASS release shortcuts, profiles, cleanup and ordinary navigation\n";
    return 0;
}catch(const std::exception& e){
    std::cerr<<e.what()<<'\n';return 1;
}
