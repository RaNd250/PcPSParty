// SPDX-License-Identifier: AGPL-3.0-or-later
#pragma once
// Internal C++ surface of squadbridge. Not a stable ABI; the supported
// interface is squadbridge.h. Used by squadbridge.cpp and the offline test.
#include "party_adapter.hpp"
#include "squadbridge.h"

#include <libchiaking/chiaki_ng.hpp>
#include <libchiaking/messages.hpp>
#include <libchiaking/platform/default_factory.hpp>
#include <libchiaking/testing/in_memory_console_store.hpp>
#include <libchiaking/testing/in_memory_credential_store.hpp>
#include <libchiaking/testing/in_memory_record_store.hpp>

#include <atomic>
#include <cstdint>
#include <expected>
#include <functional>
#include <memory>
#include <mutex>
#include <optional>
#include <span>
#include <set>
#include <utility>
#include <string>
#include <string_view>
#include <thread>
#include <vector>

namespace squaddock {

namespace cn = libchiaking;
namespace party = libchiaking::party;
namespace users = libchiaking::users;
namespace pf = libchiaking::platform;
namespace consoles = libchiaking::consoles;

struct BridgeCallbacks {
  std::function<void(const std::string& status_json)> on_status;
  std::function<void(std::span<const std::int16_t> playback)> on_playback;
};

// In-memory datacenter measurements: nothing is persisted (P1).
class EphemeralDatacenters final : public libchiaking::play::DatacenterStore {
 public:
  auto load(cn::catalog::ServiceGeneration)
      -> cn::Expected<std::vector<libchiaking::play::DatacenterMeasurement>,
                      Error> override {
    return std::vector<libchiaking::play::DatacenterMeasurement>{};
  }
  auto save(cn::catalog::ServiceGeneration,
            std::span<const libchiaking::play::DatacenterMeasurement>)
      -> cn::Expected<void, Error> override {
    return {};
  }
};

// Pure helpers, unit-tested offline without a platform or network.
std::string stage_name(party::VoiceChatStage stage);
std::string problem_name(party::VoiceChatProblem problem);
std::string escape_json(std::string_view text);
std::string build_chat_message_json(const cn::messages::ChatMessage& message);
std::string build_conversations_json(const std::vector<cn::messages::Conversation>& conversations);
std::string build_chat_thread_json(const cn::messages::ChatThread& thread);
// Public profile properties already cached on the currently connected PsUser.
struct CachedAccountIdentity {
  std::string online_id;
  std::optional<std::string> avatar_url;
};
std::string build_status_json(bool signed_in, bool microphone_enabled,
                              const std::optional<party::VoiceChatStatus>&
                                  status,
                              const std::optional<CachedAccountIdentity>&
                                  identity = std::nullopt);
// QR sign-in state snapshot (sb_qr_state_json). The step and failure names
// are stable keys; the code and URL are shown to the signer only.
std::string qr_step_name(users::QrSignInStep step);
std::string qr_failure_name(users::SignInErrorKind kind);
std::string build_qr_state_json(bool active,
                                const users::QrSignInState& state);

class Bridge final : public party::VoiceChatListener {
 public:
  // factory == nullptr opens the stock platform baked into the library,
  // which requires a build with curl (WebSocket support) and OpenSSL.
  // Otherwise the given factory's providers are used (tests inject fakes).
  static std::expected<std::unique_ptr<Bridge>, std::string>
  create(BridgeCallbacks callbacks, pf::PlatformFactory* factory = nullptr);
  ~Bridge() override;
  Bridge(const Bridge&) = delete;
  Bridge& operator=(const Bridge&) = delete;

  int sign_in_npsso(std::string_view npsso);
  void sign_out();
  bool is_signed_in() const;
  bool party_available();
  int join(std::string_view party_id, bool bridge_only);
  int leave();
  int enable_microphone();
  int mute();
  int send_microphone(std::span<const std::int16_t> pcm);
  std::string status_json() const;

