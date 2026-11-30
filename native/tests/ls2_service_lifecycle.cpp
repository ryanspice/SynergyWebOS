// Run the actual helper on its owner thread. The fake loop runs our script;
// only its broker worker is asynchronous. No bus, daemon, root or input device.
#include "synergy/ipc.hpp"
#include "synergy/ls2_transport.hpp"
#include <chrono>
#include <condition_variable>
#include <iostream>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

extern "C" {
void fake_reset();
void fake_loop_script(void (*)());
std::string fake_inject(const char*, const char*);
bool fake_iterate_idle();
bool fake_raise_signal();
void fake_fail_reply(bool);
int fake_reply_count();
std::string fake_last_reply();
int fake_idle_count();
int fake_source_count();
int fake_context_count();
int fake_unregister_calls();
int fake_live_service_messages();
int fake_wrong_service_thread();
}

namespace {
using namespace std::chrono_literals;
constexpr auto named = "dev.canopy.synergywebos.ui-control";
constexpr auto status = R"({"op":"status"})";
std::mutex mutex;
std::condition_variable changed;
std::vector<std::string> ops;
bool hold = false;
uid_t fixture_uid = 0;
int checks = 0, failures = 0;
void check(bool condition, const char* message) {
    ++checks;
    if (!condition) { ++failures; std::cerr << "FAIL: " << message << '\n'; }
}
void gate(bool value) {
    { std::lock_guard lock(mutex); hold = value; }
    changed.notify_all();
}
bool reached(size_t n) {
    std::unique_lock lock(mutex);
    return changed.wait_for(lock, 2s, [&]{ return ops.size() >= n; });
}
std::vector<std::string> operations() { std::lock_guard lock(mutex); return ops; }
bool await_idle() {
    const auto deadline = std::chrono::steady_clock::now() + 2s;
    while (!fake_idle_count() && std::chrono::steady_clock::now() < deadline)
        std::this_thread::sleep_for(1ms);
    return fake_idle_count() != 0;
}
bool deliver() { return await_idle() && fake_iterate_idle(); }
bool reply_ok() { return synergy::Json::parse(fake_last_reply()).get("ok").flag(); }
void denied() {
    check(fake_inject(named, status).find("caller denied") != std::string::npos, "unverified role denied");
    check(operations().empty(), "denial cannot reach broker");
}
void readonly() {
    check(fake_inject("com.example.other", status).find("caller denied") != std::string::npos, "foreign sender denied");
    check(fake_inject(named, R"({"op":"start"})").find("not permitted") != std::string::npos, "read role cannot start");
    check(fake_inject(named, "").find("empty") != std::string::npos, "empty payload rejected");
    check(fake_inject(named, std::string(16385, 'x').c_str()).find("too large") != std::string::npos, "oversize payload rejected");
    check(fake_inject(named, R"({"op":"unknown"})").find("not permitted") != std::string::npos, "unknown operation rejected");
    check(fake_inject(named, "{").find("false") != std::string::npos, "malformed JSON rejected");
    check(fake_inject(named, status).empty() && deliver() && reply_ok(), "authorized status delivered");
    check(operations() == std::vector<std::string>{"status"}, "only status reached broker");
}
void starts_and_stops() {
    check(fake_inject(named, R"({"op":"start"})").empty() && deliver() && reply_ok(), "permitted Start gets broker reply");
    check(operations() == std::vector<std::string>{"start"}, "Start reached broker exactly once");
    gate(true);
    check(fake_inject(named, status).empty() && reached(2), "one read is in flight");
    check(fake_inject(named, R"({"op":"start"})").empty(), "Start queued");
    check(fake_inject(named, R"({"op":"restart"})").empty(), "Restart queued");
    for (int i=0;i<6;++i) check(fake_inject(named, status).empty(), "ordinary queue slot filled");
    check(fake_inject(named, status).find("queue is full") != std::string::npos, "ordinary capacity exhausted");
    check(fake_inject(named, R"({"op":"stop"})").empty(), "reserved Stop admitted while full");
    for (int i=0;i<2;++i) check(deliver() && fake_last_reply().find("Start cancelled by Stop") != std::string::npos, "cancelled job answered");
    gate(false);
    for (int i=0;i<8;++i) check(deliver() && reply_ok(), "accepted job answered");
    std::vector<std::string> expected{"start","status","stop"}; expected.resize(9,"status");
    check(operations()==expected && fake_reply_count()==12, "Stop takes precedence; no cancelled start reached broker");
    fake_fail_reply(true);
    check(fake_inject(named, status).empty() && deliver() && fake_reply_count()==12, "failed reply does not record delivery");
    fake_fail_reply(false);
    check(fake_inject(named, status).empty() && deliver() && reply_ok(), "recovered after reply failure");
}
void leave_pending() {
    check(fake_inject(named, status).empty() && await_idle(), "one reply remains undispatched");
    gate(true);
    check(fake_inject(named, status).empty() && reached(2), "second broker request held");
    check(fake_inject(named, status).empty(), "third request queued behind broker");
    check(fake_idle_count()==1 && fake_live_service_messages()==3 && fake_reply_count()==0, "shutdown starts with live messages and pending delivery");
}
void (*scenario)() = nullptr;
void drive() {
    scenario();
    check(fake_raise_signal(), "owner context receives shutdown signal");
    gate(false); // allow any in-flight broker call to finish; do not pump another reply
}
void run(bool verified, bool mutations, void (*script)()) {
    fake_reset(); fake_loop_script(drive); scenario=script;
    { std::lock_guard lock(mutex); ops.clear(); hold=false; }
    char arg0[]="control-bridge", role[]="--verified-executable-role", control[]="--allow-input-control";
    char* argv[]={arg0,role,control,nullptr};
    check(synergy::ls2_service_main(1+int(verified)+int(mutations),argv)==0, "normal helper exit");
    check(fake_unregister_calls()==1 && fake_context_count()==0 && fake_source_count()==0 && fake_idle_count()==0, "handle, context and sources released");
    check(fake_live_service_messages()==0 && fake_wrong_service_thread()==0, "all service messages released on owner thread");
    if(script==leave_pending) check(fake_reply_count()==0, "teardown did not deliver stale replies");
}
} // namespace
extern "C" uid_t __wrap_geteuid() { return fixture_uid; }
synergy::Json synergy::request(const std::filesystem::path&, const Json& req, int timeout_ms) {
    std::unique_lock lock(mutex); ops.push_back(req.get("op").str()); changed.notify_all();
    if(timeout_ms!=1000 || !changed.wait_for(lock, 5s, []{return !hold;})) throw std::runtime_error("fixture broker limit");
    return okay();
}
int main() {
    fake_reset(); fixture_uid=1000; bool refused=false; char arg0[]="control-bridge"; char* argv[]={arg0,nullptr};
    try { synergy::ls2_service_main(1,argv); } catch(const std::exception& e) { refused=std::string(e.what()).find("identity")!=std::string::npos; }
    check(refused, "non-root helper refused"); fixture_uid=0;
    run(false,false,denied); run(true,false,readonly); run(true,true,starts_and_stops); run(true,true,leave_pending);
    std::cout << "checks=" << checks << " failures=" << failures << '\n'; return failures ? 1 : 0;
}
