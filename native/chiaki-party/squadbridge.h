// SPDX-License-Identifier: AGPL-3.0-or-later
// squadbridge: a stable C ABI over chiaki-ng-core's PSN sign-in and party
// voice. Research prototype: not a Sony-sanctioned integration, not wired
// into the SquadDock GUI, and not for release until the project's release
// gate is satisfied.
//
// Threading: every sb_* function may be called from one thread at a time;
// the bridge serializes internally with a mutex. The status and playback
// callbacks may fire on bridge-owned threads at any time (including during
// sb_join). Callbacks must not call back into the bridge and must not block.
//
// State: everything is in-memory. No credentials, tokens or party state are
// written to disk; sb_close and process exit discard them. Sign-in takes an
// NPSSO value (playstation.net, Sign-in Security, Generate); the bridge
// never sees a Sony password.
#ifndef SQUADDOCK_SQUADBRIDGE_H
#define SQUADDOCK_SQUADBRIDGE_H

#include <stddef.h>

/* Symbol visibility: empty for the static library; dllexport/dllimport for
   the shared build on Windows. Define SQUADBRIDGE_SHARED and SQUADBRIDGE_BUILD
   (the CMake shared target does) when compiling or linking the DLL. */
#if defined(SQUADBRIDGE_SHARED) && (defined(_WIN32) || defined(__CYGWIN__))
#  ifdef SQUADBRIDGE_BUILD
#    define SQUADBRIDGE_API __declspec(dllexport)
#  else
#    define SQUADBRIDGE_API __declspec(dllimport)
#  endif
#else
#  define SQUADBRIDGE_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

/* Result codes. Non-negative is success. */
enum {
  SB_OK = 0,
  SB_ERR_NOT_OPEN = -1,          /* null bridge handle */
  SB_ERR_INTERNAL = -2,          /* unexpected internal failure */
  SB_ERR_INVALID_ARG = -3,       /* bad argument (empty NPSSO, wrong PCM size) */
  SB_ERR_NOT_SIGNED_IN = -4,     /* sign in first */
  SB_ERR_SIGN_IN_REJECTED = -5,  /* PSN rejected or requires verification */
  SB_ERR_SIGN_IN_FAILED = -6,    /* transport, rate limit, malformed, etc. */
  SB_ERR_PARTY_UNAVAILABLE = -7, /* party voice not built or platform lacks it */
  SB_ERR_INVALID_PARTY = -8,     /* empty or unusable party id */
  SB_ERR_JOIN_REFUSED = -9,      /* visit could not be established */
  SB_ERR_NOT_IN_PARTY = -10,     /* no active visit */
  SB_ERR_ALREADY_IN_PARTY = -11, /* leave before joining another party */
  SB_ERR_MIC_DISABLED = -12,     /* microphone not enabled or visit not live */
};

typedef struct SbBridge SbBridge;

/* status_json is UTF-8 and owned by the bridge: use it during the call,
   never free or retain it. samples is signed 16-bit PCM at 48 kHz, valid
   only during the call; copy what you need. Neither callback may re-enter
   the bridge. */
typedef void (*SbStatusFn)(const char* status_json, void* user);
typedef void (*SbPlaybackFn)(const short* samples, size_t count, void* user);

/* Opens a bridge. Either callback may be NULL. On failure returns NULL and,
   when err_out is not NULL, sets it to a static message explaining why
   (for example a build without an HTTP provider). */
SbBridge* SQUADBRIDGE_API sb_open(SbStatusFn on_status, SbPlaybackFn on_playback, void* user,
                  const char** err_out);
void SQUADBRIDGE_API sb_close(SbBridge* bridge);

/* Signs in with an NPSSO cookie value. Replaces any current sign-in. The
   value is held in memory only and is never logged. */
int SQUADBRIDGE_API sb_sign_in_npsso(SbBridge* bridge, const char* npsso);
void SQUADBRIDGE_API sb_sign_out(SbBridge* bridge);
/* 1 when a PSN account is signed in, else 0. */
int SQUADBRIDGE_API sb_is_signed_in(SbBridge* bridge);
/* 1 when party voice can be used with this build and platform, else 0. */
int SQUADBRIDGE_API sb_party_available(SbBridge* bridge);

/* party_id is the numeric party id string from the party invite.
   bridge_only != 0 restricts the visit to PlayStation's bridge relays and
   skips direct peer links. Joining starts the visit on a bridge thread;
   watch sb_status for stage changes. */
int SQUADBRIDGE_API sb_join(SbBridge* bridge, const char* party_id, int bridge_only);
int SQUADBRIDGE_API sb_leave(SbBridge* bridge);
/* Unmutes the microphone for the live visit. The bridge never captures
   audio itself: the host feeds it PCM with sb_send_microphone. */
int SQUADBRIDGE_API sb_enable_microphone(SbBridge* bridge);
int SQUADBRIDGE_API sb_mute(SbBridge* bridge);
/* count must be exactly 960 samples (20 ms at 48 kHz). Fails with
   SB_ERR_MIC_DISABLED while the visit is not live or the microphone is
   muted. */
int SQUADBRIDGE_API sb_send_microphone(SbBridge* bridge, const short* samples, size_t count);

/* JSON snapshot of the bridge state, stable keys, e.g.
   {"signed_in":false,"party":null,...}. Heap-allocated; free with
   sb_free_string. NULL on failure. */
char* SQUADBRIDGE_API sb_status_json(SbBridge* bridge);
void SQUADBRIDGE_API sb_free_string(char* text);

#ifdef __cplusplus
}
#endif
#endif /* SQUADDOCK_SQUADBRIDGE_H */