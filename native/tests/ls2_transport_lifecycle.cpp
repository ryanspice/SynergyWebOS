// LS2 transport lifecycle fixtures over the fake platform runtime.
//
// The production translation unit (src/ls2_transport.cpp) is compiled unchanged
// and linked here; only the platform DSO underneath it is faked. Replies,
// timeouts and cancellation are driven explicitly, so no test sleeps to imitate
// a clock.
#include "synergy/ls2_transport.hpp"
#include <array>
#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <iostream>
#include <semaphore>
#include <string>
#include <string_view>
#include <thread>
#include <vector>

extern "C" {
void fake_reset();
void fake_fail_register(bool);
void fake_fail_attach(bool);
void fake_fail_cancel(bool);
void fake_fail_timer_attach(bool);
void fake_fail_submission();
void fake_fail_unregister();
void fake_hold_unregister(bool);
int fake_register_calls();
int fake_unregister_calls();
int fake_attach_calls();
int fake_call_count();
int fake_timer_count();
int fake_source_count();
int fake_context_count();
int fake_retained_at_unregister();
int fake_active_calls();
int fake_cancel_calls();
int fake_idle_count();
int fake_cancelled_count();
int fake_reply_count();
bool fake_deliver(int index, const char* payload);
bool fake_deliver_with_timer(int index, const char* payload, bool timer_first);
bool fake_run_timer();
bool fake_iterate_idle();
std::string fake_call_payload(int index);
std::string fake_call_uri(int index);
std::string fake_paired_dispatch_order();
}

namespace {
using synergy::Json;
int checks = 0;
int failures = 0;

void check(bool value, const std::string& label) {
    ++checks;
    if (!value) {
        ++failures;
        std::cout << "FAIL " << label << '\n';
    }
}

Json object_request(const char* op) {
    auto j = Json::object();
    j.set("op", Json::string(op));
    j.set("schema", Json::number(1));
    return j;
}

// A request run on its own thread, so the caller can reply, time out or cancel
// while the production code waits in its GLib iteration loop.
struct Runner {
    std::thread thread;
    std::string result;
    std::string error;
    std::string retry_error;
    std::atomic<bool> finished{false};
    std::atomic<bool> retry_finished{false};
    std::binary_semaphore exit_worker{0};
    std::binary_semaphore retry_request{0};

