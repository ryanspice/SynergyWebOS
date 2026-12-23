#include "../pad_profile.hpp"
#include <cstdio>
#include <cstdlib>
using namespace pad_profile;
static int checks=0;
static void expect(bool ok,const char* what){++checks;if(!ok){std::fprintf(stderr,"FAIL %s\n",what);std::exit(1);}}
int main(){
    // The owner's pad settles at -18951 after a full push up.
    expect(correct(-18951,65)==0&&correct(18951,65)==0,"measured drift is neutral");
    expect(correct(-32768,65)==-32767&&correct(32767,65)==32767,"full travel survives");
    expect(correct(25000,65)>0&&correct(25000,65)<correct(29000,65),"travel past the zone stays analog");
    expect(correct(-18951,0)==-18951&&correct(-32768,0)==-32768,"zero leaves raw values alone");

    expect(parse("v1\n")==Profiles{},"empty profile is the old behaviour");
    const auto p=parse("v1\r\n0 tv 10 65 10 10\r\n2 pc 0 0 0 0\r\n");
    expect(p&&(*p)[0].to_tv&&(*p)[0].deadzone[1]==65&&!(*p)[2].to_tv&&(*p)[1].to_tv,"two pads parsed");
    for(const char* bad:{"","v2\n","v1\n4 tv 0 0 0 0\n","v1\n0 tv 0 0 0\n","v1\n0 tv 0 0 0 96\n","v1\n0 tv 0 -1 0 0\n",
                         "v1\n0 off 0 0 0 0\n","v1\n0 tv 0 0 0 0 9\n","v1\n0 tv 0 0 0 0\n0 pc 0 0 0 0\n"})
        expect(!parse(bad),"malformed text rejected");

    Filter f;f.set(*p);
    std::array<synergy::bridge::GamepadState,4> s{};
    auto pad=[&](std::size_t i,int ly){s={};s[i].connected=true;s[i].ly=static_cast<std::int16_t>(ly);s[i].buttons=0x1000;f.apply(s);return s[i];};
    expect(pad(0,-32000).ly==0,"stuck stick at connection stays neutral");
    expect(pad(0,-18951).ly==0,"drift stays neutral");
    expect(pad(0,-32767).ly==-32767&&s[0].buttons==0x1000,"real push after rest passes with buttons");
    expect(!pad(2,0).connected&&s[2]==synergy::bridge::GamepadState{},"pad kept on the PC is neutral for the TV");
    expect(pad(1,-18951).ly==-18951,"unconfigured pad is untouched");
    s={};f.apply(s);expect(pad(0,-32000).ly==0,"reconnect waits for rest again");
    std::printf("PASS %d pad profile checks\n",checks);
}
