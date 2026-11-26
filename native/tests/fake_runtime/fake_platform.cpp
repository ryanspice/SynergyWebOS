// Fake Luna Service2 + GLib runtime for host lifecycle fixtures.
//
// One shared object serves both sonames (libluna-service2.so.3 and
// libglib-2.0.so.0 are links to the same file with one SONAME), so the loader
// deduplicates them and the fixture shares one instance with the production
// code that dlopens them. The fixture links this object and drives it through
// the fake_* control API; production code always runs unmodified.
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <deque>
#include <map>
#include <mutex>
#include <string>
#include <vector>

#include <glib.h>
#include <luna-service2/lunaservice.h>

extern "C" {
void fake_set_method(LSMethodFunc);
LSMethodFunc fake_method_function();
}

namespace {
enum SourceKind { Idle, Timer, Signal };
struct Source {
    int id = 0;
    SourceKind kind = Idle;
    GSourceFunc callback = nullptr;
    void* data = nullptr;
    bool attached = false;
};
struct Call {
    LSMessageToken token = 0;
    LSFilterFunc filter = nullptr;
    void* data = nullptr;
    bool cancelled = false;
    bool reply_queued = false;
    std::string payload;
};
struct FakeLoop { GMainContext* context = nullptr; };
struct Message {
    std::string sender;
    std::string payload;
    int refs = 1;
};

std::mutex mutex;
std::condition_variable work_ready;
std::map<int, Source> sources;
std::deque<int> idle_queue;
std::deque<int> timer_queue;
std::deque<int> signal_queue;
std::deque<std::pair<size_t, std::string>> pending_replies;
std::vector<Call> calls;
std::vector<std::string> replies;
std::vector<std::pair<const char*, void*>> categories;
std::string reply_text;
int next_source = 1;
int next_token = 1;
int unregister_calls = 0;
int attach_calls = 0;
int register_calls = 0;
int cancel_calls = 0;
int retained_at_unregister = 0;
int contexts = 0;
bool fail_register = false;
bool fail_attach = false;
bool fail_cancel = false;
bool cancel_removes_local = true;
bool fail_timer_attach = false;
bool fail_submission = false;
bool fail_unregister = false;
bool hold_unregister = false;
bool fail_reply = false;
bool quit_loop = false;

bool dispatch(int id, bool erase_after) {
    GSourceFunc callback = nullptr;
    void* data = nullptr;
    {
        std::lock_guard lock(mutex);
        auto it = sources.find(id);
        if (it == sources.end()) return false;
        callback = it->second.callback;
        data = it->second.data;
    }
    if (callback) callback(data);
    if (erase_after) {
        std::lock_guard lock(mutex);
        sources.erase(id);
    }
    return true;
}
}  // namespace