  // Friends, invitations and party management (chiaki-ng-core
  // consoles/session-manager APIs). Each blocks for its PSN round trips;
  // the mutex serializes them like every other call. friends_json and
  // invitations_json return the JSON array or an SB_ERR_* code;
  // start_party/invite_friends map to C result codes.
  std::expected<std::string, int> friends_json();
  std::expected<std::string, int> invitations_json();
  std::expected<std::string, int> conversations_json();
  std::expected<std::string, int> messages_thread_json(std::string_view group,
      std::string_view thread, std::string_view before);
  std::expected<std::string, int> send_text_json(std::string_view group,
      std::string_view thread, std::string_view text);
  void messages_cancel();
  int start_party(bool bridge_only);
  int invite_friends(std::string_view account_ids_csv);

  // QR/code-approval sign-in (chiaki-ng-core sign_in_with_qr). The blocking
  // exchange runs on qr_thread_; qr_state_json returns snapshots for the
  // GUI to poll, and qr_sign_in_cancel asks the exchange to stop. A running
  // sign-in is also cancelled by sign_out and by a new sign_in_npsso.
  // accept_invitation accepts one listed invitation: "party" joins the
  // voice visit here (Bridge::join), "game" commands the account's cloud
  // console through PSN (KnownConsoles::join_in_cloud).
  int qr_sign_in_start(std::optional<std::string> device_name);
  void qr_sign_in_cancel();
  std::expected<std::string, int> qr_state_json();
  int accept_invitation(std::string_view kind, std::string_view session_id);

  // party::VoiceChatListener. Called on bridge threads; neither override
  // takes the mutex, and neither re-enters the adapter.
  void on_status(const party::VoiceChatStatus& status) override;
  void on_playback(std::span<const std::int16_t> samples) override;

 private:
  explicit Bridge(BridgeCallbacks callbacks)
      : callbacks_(std::move(callbacks)) {}

  // Locked. Builds the snapshot from current state.
  std::string status_json_locked() const;
  // Dispatches a status snapshot to the callback without holding the lock.
  void dispatch_status(const std::string& json) const;
  cn::ChiakiNg::Stores stores() noexcept;
  // Runs on qr_thread_: the blocking sign_in_with_qr exchange, its observer
  // snapshots and the final commit of the signed-in user. Never holds the
  // mutex across a PSN round trip; the destructor stops and joins it.
  void qr_worker(std::shared_ptr<pf::StopSource> stop,
                 users::QrSignInOptions options);

  using MessageOperation = std::function<std::expected<std::string, int>(
      cn::messages::Messages&, users::PsUser&, const pf::StopToken&)>;
  std::expected<std::string, int> message_operation(bool list,
      std::string_view group, std::string_view thread, const MessageOperation&);
  // Serialize only messaging, not voice capture/playback. Account changes
  // request cancellation and acquire the operation lock before replacing user.
  std::mutex messages_operation_mutex_;
  std::shared_ptr<pf::StopSource> messages_stop_; // guarded by mutex_
  std::set<std::pair<std::string, std::string>> message_conversations_; // same
  mutable std::mutex mutex_;
  BridgeCallbacks callbacks_;
  std::atomic<bool> microphone_enabled_{false};
  // Declaration order is construction order; destruction runs in reverse,
  // so the visit adapter and the library wiring are torn down before the
  // stores and threading they reference.
  pf::DefaultThreadingProvider threading_;
  cn::testing::InMemoryCredentialStore credentials_{threading_};
  cn::testing::InMemoryConsoleStore consoles_{threading_};
  cn::testing::InMemoryRecordStore records_{threading_};
  EphemeralDatacenters datacenters_;
  std::shared_ptr<users::PsUser> user_;
  std::optional<cn::ChiakiNg> chiaki_;
  std::unique_ptr<PartyAdapter> adapter_;
  // QR sign-in worker state. qr_active_ gates new starts; the worker holds
  // its own copy of the stop source. qr_last_state_ is guarded by mutex_
  // and keeps the wiping snapshots of the code and URL alive for polling.
  // Invariant: once the worker clears qr_active_ under the lock it never
  // takes the lock again, so a start that observes qr_active_ == false may
  // join the thread while holding the lock without deadlocking.
  std::thread qr_thread_;
  std::shared_ptr<pf::StopSource> qr_stop_;
  std::atomic<bool> qr_active_{false};
  std::optional<users::QrSignInState> qr_last_state_;
};

}  // namespace squaddock