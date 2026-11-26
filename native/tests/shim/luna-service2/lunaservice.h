#pragma once
// Minimal Luna Service2 declaration shim for host lifecycle fixtures.
//
// The production transport resolves these symbols from the platform DSO at
// runtime, so only the declared types and signatures matter here. Signatures
// follow the shapes the production code actually uses; the fake runtime DSO in
// tests/fake_runtime implements them.
#include <glib.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct LSHandle LSHandle;
typedef struct LSMessage LSMessage;
typedef guint64 LSMessageToken;

#define LSMESSAGE_TOKEN_INVALID ((LSMessageToken)0)

typedef enum {
    LUNA_METHOD_FLAGS_NONE = 0,
} LSMethodFlags;

typedef bool (*LSMethodFunc)(LSHandle*, LSMessage*, void*);
typedef bool (*LSFilterFunc)(LSHandle*, LSMessage*, void*);

typedef struct {
    const char* message;
    const char* name;
    const char* file;
    const char* func;
    int line;
} LSError;

typedef struct {
    const char* name;
    LSMethodFunc function;
    LSMethodFlags flags;
} LSMethod;

gboolean LSErrorInit(LSError*);
gboolean LSErrorFree(LSError*);
gboolean LSRegister(const char* name, LSHandle** handle, LSError*);
gboolean LSUnregister(LSHandle* handle, LSError*);
gboolean LSRegisterCategory(LSHandle*, const char*, LSMethod*, void*, void*, LSError*);
gboolean LSCategorySetData(LSHandle*, const char*, void*, LSError*);
gboolean LSGmainContextAttach(LSHandle*, GMainContext*, LSError*);
const char* LSMessageGetSenderServiceName(LSMessage*);
const char* LSMessageGetPayload(LSMessage*);
gboolean LSMessageReply(LSHandle*, LSMessage*, const char*, LSError*);
LSMessage* LSMessageRef(LSMessage*);
LSMessage* LSMessageUnref(LSMessage*);
gboolean LSCallOneReply(LSHandle*, const char*, const char*, LSFilterFunc, void*, LSMessageToken*, LSError*);
gboolean LSCallCancel(LSHandle*, LSMessageToken, LSError*);

#ifdef __cplusplus
}
#endif
