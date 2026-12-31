// SPDX-License-Identifier: AGPL-3.0-or-later
#pragma once
// Internal C++ surface of squadbridge. Not a stable ABI; the supported
// interface is squadbridge.h. Used by squadbridge.cpp and the offline test.
#include "party_adapter.hpp"
#include "squadbridge.h"

#include <libchiaking/chiaki_ng.hpp>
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
#include <string>
#include <string_view>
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
std::string build_status_json(bool signed_in, bool microphone_enabled,
                              const std::optional<party::VoiceChatStatus>&
                                  status);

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

  // Friends and party management (chiaki-ng-core consoles/session-manager
  // APIs). Each blocks for its PSN round trips; the mutex serializes them
  // like every other call. friends_json returns the JSON array or an
  // SB_ERR_* code; start_party/invite_friends map to C result codes.
  std::expected<std::string, int> friends_json();
  int start_party(bool bridge_only);
  int invite_friends(std::string_view account_ids_csv);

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
};

}  // namespace squaddock