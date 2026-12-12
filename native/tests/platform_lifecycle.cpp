// Production TV action logic over a wrapped spawn. The wrapper never starts
// luna-send; the bounded subprocess reads JSON from a fixed local fixture.
#include "synergy/platform.hpp"
#include <cerrno>
#include <chrono>
#include <condition_variable>
#include <cstring>
#include <iostream>
#include <mutex>
#include <spawn.h>
#include <string>
#include <string_view>
#include <thread>
#include <vector>

namespace {
int checks = 0;
int failures = 0;
using synergy::Action;
using synergy::Platform;
using namespace std::chrono_literals;
constexpr std::string_view Running = "luna://com.webos.applicationManager/dev/running";
constexpr std::string_view Foreground = "luna://com.webos.applicationManager/getForegroundAppInfo";
constexpr std::string_view Launch = "luna://com.webos.applicationManager/launch";
struct Dispatch { std::string_view method; std::string payload; };
std::mutex calls_mutex;
std::condition_variable calls_changed;
std::vector<Dispatch> calls;
std::string_view held_method;

void reset_calls(std::string_view hold = {}) {
    std::lock_guard lock(calls_mutex);
    calls.clear();
    held_method = hold;
}

void release_call() {
    {
        std::lock_guard lock(calls_mutex);
        held_method = {};
    }
    calls_changed.notify_all();
}

bool await_call(std::string_view method) {
    std::unique_lock lock(calls_mutex);
    return calls_changed.wait_for(lock, 2s, [&] { return !calls.empty() && calls.back().method == method; });
}

std::vector<std::string_view> methods() {
    std::lock_guard lock(calls_mutex);
    std::vector<std::string_view> result;
    for (const auto& call : calls) result.push_back(call.method);
    return result;
}

std::vector<std::string> launch_ids() {
    std::lock_guard lock(calls_mutex);
    std::vector<std::string> ids;
    for (const auto& call : calls)
        if (call.method == Launch) ids.push_back(synergy::Json::parse(call.payload).get("id").str());
    return ids;
}

void check(bool value, const std::string& label) {
    ++checks;
    if (!value) {
        ++failures;
        std::cout << "FAIL " << label << '\n';
    }
}

std::string message(const Platform& platform) { return platform.snapshot().get("message").str(); }
double queued(const Platform& platform) { return platform.snapshot().get("queued").num(); }

bool await_message(const Platform& platform, std::string_view prefix) {
    const auto end = std::chrono::steady_clock::now() + 2s;
    while (std::chrono::steady_clock::now() < end) {
        if (message(platform).starts_with(prefix)) return true;
        std::this_thread::sleep_for(1ms);
    }
    return false;
}

void stop_during_lookup(std::string_view phase) {
    reset_calls(phase);
    Platform platform;
    platform.action(Action::CycleForward, false, platform.generation());
    check(await_call(phase), "cycle reaches the held lookup");
    platform.cancel();  // Same generation invalidation Client::stop uses.
    release_call();
    check(await_message(platform, "Action dropped: capture ended"), "generation is rechecked after the lookups");
    check(methods() == std::vector{Running, Foreground}, "lookups can finish but no launch is dispatched");
}

void stop_with_queued_and_dispatched_actions() {
    reset_calls(Launch);
    Platform platform;
    const auto generation = platform.generation();
    platform.action(Action::Home, false, generation);
    check(await_call(Launch), "first Home reached dispatch");
    release_call();
    check(await_message(platform, "Launch accepted:"), "fixture can complete a real platform-path Home");
    check(launch_ids() == std::vector<std::string>{synergy::HomeApp}, "Home dispatches the configured home ID");

    reset_calls(Launch);
    platform.action(Action::Home, false, generation);
    check(await_call(Launch), "second Home reached dispatch before Stop");
    platform.action(Action::Home, false, generation);
    platform.action(Action::CycleForward, false, generation);
    check(queued(platform) == 2, "Home and Cycle are both queued before Stop");
    platform.cancel();
    release_call();
    check(await_message(platform, "Action dropped: capture ended"), "queued old-generation actions are dropped");
    platform.action(Action::Home, true, platform.generation());
    check(await_message(platform, "DRY RUN: home"), "the worker drains stale work and accepts fresh work");
    check(methods() == std::vector{Launch}, "only the launch already dispatched survives generation change");
    check(launch_ids() == std::vector<std::string>{synergy::HomeApp}, "no queued action changes the Home target");
}

void queue_saturation_and_recovery() {
    reset_calls(Launch);
    Platform platform;
    const auto generation = platform.generation();
    platform.action(Action::Home, false, generation);
    check(await_call(Launch), "worker is occupied before filling the queue");
    for (int i = 0; i < 8; ++i)
        check(platform.post("home", true, generation), "action fits in a free queue slot");
    check(queued(platform) == 8 && !platform.post("home", true, generation), "ninth queued action is refused");
    release_call();
    check(await_message(platform, "DRY RUN: home"), "worker starts draining the held backlog");
    check(platform.post("cycle-", true, generation), "queue accepts work after draining begins");
    check(await_message(platform, "DRY RUN: cycle-"), "fresh work is delivered after the backlog");
}

void cycle_cache_is_scoped_to_generation() {
    reset_calls();
    Platform platform;
    const auto generation = platform.generation();
    platform.action(Action::CycleForward, false, generation);
    check(await_message(platform, "Launch accepted: com.example.second"), "first cycle selects the app after foreground");
    platform.action(Action::CycleForward, false, generation);
    check(await_message(platform, "Launch accepted: com.example.first"), "second cycle reuses the cached order");
    check(methods() == std::vector{Running, Foreground, Launch, Launch}, "same generation reuses its enumeration");
    platform.reset_cycle(generation);
    platform.action(Action::CycleForward, false, generation);
    check(await_message(platform, "Launch accepted: com.example.second"), "explicit reset reloads the cycle cache");
    platform.cancel();
    platform.action(Action::CycleForward, false, platform.generation());
    platform.action(Action::Home, true, platform.generation());
    check(await_message(platform, "DRY RUN: home"), "fresh generation completes its cycle before the dry-run marker");
    check(methods() == std::vector{Running, Foreground, Launch, Launch, Running, Foreground, Launch,
                                  Running, Foreground, Launch}, "new generation enumerates again after a previously warm cache");
    check(launch_ids() == std::vector<std::string>{"com.example.second", "com.example.first",
                                                  "com.example.second", "com.example.second"},
          "actual launch payloads follow, reset and rebuild the cycle order");
}

void repeated_cancellation_and_teardown() {
    reset_calls();
    for (int round = 0; round < 20; ++round) {
        Platform platform;
        const auto old = platform.generation();
        platform.cancel();
        platform.cancel();
        platform.action(Action::CycleForward, false, old);
        platform.action(Action::Home, false, old);
    }
    check(methods().empty(), "worker teardown never dispatches invalidated work across 20 cycles");
}
}  // namespace