    void start(Json request, int timeout_ms, bool retry = false) {
        thread = std::thread([this, request, timeout_ms, retry] {
            // Each Runner owns a thread, and the transport keeps its connection
            // in a thread_local, so this also exercises connection teardown.
            try {
                result = synergy::ls2_request(request, timeout_ms).dump();
            } catch (const std::exception& e) {
                error = e.what();
            }
            finished = true;
            if (retry) {
                retry_request.acquire();
                try {
                    (void)synergy::ls2_request(request, timeout_ms);
                } catch (const std::exception& e) {
                    retry_error = e.what();
                }
                retry_finished = true;
            }
            exit_worker.acquire();
        });
    }
    // Wait for the production call to register, then for a bounded settle.
    bool await_call(size_t count = 1) {
        for (int i = 0; i < 2000 && fake_call_count() < static_cast<int>(count); ++i)
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        return fake_call_count() >= static_cast<int>(count);
    }
    bool await_done() {
        for (int i = 0; i < 4000 && !finished; ++i) std::this_thread::sleep_for(std::chrono::milliseconds(1));
        return finished.load();
    }
    bool await_retry_done() {
        for (int i = 0; i < 600 && !retry_finished; ++i) std::this_thread::sleep_for(std::chrono::milliseconds(1));
        return retry_finished.load();
    }
    void join() {
        if (thread.joinable()) {
            exit_worker.release();
            thread.join();
        }
    }
};

bool contains(const std::string& haystack, const char* needle) {
    return haystack.find(needle) != std::string::npos;
}

// ---- scenarios -----------------------------------------------------------

void success_round_trip() {
    fake_reset();
    Runner runner;
    runner.start(object_request("status"), 1000);
    check(runner.await_call(), "transport issues the control call");
    check(contains(fake_call_payload(0), "\"op\":\"status\""), "request payload carries the operation");
    check(fake_timer_count() == 1, "one deadline source is armed per request");
    check(!runner.finished, "an outstanding request waits for delivery");
    check(fake_deliver(0, "{\"ok\":true,\"value\":7}"), "reply reaches the outstanding call");
    check(runner.await_done(), "request returns after the reply");
    runner.join();
    check(runner.error.empty(), "successful request does not throw");
    check(contains(runner.result, "\"ok\":true"), "reply payload is parsed into the result");
    check(fake_timer_count() == 0, "deadline source is destroyed after the reply");
    check(fake_cancel_calls() == 0, "a completed one-shot reply needs no explicit cancel");
    check(fake_unregister_calls() == 1, "the thread-local connection unregisters at thread exit");
}

void registration_failure_then_recovery() {
    fake_reset();
    fake_fail_register(true);
    {
        Runner runner;
        runner.start(object_request("status"), 1000);
        check(runner.await_done(), "registration failure returns promptly");
        runner.join();
        check(contains(runner.error, "LS2 app registration"), "registration failure is reported by name");
    }
    check(fake_unregister_calls() == 0, "no handle is unregistered when registration failed");
    fake_fail_register(false);
    fake_reset();
    Runner runner;
    runner.start(object_request("snapshot"), 1000);
    check(runner.await_call(), "a later request registers again");
    check(fake_register_calls() == 1, "recovery performs exactly one registration");
    fake_deliver(0, "{\"ok\":true}");
    check(runner.await_done(), "recovered request completes");
    runner.join();
    check(runner.error.empty(), "recovered request succeeds");
}

void attach_failure_closes_connection() {
    fake_reset();
    fake_fail_attach(true);
    {
        Runner runner;
        runner.start(object_request("status"), 1000);
        check(runner.await_done(), "context attachment failure returns promptly");
        runner.join();
        check(contains(runner.error, "fake attach failure"), "attachment failure carries the runtime message");
    }
    check(fake_unregister_calls() == 1, "a registered handle is released when attachment fails");
    check(fake_call_count() == 0, "no call is issued without an attached context");
}

void missing_reply_times_out() {
    fake_reset();
    Runner runner;
    runner.start(object_request("status"), 1000);
    check(runner.await_call(), "call is outstanding before the deadline");
    check(fake_run_timer(), "the deadline source fires");
    check(runner.await_done(), "the deadline completes the request");
    runner.join();
    check(contains(runner.result, "LS2 control deadline exceeded"), "timeout is reported as a failure result");
    check(fake_cancelled_count() == 1, "the timed-out token is cancelled");
    check(fake_timer_count() == 0, "the deadline source is cleaned up after timing out");
}

void late_reply_after_timeout() {
    fake_reset();
    Runner runner;
    runner.start(object_request("status"), 1000);
    check(runner.await_call(), "call is outstanding");
    fake_run_timer();
    check(runner.await_done(), "request finished on the deadline");
    check(fake_unregister_calls() == 0 && fake_cancelled_count() == 1,
          "timeout cancels the token while the worker still owns its connection");
    // The cancelled token must not dispatch to the released request state.
    check(!fake_deliver(0, "{\"ok\":true,\"late\":true}"), "a late reply is dropped after the cancel");
    runner.join();
    check(contains(runner.result, "deadline"), "late reply does not replace the timeout result");
    check(runner.error.empty(), "late reply does not throw");
}

void malformed_and_error_replies() {
    fake_reset();
    {
        Runner runner;
        runner.start(object_request("status"), 1000);
        check(runner.await_call(), "call for the malformed reply");
        fake_deliver(0, "{\"ok\":");
        check(runner.await_done(), "malformed reply completes the request");
        runner.join();
        check(contains(runner.result, "\"ok\":false"), "malformed reply becomes a failure result");
        check(!runner.error.size(), "malformed reply does not throw");
    }
    fake_reset();
    {
        Runner runner;
        runner.start(object_request("status"), 1000);
        check(runner.await_call(), "call for the error reply");
        fake_deliver(0, "{\"errorText\":\"Bridge queue is full\"}");
        check(runner.await_done(), "error reply completes the request");
        runner.join();
        check(contains(runner.result, "Bridge queue is full"), "errorText becomes the failure message");
    }
}

void reply_size_boundaries() {
    fake_reset();
    {
        Runner runner;
        runner.start(object_request("status"), 1000);
        check(runner.await_call(), "call for the oversized reply");
        std::string big = "{\"pad\":\"";
        big.append(131072, 'x');
        big += "\"}";
        fake_deliver(0, big.c_str());
        check(runner.await_done(), "oversized reply completes the request");
        runner.join();
        check(contains(runner.result, "exceeded bounds"), "reply beyond 128 KiB is refused");
    }
    fake_reset();
    {
        Runner runner;
        runner.start(object_request("status"), 1000);
        check(runner.await_call(), "call for the exact-size reply");
        std::string big = "{\"pad\":\"";
        big.append(131072 - big.size() - 2, 'x');
        big += "\"}";
        check(fake_deliver(0, big.c_str()), "the exact 128 KiB reply is delivered");
        check(runner.await_done(), "the exact-size reply completes the request");
        runner.join();
        check(runner.result == big, "the exact 128 KiB reply parses without truncation");
    }
    // An empty reply must fail rather than parse as an empty document.
    fake_reset();
    {
        Runner runner;
        runner.start(object_request("status"), 1000);
        check(runner.await_call(), "call for the empty reply");
        fake_deliver(0, "");
        check(runner.await_done(), "empty reply completes the request");
        runner.join();
        check(contains(runner.result, "\"ok\":false"), "empty reply becomes a failure result");
    }
}

void request_size_boundaries() {
    fake_reset();
    const auto big = synergy::Json::string(std::string(16400, 'y'));
    auto request = object_request("configure");
    request.set("config", big);
    bool threw = false;
    try {
        synergy::ls2_request(request, 1000);
    } catch (const std::exception&) {
        threw = true;
    }
    check(threw, "a request over 16 KiB is refused before any call");
    check(fake_call_count() == 0, "oversized request never reaches the runtime");

    for (int bad : {0, 5001}) {
        bool rejected = false;
        try {
            synergy::ls2_request(object_request("status"), bad);
        } catch (const std::exception&) {
            rejected = true;
        }
        check(rejected, "invalid LS2 deadline is refused");
    }

    fake_reset();
    auto exact = object_request("configure");
    exact.set("config", Json::string(""));
    exact.set("config", Json::string(std::string(16384 - exact.dump().size(), 'x')));
    Runner runner;
    runner.start(exact, 1000);
    check(runner.await_call(), "the exact 16 KiB request reaches the runtime");
    check(fake_call_payload(0) == exact.dump(), "the exact-size request is not truncated");
    fake_deliver(0, "{\"ok\":true}");
    check(runner.await_done(), "the exact-size request completes");
    runner.join();
}

void setup_failures_release_source() {
    for (bool timer_attached : {false, true}) {
        fake_reset();
        if (timer_attached) fake_fail_submission();
        else fake_fail_timer_attach(true);
        Runner runner;
        runner.start(object_request("status"), 1000);
        check(runner.await_done(), "setup failure returns promptly");
        check(fake_source_count() == 0, "setup failure releases the timer before the worker exits");
        check(fake_call_count() == 0 && fake_cancel_calls() == 0, "no token needs cleanup if submission failed");
        check(fake_unregister_calls() == 0, "setup failure does not retire an unused connection");
        runner.join();
        const auto expected = timer_attached ? "fake submission failure" : "Cannot attach LS2 deadline source";
        check(contains(runner.error, expected), "setup failure preserves its original error");
    }
}

void deadline_fires_after_reply_is_ignored() {
    fake_reset();
    Runner runner;
    runner.start(object_request("status"), 1000);
    check(runner.await_call(), "call is outstanding");
    fake_deliver(0, "{\"ok\":true}");
    check(runner.await_done(), "reply completes the request");
    runner.join();
    check(!fake_run_timer(), "the deadline source is gone once the reply arrived");
}

void co_dispatched_deadline_preserves_connection() {
    fake_reset();
    constexpr auto endpoint = "luna://dev.canopy.synergywebos.control/control/request";
    constexpr std::array ops{"status", "status", "stop"};
    std::array<std::string, ops.size()> results;
    std::array<std::string, ops.size()> errors;
    std::atomic<bool> finished{false};
    std::thread worker([&] {
        for (size_t i = 0; i < ops.size(); ++i) {
            try {
                results[i] = synergy::ls2_request(object_request(ops[i]), 1000).dump();
            } catch (const std::exception& e) {
                errors[i] = e.what();
            }
        }
        finished = true;
    });

    // Synthetic control endpoint: handle only the actual routed request and
    // change its input state only on receipt of a valid Stop. No sockets/bus.
    std::array<bool, ops.size()> answered{};
    bool running = true;
    int stop_requests = 0;
    for (int index = 0; index < static_cast<int>(ops.size()); ++index) {
        for (int i = 0; i < 2000 && !finished && fake_call_count() <= index; ++i)
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        if (fake_call_count() <= index) break;

        const auto payload = fake_call_payload(index);
        const bool routed = fake_call_uri(index) == endpoint && payload == object_request(ops[index]).dump();
        if (routed && std::string_view(ops[index]) == "stop") {
            ++stop_requests;
            running = false;
        }
        const char* reply = !routed ? "{\"ok\":false}" :
            (running ? "{\"ok\":true,\"running\":true}" : "{\"ok\":true,\"running\":false}");
        const bool delivered = index < 2 ? fake_deliver_with_timer(index, reply, index == 0) : fake_deliver(index, reply);
        answered[index] = routed && delivered;
        if (!delivered) fake_run_timer();
    }
    worker.join(); // CTest bounds the process even if the transport stops making progress.
    const auto order = fake_paired_dispatch_order();
    std::cout << "paired dispatch=" << order << " cancels=" << fake_cancel_calls()
              << " registrations=" << fake_register_calls() << " calls=" << fake_call_count()
              << " endpoint_stops=" << stop_requests << '\n';
    for (size_t i = 0; i < ops.size(); ++i) {
        if (!errors[i].empty()) std::cout << "request " << i << " (" << ops[i] << "): " << errors[i] << '\n';
    }
    check(answered[0] && answered[1], "synthetic control endpoint receives and answers both status requests");
    check(order.starts_with("TR"), "timer then consumed one-shot reply ran in one iteration");
    check(errors[0].empty() && results[0] == synergy::failure("LS2 control deadline exceeded").dump(),
          "timer-first returns the timeout, not the late success");
    check(fake_cancel_calls() == 0, "do not cancel a token whose one-shot callback already ran");
    check(order == "TRRT" && errors[1].empty() && results[1] == "{\"ok\":true,\"running\":true}",
          "next status succeeds on the same worker; reply-first keeps the reply");
    check(answered[2] && stop_requests == 1 && !running && errors[2].empty() &&
          results[2] == "{\"ok\":true,\"running\":false}",
          "Stop reaches the synthetic control endpoint and returns its acknowledgement");
    check(fake_register_calls() == 1 && fake_attach_calls() == 1 && fake_unregister_calls() == 1 &&
          fake_active_calls() == 0 && fake_source_count() == 0 && fake_context_count() == 0,
          "all calls reuse one connection, then owner teardown releases it");
}

// A batch of sequential requests issued by one thread, so a thread_local
// connection can be reused and observed.
struct Batch {
    std::thread thread;
    std::atomic<int> completed{0};
    std::string error;
    std::vector<std::string> replies;

