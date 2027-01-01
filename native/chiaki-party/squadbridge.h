// SPDX-License-Identifier: AGPL-3.0-or-later
// squadbridge: a stable C ABI over chiaki-ng-core's PSN sign-in, party
// voice, friends and party-management APIs, consumed by the SquadDock GUI
// through pcpsparty/squadbridge.py. Research prototype: not a Sony-
// sanctioned integration, and not for release until the project's release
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
  SB_ERR_PSN_FAILED = -13,       /* PSN did not answer or refused the call */
  SB_ERR_BUSY = -14,             /* a QR sign-in is already running */
  SB_ERR_CONSOLE_UNAVAILABLE = -15, /* no PS5 console available for the join */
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

/* QR/code-approval sign-in (chiaki-ng-core's sign_in_with_qr): the user
   approves a six-digit code on their phone; no password or NPSSO is needed.
   sb_qr_sign_in_start runs the blocking exchange on a bridge worker thread
   and returns at once; SB_ERR_BUSY when a QR sign-in is already running.
   device_name is optional (NULL keeps the library default); an empty or
   otherwise unusable name fails with SB_ERR_INVALID_ARG before anything is
   sent. Starting does not disturb a current sign-in: another account is
   replaced only if the QR sign-in succeeds, and sb_sign_out or a new
   sb_sign_in_npsso cancels a running QR sign-in. sb_qr_sign_in_cancel asks
   a running sign-in to stop; it is idempotent and does nothing when none
   runs. Track progress with sb_qr_state_json; the exchange ends there as
   "step":"signed_in" or "step":"failed". */
int SQUADBRIDGE_API sb_qr_sign_in_start(SbBridge* bridge,
                                        const char* device_name);
void SQUADBRIDGE_API sb_qr_sign_in_cancel(SbBridge* bridge);

/* JSON snapshot of the QR sign-in state; same threading and error policy
   as sb_friends_json. On SB_OK, *json_out is a heap-allocated JSON object
   (free with sb_free_string), stable keys:
   {"active":true|false,"attempt":<n, counted from 1 per code>,
    "step":"preparing"|"awaiting_approval"|"signing_in"|"signed_in"|"failed",
    "user_code":"<six digits or empty>","approval_url":"<url or empty>",
    "expires_at":<epoch milliseconds or 0>,"failure":"<kind or null>"}
   "active" is false when no exchange is running and the remaining fields
   hold the last snapshot (defaults when none ever ran). The user code and
   approval URL are secrets meant for the person signing in only: show them
   to that person, never log or persist them. */
int SQUADBRIDGE_API sb_qr_state_json(SbBridge* bridge, char** json_out,
                                     const char** err_out);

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
   {"signed_in":false,"party":null,...}. An optional "identity" object
   in mutex-protected snapshots contains the current connected user's
   cached public online_id and avatar_url (string or null); no new lookup.
   Callback snapshots/older builds may omit identity. Display in memory
   only; never log or persist. Heap-allocated; free with sb_free_string.
   NULL on failure. */
char* SQUADBRIDGE_API sb_status_json(SbBridge* bridge);
void SQUADBRIDGE_API sb_free_string(char* text);

/* Friends and party creation/invitations (chiaki-ng-core's consoles and
   session-manager APIs). Each call blocks for its PSN round trips: run them
   on a worker thread, never on the GUI thread. Research features: friend
   data is personal information, held in memory only, never logged or
   persisted.

   Returns an SB_ERR_* result code. On SB_OK, *json_out is set to a
   heap-allocated JSON array (free with sb_free_string), online friends
   first, stable keys:
   [{"account_id":"<decimal>","online_id":"<name>","online":true,
     "playing":"<title or empty>"}]
   On failure *json_out is NULL and, when err_out is not NULL, it is set to
   a static message explaining why (the same policy as sb_open's err_out). */
int SQUADBRIDGE_API sb_friends_json(SbBridge* bridge, char** json_out,
                                    const char** err_out);

/* Lists the incoming invitations (game sessions and parties) the signed-in
   account received from PSN. Same threading and error policy as
   sb_friends_json. On SB_OK, *json_out is a heap-allocated JSON array
   (free with sb_free_string), stable keys:
   [{"kind":"game"|"party","session_id":"<id>","inviter":"<name or empty>",
     "session_name":"<name or empty>","sent":<epoch milliseconds>,
     "players":<n>,"max_players":<n, 0 when unknown>,"unread":true|false,
     "joining":"joinable"|"already_joined"|"full"|"cannot_join"}] */
int SQUADBRIDGE_API sb_invitations_json(SbBridge* bridge, char** json_out,
                                        const char** err_out);

/* The signed-in account's existing message conversations. These are PSN
   text groups/direct threads, not voice session IDs. No create-group API.
   Calls are synchronous: use a foreground worker and cancel when leaving
   the view or account. Cancel and wait for outstanding calls before sb_close.
   Responses are sensitive, ephemeral and must not be
   logged or persisted. On success free JSON with sb_free_string.
   IDs must be selected from a successful conversations result for the
   current sign-in. before may be an empty string (newest page).
   A failed/cancelled send might have reached PSN; never replay it automatically. */
int SQUADBRIDGE_API sb_conversations_json(SbBridge*, char**, const char**);
int SQUADBRIDGE_API sb_messages_thread_json(SbBridge*, const char* group_id,
    const char* thread_id, const char* before, char**, const char**);
int SQUADBRIDGE_API sb_send_text_json(SbBridge*, const char* group_id,
    const char* thread_id, const char* text, char**, const char**);
void SQUADBRIDGE_API sb_messages_cancel(SbBridge*);

/* Accepts one of the incoming invitations sb_invitations_json listed.
   kind is "game" or "party" and session_id that invitation's session id.
   "party" joins the party's voice chat here — the same visit sb_join
   starts (SB_ERR_ALREADY_IN_PARTY while another visit is active,
   SB_ERR_PARTY_UNAVAILABLE when this build lacks party voice). "game"
   commands the account's PS5 cloud console to join the session through
   PSN and blocks until the console reports back: up to about a minute to
   find a cloud console plus ten seconds for the join command. Run either
   on a worker thread; both block for PSN round trips. Failures:
   SB_ERR_CONSOLE_UNAVAILABLE when no console can take the command,
   SB_ERR_JOIN_REFUSED when PSN or the console refuses, SB_ERR_INVALID_PARTY
   when the session is gone, full or otherwise unjoinable, SB_ERR_PSN_FAILED
   on timeout or transport failure. */
int SQUADBRIDGE_API sb_accept_invitation(SbBridge* bridge, const char* kind,
                                         const char* session_id);

/* Starts a new invite-only party with the signed-in user as its first
   member and voice chat on, and joins it as the active visit. The party's
   session id arrives through sb_status once PSN has created it
   (party.party_id); friends are invited to it with sb_invite_friends.
   Refuses with SB_ERR_ALREADY_IN_PARTY while a visit is active. */
int SQUADBRIDGE_API sb_start_party(SbBridge* bridge, int bridge_only);

/* Invites friends to the party the bridge is currently in (the one
   sb_join or sb_start_party established). account_ids_csv is a comma-
   separated list of decimal account ids as returned by sb_friends_json;
   empty entries are ignored, any other malformed entry fails the whole
   call with SB_ERR_INVALID_ARG. SB_ERR_NOT_IN_PARTY when no visit is
   active or PSN has not named the party yet. */
int SQUADBRIDGE_API sb_invite_friends(SbBridge* bridge, const char* account_ids_csv);

#ifdef __cplusplus
}
#endif
#endif /* SQUADDOCK_SQUADBRIDGE_H */