extern "C" int __real_posix_spawn(pid_t*, const char*, const posix_spawn_file_actions_t*,
                                  const posix_spawnattr_t*, char* const[], char* const[]);
extern "C" int __wrap_posix_spawn(pid_t* pid, const char* file, const posix_spawn_file_actions_t* actions,
                                  const posix_spawnattr_t* attr, char* const argv[], char* const env[]) {
    if (std::strcmp(file, "/usr/bin/luna-send") || !argv[4] || !argv[5]) return EINVAL;
    const std::string_view uri = argv[4];
    const char* payload = nullptr;
    std::string_view method;
    if (uri == Running) {
        method = Running;
        payload = R"({"returnValue":true,"running":[{"id":"com.example.first"},{"id":"com.example.second"}]})";
    } else if (uri == Foreground) {
        method = Foreground;
        payload = R"({"returnValue":true,"appId":"com.example.first"})";
    } else if (uri == Launch) {
        method = Launch;
        payload = R"({"returnValue":true})";
    } else {
        return EINVAL;
    }
    {
        std::unique_lock lock(calls_mutex);
        calls.push_back({method, argv[5]});
        calls_changed.notify_all();
        if (!calls_changed.wait_for(lock, 5s, [&] { return held_method != method; })) return ETIMEDOUT;
    }
    // No forwarding of the original executable or arguments.
    char executable[] = "/usr/bin/printf";
    char format[] = "%s";
    char* fixture_argv[] = {executable, format, const_cast<char*>(payload), nullptr};
    return __real_posix_spawn(pid, executable, actions, attr, fixture_argv, env);
}

int main() {
    stop_during_lookup(Running);
    stop_during_lookup(Foreground);
    stop_with_queued_and_dispatched_actions();
    queue_saturation_and_recovery();
    cycle_cache_is_scoped_to_generation();
    repeated_cancellation_and_teardown();
    std::cout << "checks=" << checks << " failures=" << failures << '\n';
    return failures ? 1 : 0;
}