    void start(int count) {
        thread = std::thread([this, count] {
            for (int i = 0; i < count; ++i) {
                try {
                    const auto reply = synergy::ls2_request(object_request("status"), 1000).dump();
                    replies.push_back(reply);
                    if (reply.find("\"ok\":true") == std::string::npos) error = reply;
                } catch (const std::exception& e) {
                    error = e.what();
                    break;
                }
                completed.fetch_add(1);
            }
        });
    }
    bool await_calls(int total) {
        for (int i = 0; i < 4000 && fake_call_count() < total; ++i)
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        return fake_call_count() >= total;
    }
    void join() { if (thread.joinable()) thread.join(); }
};

void repeated_requests_do_not_accumulate() {
    fake_reset();
    constexpr int Total = 41;
    Batch batch;
    batch.start(Total);
    for (int i = 0; i < Total; ++i) {
        if (!batch.await_calls(i + 1)) {
            check(false, "repeated request registers a call");
            break;
        }
        fake_deliver(i, "{\"ok\":true}");
    }
    batch.join();
    check(batch.completed.load() == Total, "all 41 sequential requests completed");
    check(batch.error.empty(), "repeated requests stay successful");
    check(fake_timer_count() == 0, "no deadline source survives 41 requests");
    check(fake_idle_count() == 0, "no idle source survives 41 requests");
    check(fake_active_calls() == 0 && fake_source_count() == 0 && fake_context_count() == 0,
          "no local registration, source, or context survives the worker");
    check(fake_unregister_calls() == 1, "one connection serves all 41 requests");
    check(fake_register_calls() == 1, "the connection is registered once");
}

void connection_is_per_thread() {
    fake_reset();
    {
        Batch first;
        first.start(1);
        check(first.await_calls(1), "first thread call is outstanding");
        fake_deliver(0, "{\"ok\":true}");
        first.join();
        check(first.completed.load() == 1, "first thread request completes");
    }
    check(fake_register_calls() == 1, "one registration for the first thread");
    check(fake_unregister_calls() == 1, "the first thread released its connection");

    {
        Batch second;
        second.start(1);
        check(second.await_calls(2), "a second thread issues its own call");
        fake_deliver(1, "{\"ok\":true}");
        second.join();
        check(second.completed.load() == 1, "second thread request completes");
    }
    check(fake_register_calls() == 2, "a new thread registers its own connection");
    check(fake_unregister_calls() == 2, "a new thread releases its own connection");
}

void service_restart_recovers() {
    // Model temporary helper unavailability, not a real hub restart.
    fake_reset();
    Batch batch;
    batch.start(2);
    check(batch.await_calls(1), "call during the simulated helper outage");
    fake_deliver(0, "{\"errorText\":\"helper unavailable\"}");
    check(batch.await_calls(2), "the same worker calls again after the outage");
    fake_deliver(1, "{\"ok\":true}");
    batch.join();
    check(batch.replies.size() == 2 && contains(batch.replies[0], "helper unavailable") &&
          contains(batch.replies[1], "\"ok\":true"), "helper outage is reported and the next request succeeds");
    check(fake_register_calls() == 1 && fake_unregister_calls() == 1, "the worker retains and releases just one connection");
}

void pending_cancel_error_retires_connection(bool removes_local) {
    fake_reset();
    fake_fail_cancel(removes_local);
    fake_hold_unregister(true);
    Runner old;
    old.start(object_request("status"), 1000, true);
    check(old.await_call(), "first request is outstanding before its deadline");
    check(fake_run_timer(), "first deadline fires");
    const bool returned = old.await_done();
    check(returned && fake_unregister_calls() == 0, "the deadline returns without waiting for a blocked unregister");
    if (!returned) fake_hold_unregister(false);
    check(fake_cancel_calls() == 1 && fake_cancelled_count() == (removes_local ? 1 : 0),
          "the fake cancel status is independent of local removal");
    check(fake_active_calls() == (removes_local ? 0 : 1) && fake_source_count() == 0,
          "the timer is gone while the registration outcome is still indeterminate");
    old.retry_request.release();
    const bool retry_returned = old.await_retry_done();
    check(retry_returned && fake_call_count() == 1, "the retired worker returns an error without submitting more work");
    // Let an incorrect implementation finish on a timer rather than hang the
    // fixture. No retained callback is ever dispatched by this test.
    if (!retry_returned) fake_run_timer();
    fake_hold_unregister(false);
    old.join();
    check(contains(old.retry_error, "LS2 cleanup could not be confirmed"), "the retired worker reports the reason for refusal");
    check(old.error.empty() && contains(old.result, "deadline exceeded"), "cleanup preserves the original timeout");
    check(fake_retained_at_unregister() == (removes_local ? 0 : 1),
          "unregister observes the expected registration state");
    check(fake_unregister_calls() == 1 && fake_active_calls() == 0 && fake_context_count() == 0,
          "successful owner teardown retires the old registration and context");

    const auto next_call = fake_call_count();
    Runner next;
    next.start(object_request("status"), 1000);
    check(next.await_call(static_cast<size_t>(next_call + 1)), "a replacement worker can connect after confirmed teardown");
    check(fake_deliver(next_call, "{\"ok\":true}"), "the new connection receives a normal reply");
    check(next.await_done(), "the replacement request returns");
    next.join();
    check(next.error.empty() && contains(next.result, "\"ok\":true"), "the replacement request succeeds normally");
    check(fake_register_calls() == 2, "the healthy replacement uses a fresh registration");
    check(fake_cancel_calls() == 1 && fake_unregister_calls() == 2 && fake_source_count() == 0 &&
          fake_context_count() == 0 && fake_active_calls() == 0,
          "neither request leaves a source, registration, or context");
}

void unregister_failure_blocks_further_work() {
    fake_reset();
    fake_fail_cancel(false);
    fake_fail_unregister();
    Runner runner;
    runner.start(object_request("status"), 1000);
    check(runner.await_call(), "call is outstanding before timeout and unregister failure");
    check(fake_run_timer(), "deadline fires");
    check(runner.await_done(), "request completes without waiting on indeterminate retirement");
    check(fake_unregister_calls() == 0, "unregister runs only when the retired worker exits");
    runner.join();
    const bool contained = fake_unregister_calls() == 1 && fake_context_count() == 1;
    check(contained, "failed unregister does not drop the private context");
    check(runner.error.empty() && contains(runner.result, "deadline exceeded"), "the original timeout is preserved");
    check(fake_active_calls() == 1 && fake_source_count() == 0, "only the potentially registered callback is retained");
    if (!contained) return; // Do not enter an unverified runtime again.

    for (int i = 0; i < 3; ++i) {
        Runner next;
        next.start(object_request("status"), 1000);
        if (!next.await_done()) {
            std::cerr << "FAIL a quarantined connection admitted work\n";
            std::exit(EXIT_FAILURE);
        }
        next.join();
        check(contains(next.error, "LS2 cleanup could not be confirmed"), "new workers fail closed after quarantine");
    }
    check(fake_register_calls() == 1 && fake_unregister_calls() == 1 && fake_call_count() == 1 &&
          fake_context_count() == 1 && fake_active_calls() == 1 && fake_source_count() == 0,
          "quarantine does not retry an indeterminate handle or accumulate resources");
}

long open_fds() {
    std::ifstream count("/proc/self/fd");
    long n = 0;
    for (std::string line; std::getline(count, line);) ++n;
    return n;
}
}  // namespace

