#include "synergy/ls2_transport.hpp"
#include "synergy/ls2_runtime.hpp"
#include <atomic>
#include <cstring>
#include <memory>
#include <utility>
namespace synergy {
namespace {
struct Call {
    enum class State { Waiting, Replied, TimedOut, Retiring };
    Ls2Runtime& api;
    GSource* timer=nullptr;
    LSMessageToken token=LSMESSAGE_TOKEN_INVALID;
    State state=State::Waiting;
    bool reply_completed=false;
    Json result;
    explicit Call(Ls2Runtime& runtime):api(runtime){}
    static bool reply(LSHandle*,LSMessage* message,void* data)noexcept{
        auto& call=*static_cast<Call*>(data);
        // One iteration can dispatch the deadline and then the one-shot reply.
        // The reply consumes the registration even if the timeout already won.
        call.reply_completed=true;
        if(call.state!=State::Waiting)return true;
        try{
            const char* raw=call.api.LSMessageGetPayload_(message);
            const size_t n=raw?strnlen(raw,131073):0;
            if(!n||n>131072)throw std::runtime_error("LS2 reply exceeded bounds");
            call.result=Json::parse(std::string(raw,n),131072);
            if(!call.result.get("errorText").empty())call.result=failure(call.result.get("errorText").str());
        }catch(const std::exception& e){call.result=failure(e.what());}
        catch(...){call.result=failure("Invalid LS2 reply");}
        call.state=State::Replied;return true;
    }
    static gboolean timeout(void* data)noexcept{
        auto& call=*static_cast<Call*>(data);
        if(call.state==State::Waiting)call.state=State::TimedOut;
        return G_SOURCE_REMOVE;
    }
};
class ClientConnection {
public:
    Ls2Runtime api;
    GMainContext* context=nullptr;
    LSHandle* handle=nullptr;
    std::unique_ptr<Call> active;
    void open(){
        context=api.g_main_context_new_();
        if(!context)throw std::runtime_error("Cannot create LS2 context");
        Ls2Error error(api);
        if(!api.LSRegister_(Ls2ClientName,&handle,&error.value))throw std::runtime_error("LS2 app registration: "+error.message());
        if(!api.LSGmainContextAttach_(handle,context,&error.value))throw std::runtime_error(error.message());
    }
    bool close()noexcept{
        if(handle){
            Ls2Error error(api);
            if(!api.LSUnregister_(handle,&error.value))return false;
            handle=nullptr;
        }
        if(context){api.g_main_context_unref_(context);context=nullptr;}
        return true;
    }
};

// There is one named UI control connection. Reserving its slot before opening
// bounds an unconfirmed teardown to one connection (and one callback) for the
// process, even if the worker exits or another worker tries to take over.
std::atomic_flag connection_slot=ATOMIC_FLAG_INIT;
std::atomic<ClientConnection*> quarantined{nullptr};

class WorkerConnection {
    std::unique_ptr<ClientConnection> connection_;
    bool retired_=false;
    void retire()noexcept{
        if(!connection_)return;
        if(!connection_->close()){
            // The firmware did not confirm teardown. Never pump this private
            // context, retry the handle, or unload its runtime. Keep ownership
            // until process exit and leave the slot permanently occupied.
            quarantined.store(connection_.release(),std::memory_order_release);
            return;
        }
        connection_.reset();
        connection_slot.clear(std::memory_order_release);
    }
public:
    ~WorkerConnection(){retire();}
    ClientConnection& get(){
        if(retired_)throw std::runtime_error("LS2 cleanup could not be confirmed; restart the application");
        if(!connection_){
            if(connection_slot.test_and_set(std::memory_order_acquire)){
                if(quarantined.load(std::memory_order_acquire))
                    throw std::runtime_error("LS2 cleanup could not be confirmed; restart the application");
                throw std::runtime_error("LS2 app registration: another worker owns the control connection");
            }
            try{
                connection_=std::make_unique<ClientConnection>();
                connection_->open();
            }catch(...){
                if(connection_)retire();
                else connection_slot.clear(std::memory_order_release);
                throw;
            }
        }
        return *connection_;
    }
    void finish()noexcept{
        if(retired_||!connection_||!connection_->active)return;
        auto& connection=*connection_;
        auto& call=*connection.active;
        call.state=Call::State::Retiring;
        auto& api=connection.api;
        if(auto* timer=std::exchange(call.timer,nullptr)){
            api.g_source_destroy_(timer);
            api.g_source_unref_(timer);
        }
        if(!call.reply_completed&&call.token!=LSMESSAGE_TOKEN_INVALID){
            bool confirmed;
            {
                Ls2Error error(api);
                confirmed=api.LSCallCancel_(connection.handle,call.token,&error.value);
            }
            // False does not say whether the local registration was removed.
            // Stop pumping the context and keep the Call alive. Unregister can
            // flush synchronously, so defer it to the owning worker's teardown
            // rather than holding up the request's timeout or error result.
            if(!confirmed){retired_=true;return;}
        }
        connection.active.reset();
    }
};
struct RequestCleanup {
    WorkerConnection& worker;
    ~RequestCleanup(){worker.finish();}
};
}
Json ls2_request(const Json& request_json,int timeout_ms){
    if(timeout_ms<1||timeout_ms>5000)throw std::runtime_error("Invalid LS2 deadline");
    const auto payload=request_json.dump();
    if(payload.size()>16384)throw std::runtime_error("LS2 request too large");
    thread_local WorkerConnection worker;
    auto& connection=worker.get();
    auto& api=connection.api;
    if(connection.active)throw std::runtime_error("LS2 control request is already active");
    connection.active=std::make_unique<Call>(api);
    auto& call=*connection.active;
    RequestCleanup cleanup{worker};
    Ls2Error error(api);
    call.timer=api.g_timeout_source_new_(static_cast<guint>(timeout_ms));
    if(!call.timer)throw std::runtime_error("Cannot allocate LS2 deadline source");
    api.g_source_set_callback_(call.timer,&Call::timeout,&call,nullptr);
    if(!api.g_source_attach_(call.timer,connection.context))throw std::runtime_error("Cannot attach LS2 deadline source");
    if(!api.LSCallOneReply_(connection.handle,"luna://dev.canopy.synergywebos.control/control/request",payload.c_str(),&Call::reply,&call,&call.token,&error.value))throw std::runtime_error(error.message());
    while(call.state==Call::State::Waiting)api.g_main_context_iteration_(connection.context,TRUE);
    if(call.state==Call::State::TimedOut)return failure("LS2 control deadline exceeded");
    return std::move(call.result);
}
}
