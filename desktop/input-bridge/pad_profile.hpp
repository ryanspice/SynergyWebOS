#pragma once
// Per-controller routing and stick drift correction. Pure logic: the bridge
// supplies the text of controllers.cfg and applies the result to each sample.
#include "synergy/gamepad_wire.hpp"
#include <algorithm>
#include <array>
#include <cstdint>
#include <cstdlib>
#include <optional>
#include <sstream>
#include <string>

namespace pad_profile {
inline constexpr int Full=32767, Ready=6554; // 20% travel
struct Profile {
    bool to_tv=true;
    std::array<int,4> deadzone{}; // percent: left X, left Y, right X, right Y
    bool operator==(const Profile&) const=default;
};
using Profiles=std::array<Profile,synergy::bridge::Slots>;

// Rest positions inside the dead zone become zero. The remaining travel is
// rescaled so full deflection still reaches full output.
inline std::int16_t correct(int value,int percent){
    const int zone=Full*std::clamp(percent,0,95)/100;
    if(zone==0)return static_cast<std::int16_t>(value);
    const int size=std::min(std::abs(value),Full);
    if(size<=zone)return 0;
    const int scaled=(size-zone)*Full/(Full-zone);
    return static_cast<std::int16_t>(value<0?-scaled:scaled);
}

// "v1", then one line per slot: slot tv|pc leftX leftY rightX rightY.
// Returns nothing for malformed text so the caller keeps its last good copy.
inline std::optional<Profiles> parse(const std::string& text){
    if(text.size()>1024)return std::nullopt;
    std::istringstream input(text);std::string line;
    auto trim=[](std::string& s){while(!s.empty()&&(s.back()=='\r'||s.back()==' '))s.pop_back();};
    if(!std::getline(input,line))return std::nullopt;
    trim(line);if(line!="v1")return std::nullopt;
    Profiles out{};std::array<bool,synergy::bridge::Slots> seen{};
    while(std::getline(input,line)){
        trim(line);if(line.empty())continue;
        std::istringstream row(line);int slot=-1;std::string route,extra;Profile p;
        if(!(row>>slot>>route>>p.deadzone[0]>>p.deadzone[1]>>p.deadzone[2]>>p.deadzone[3])||(row>>extra)||
           slot<0||slot>=static_cast<int>(out.size())||(route!="tv"&&route!="pc"))return std::nullopt;
        for(int zone:p.deadzone)if(zone<0||zone>95)return std::nullopt;
        const auto at=static_cast<std::size_t>(slot);
        if(seen[at])return std::nullopt;
        seen[at]=true;p.to_tv=route=="tv";out[at]=p;
    }
    return out;
}

class Filter {
    Profiles profiles_{};
    std::array<std::array<bool,4>,synergy::bridge::Slots> ready_{};
public:
    void set(const Profiles& next){
        for(std::size_t i=0;i<next.size();++i)if(!(next[i]==profiles_[i]))ready_[i]={};
        profiles_=next;
    }
    void apply(std::array<synergy::bridge::GamepadState,synergy::bridge::Slots>& states){
        for(std::size_t i=0;i<states.size();++i){
            auto& s=states[i];const auto& p=profiles_[i];
            if(!s.connected||!p.to_tv){s={};ready_[i]={};continue;}
            const std::array<std::int16_t*,4> axes{&s.lx,&s.ly,&s.rx,&s.ry};
            for(std::size_t a=0;a<axes.size();++a){
                if(p.deadzone[a]==0)continue;
                // A stick already pushed over when the pad appears stays neutral
                // until it first comes to rest.
                const int rest=std::max(Ready,Full*p.deadzone[a]/100);
                if(std::abs(static_cast<int>(*axes[a]))<=rest)ready_[i][a]=true;
                *axes[a]=ready_[i][a]?correct(*axes[a],p.deadzone[a]):std::int16_t{0};
            }
        }
    }
};
}