int main(int argc, char** argv) {
    if (argc == 2 && std::string_view(argv[1]) == "unregister-failure") {
        unregister_failure_blocks_further_work();
        std::cout << "checks=" << checks << " failures=" << failures << '\n';
        return failures ? 1 : 0;
    }
    if (argc == 2 && std::string_view(argv[1]) == "co-dispatch") {
        co_dispatched_deadline_preserves_connection();
        std::cout << "checks=" << checks << " failures=" << failures << '\n';
        return failures ? 1 : 0;
    }
    if (argc != 1) return 2;
    const long fds_before = open_fds();
    success_round_trip();
    registration_failure_then_recovery();
    attach_failure_closes_connection();
    missing_reply_times_out();
    late_reply_after_timeout();
    malformed_and_error_replies();
    reply_size_boundaries();
    request_size_boundaries();
    setup_failures_release_source();
    deadline_fires_after_reply_is_ignored();
    repeated_requests_do_not_accumulate();
    connection_is_per_thread();
    service_restart_recovers();
    pending_cancel_error_retires_connection(true);
    pending_cancel_error_retires_connection(false);
    const long fds_after = open_fds();
    check(fds_after <= fds_before + 1, "no file descriptor accumulates across the suite");
    std::cout << "checks=" << checks << " failures=" << failures << '\n';
    return failures ? 1 : 0;
}