extern "C" {

// ---- control API used by the fixture -------------------------------------
void fake_reset() {
    std::lock_guard lock(mutex);
    sources.clear();
    idle_queue.clear();
    timer_queue.clear();
    signal_queue.clear();
    pending_replies.clear();
    calls.clear();
    replies.clear();
    categories.clear();
    reply_text.clear();
    next_source = 1;
    next_token = 1;
    unregister_calls = attach_calls = register_calls = cancel_calls = 0;
    retained_at_unregister = contexts = 0;
    fail_register = fail_attach = fail_cancel = fail_reply = fail_timer_attach = false;
    fail_submission = fail_unregister = hold_unregister = false;
    cancel_removes_local = true;
    quit_loop = false;
    fake_set_method(nullptr);
}
void fake_fail_register(bool value) { std::lock_guard lock(mutex); fail_register = value; }
void fake_fail_attach(bool value) { std::lock_guard lock(mutex); fail_attach = value; }
void fake_fail_cancel(bool removes_local) {
    std::lock_guard lock(mutex);
    fail_cancel = true;
    cancel_removes_local = removes_local;
}
void fake_fail_timer_attach(bool value) { std::lock_guard lock(mutex); fail_timer_attach = value; }
void fake_fail_submission() { std::lock_guard lock(mutex); fail_submission = true; }
void fake_fail_unregister() { std::lock_guard lock(mutex); fail_unregister = true; }
void fake_hold_unregister(bool value) {
    {
        std::lock_guard lock(mutex);
        hold_unregister = value;
    }
    work_ready.notify_all();
}
void fake_fail_reply(bool value) { std::lock_guard lock(mutex); fail_reply = value; }
int fake_register_calls() { std::lock_guard lock(mutex); return register_calls; }
int fake_unregister_calls() { std::lock_guard lock(mutex); return unregister_calls; }
int fake_attach_calls() { std::lock_guard lock(mutex); return attach_calls; }
int fake_call_count() { std::lock_guard lock(mutex); return static_cast<int>(calls.size()); }
int fake_timer_count() { std::lock_guard lock(mutex); return static_cast<int>(timer_queue.size()); }
int fake_source_count() { std::lock_guard lock(mutex); return static_cast<int>(sources.size()); }
int fake_context_count() { std::lock_guard lock(mutex); return contexts; }
int fake_retained_at_unregister() { std::lock_guard lock(mutex); return retained_at_unregister; }
int fake_active_calls() {
    std::lock_guard lock(mutex);
    int count = 0;
    for (const auto& call : calls) if (call.filter) ++count;
    return count;
}
int fake_cancel_calls() { std::lock_guard lock(mutex); return cancel_calls; }
int fake_idle_count() { std::lock_guard lock(mutex); return static_cast<int>(idle_queue.size()); }
int fake_signal_count() { std::lock_guard lock(mutex); return static_cast<int>(signal_queue.size()); }
int fake_cancelled_count() {
    std::lock_guard lock(mutex);
    int n = 0;
    for (const auto& call : calls) n += call.cancelled ? 1 : 0;
    return n;
}
int fake_reply_count() { std::lock_guard lock(mutex); return static_cast<int>(replies.size()); }
std::string fake_call_payload(int index) {
    std::lock_guard lock(mutex);
    return static_cast<size_t>(index) < calls.size() ? calls[static_cast<size_t>(index)].payload : std::string();
}
std::string fake_last_reply() { std::lock_guard lock(mutex); return replies.empty() ? std::string() : replies.back(); }

// Queue a reply for the transport worker's context (0 = oldest call).
bool fake_deliver(int index, const char* payload) {
    {
        std::lock_guard lock(mutex);
        if (index < 0 || static_cast<size_t>(index) >= calls.size()) return false;
        auto& call = calls[static_cast<size_t>(index)];
        if (!call.filter || call.cancelled || call.reply_queued) return false;
        call.reply_queued = true;
        pending_replies.emplace_back(static_cast<size_t>(index), payload);
    }
    work_ready.notify_all();
    return true;
}

// Make the oldest timeout runnable on the transport worker's context.
bool fake_run_timer() {
    {
        std::lock_guard lock(mutex);
        if (timer_queue.empty()) return false;
        idle_queue.push_back(timer_queue.front());
        timer_queue.pop_front();
    }
    work_ready.notify_all();
    return true;
}

// Run one pending idle delivery.
bool fake_iterate_idle() {
    int id = 0;
    {
        std::lock_guard lock(mutex);
        if (idle_queue.empty()) return false;
        id = idle_queue.front();
        idle_queue.pop_front();
    }
    return dispatch(id, true);
}

// Fire the oldest pending signal source.
bool fake_raise_signal() {
    int id = 0;
    {
        std::lock_guard lock(mutex);
        if (signal_queue.empty()) return false;
        id = signal_queue.front();
        signal_queue.pop_front();
    }
    return dispatch(id, false);
}

// Inject an incoming service message and return the method's reply text.
std::string fake_inject(const char* sender, const char* payload) {
    LSMethodFunc method = fake_method_function();
    void* data = nullptr;
    {
        std::lock_guard lock(mutex);
        if (categories.empty()) return std::string("<no category>");
        data = categories.front().second;
        reply_text.clear();
    }
    if (!method) return std::string("<no method>");
    // The service refs the message for its queued job, so it must outlive this
    // frame: the injector holds one ref and the job releases the other.
    auto* message = new Message();
    message->sender = sender ? sender : "";
    message->payload = payload ? payload : "";
    method(reinterpret_cast<LSHandle*>(1), reinterpret_cast<LSMessage*>(message), data);
    {
        std::lock_guard lock(mutex);
        LSMessageUnref(reinterpret_cast<LSMessage*>(message));
        return reply_text;
    }
}

void fake_quit_loop() {
    {
        std::lock_guard lock(mutex);
        quit_loop = true;
    }
    work_ready.notify_all();
}

// ---- fake Luna Service2 ---------------------------------------------------
gboolean LSErrorInit(LSError* error) {
    if (!error) return FALSE;
    error->message = nullptr;
    error->name = nullptr;
    return TRUE;
}
gboolean LSErrorFree(LSError*) { return TRUE; }
void set_error(LSError* error, const char* text) { if (error) error->message = text; }

gboolean LSRegister(const char*, LSHandle** handle, LSError* error) {
    std::lock_guard lock(mutex);
    ++register_calls;
    if (fail_register) {
        set_error(error, "fake register failure");
        return FALSE;
    }
    *handle = reinterpret_cast<LSHandle*>(2);
    return TRUE;
}
gboolean LSUnregister(LSHandle*, LSError* error) {
    std::unique_lock lock(mutex);
    ++unregister_calls;
    work_ready.wait(lock, [] { return !hold_unregister; });
    for (const auto& call : calls) if (call.filter) ++retained_at_unregister;
    if (fail_unregister) {
        set_error(error, "fake unregister failure");
        return FALSE;
    }
    pending_replies.clear();
    for (auto& call : calls) {
        call.filter = nullptr;
        call.data = nullptr;
    }
    return TRUE;
}
gboolean LSRegisterCategory(LSHandle*, const char* name, LSMethod* methods, void*, void*, LSError*) {
    if (methods && methods->function) fake_set_method(methods->function);
    std::lock_guard lock(mutex);
    categories.push_back({name, nullptr});
    return TRUE;
}
gboolean LSCategorySetData(LSHandle*, const char* name, void* data, LSError*) {
    std::lock_guard lock(mutex);
    for (auto& entry : categories)
        if (std::strcmp(entry.first, name) == 0) {
            entry.second = data;
            return TRUE;
        }
    categories.push_back({name, data});
    return TRUE;
}
gboolean LSGmainContextAttach(LSHandle*, GMainContext*, LSError* error) {
    std::lock_guard lock(mutex);
    ++attach_calls;
    if (fail_attach) {
        set_error(error, "fake attach failure");
        return FALSE;
    }
    return TRUE;
}
const char* LSMessageGetSenderServiceName(LSMessage* message) {
    return static_cast<Message*>(static_cast<void*>(message))->sender.c_str();
}
const char* LSMessageGetPayload(LSMessage* message) {
    return static_cast<Message*>(static_cast<void*>(message))->payload.c_str();
}
gboolean LSMessageReply(LSHandle*, LSMessage*, const char* text, LSError* error) {
    std::lock_guard lock(mutex);
    if (fail_reply) {
        set_error(error, "fake reply failure");
        return FALSE;
    }
    reply_text = text ? text : "";
    replies.push_back(reply_text);
    return TRUE;
}
LSMessage* LSMessageRef(LSMessage* message) {
    ++static_cast<Message*>(static_cast<void*>(message))->refs;
    return message;
}
LSMessage* LSMessageUnref(LSMessage* message) {
    auto* m = static_cast<Message*>(static_cast<void*>(message));
    if (!m) return message;
    if (--m->refs <= 0) {
        delete m;
        return nullptr;
    }
    return message;
}
gboolean LSCallOneReply(LSHandle*, const char*, const char* payload, LSFilterFunc filter, void* data,
                        LSMessageToken* token, LSError* error) {
    std::lock_guard lock(mutex);
    if (fail_submission) {
        set_error(error, "fake submission failure");
        return FALSE;
    }
    if (!filter || !token) {
        set_error(error, "fake call misused");
        return FALSE;
    }
    Call call;
    call.token = static_cast<LSMessageToken>(next_token++);
    call.filter = filter;
    call.data = data;
    calls.push_back(call);
    calls.back().payload = payload ? payload : "";
    *token = call.token;
    work_ready.notify_all();
    return TRUE;
}
gboolean LSCallCancel(LSHandle*, LSMessageToken token, LSError* error) {
    std::lock_guard lock(mutex);
    ++cancel_calls;
    for (auto& call : calls) {
        if (call.token != token || !call.filter) continue;
        // The reference removes locally on send failure. The retained mode
        // only models ownership bookkeeping; it never dispatches that call.
        if (!fail_cancel || cancel_removes_local) {
            call.cancelled = true;
            call.filter = nullptr;
            call.data = nullptr;
        } else {
            call.reply_queued = true; // Disallow any subsequent driver delivery.
        }
        if (!fail_cancel) return TRUE;
        set_error(error, "fake cancel send failure");
        return FALSE;
    }
    set_error(error, "fake call no longer registered");
    return FALSE;
}

// ---- fake GLib ------------------------------------------------------------
GMainContext* g_main_context_new() {
    std::lock_guard lock(mutex);
    ++contexts;
    return reinterpret_cast<GMainContext*>(3);
}
void g_main_context_unref(GMainContext*) { std::lock_guard lock(mutex); --contexts; }
gboolean g_main_context_iteration(GMainContext*, gboolean may_block) {
    LSFilterFunc filter = nullptr;
    void* data = nullptr;
    Message message;
    int source = 0;
    {
        std::unique_lock lock(mutex);
        if (may_block) work_ready.wait(lock, [] { return !pending_replies.empty() || !idle_queue.empty(); });
        if (!pending_replies.empty()) {
            auto [index, payload] = std::move(pending_replies.front());
            pending_replies.pop_front();
            auto& call = calls[index];
            filter = call.filter;
            data = call.data;
            call.filter = nullptr;
            call.data = nullptr;
            message.payload = std::move(payload);
        } else if (!idle_queue.empty()) {
            source = idle_queue.front();
            idle_queue.pop_front();
        }
    }
    if (filter) {
        filter(reinterpret_cast<LSHandle*>(1), reinterpret_cast<LSMessage*>(&message), data);
        return TRUE;
    }
    return source != 0 && dispatch(source, false);
}
GMainLoop* g_main_loop_new(GMainContext* context, gboolean) {
    auto* loop = new FakeLoop();
    loop->context = context;
    return reinterpret_cast<GMainLoop*>(loop);
}
void g_main_loop_run(GMainLoop*) {
    // The service fixture explicitly pumps deliveries on its driver thread.
    std::unique_lock lock(mutex);
    work_ready.wait(lock, [] { return quit_loop; });
}
void g_main_loop_quit(GMainLoop*) { fake_quit_loop(); }
void g_main_loop_unref(GMainLoop* loop) { delete reinterpret_cast<FakeLoop*>(loop); }

static GSource* new_source(SourceKind kind) {
    std::lock_guard lock(mutex);
    const int id = next_source++;
    Source entry;
    entry.id = id;
    entry.kind = kind;
    sources[id] = entry;
    return reinterpret_cast<GSource*>(static_cast<guintptr>(id));
}
GSource* g_timeout_source_new(guint) { return new_source(Timer); }
GSource* g_idle_source_new() { return new_source(Idle); }
GSource* g_unix_signal_source_new(int) { return new_source(Signal); }
void g_source_set_callback(GSource* source, GSourceFunc callback, gpointer data, GDestroyNotify) {
    std::lock_guard lock(mutex);
    const int id = static_cast<int>(reinterpret_cast<guintptr>(source));
    auto it = sources.find(id);
    if (it == sources.end()) return;
    it->second.callback = callback;
    it->second.data = data;
}
guint g_source_attach(GSource* source, GMainContext*) {
    std::lock_guard lock(mutex);
    const int id = static_cast<int>(reinterpret_cast<guintptr>(source));
    auto it = sources.find(id);
    if (it == sources.end() || (it->second.kind == Timer && fail_timer_attach)) return 0;
    it->second.attached = true;
    if (it->second.kind == Timer) timer_queue.push_back(id);
    else if (it->second.kind == Signal) signal_queue.push_back(id);
    else idle_queue.push_back(id);
    work_ready.notify_all();
    return static_cast<guint>(id);
}
void g_source_destroy(GSource* source) {
    std::lock_guard lock(mutex);
    const int id = static_cast<int>(reinterpret_cast<guintptr>(source));
    auto it = sources.find(id);
    if (it != sources.end()) it->second.attached = false;
    for (auto* queue : {&idle_queue, &timer_queue, &signal_queue})
        for (auto iter = queue->begin(); iter != queue->end();)
            if (*iter == id) iter = queue->erase(iter);
            else ++iter;
}
void g_source_unref(GSource* source) {
    std::lock_guard lock(mutex);
    const int id = static_cast<int>(reinterpret_cast<guintptr>(source));
    auto it = sources.find(id);
    if (it != sources.end() && !it->second.attached) sources.erase(it);
}
}  // extern "C"

namespace {
LSMethodFunc g_method = nullptr;
}
extern "C" void fake_set_method(LSMethodFunc function) { g_method = function; }
extern "C" LSMethodFunc fake_method_function() { return g_method; }
