// SPDX-License-Identifier: AGPL-3.0-or-later
#pragma once

#include <libchiaking/party.hpp>
#include <cstdint>
#include <expected>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>

namespace squaddock {
namespace party = libchiaking::party;
namespace users = libchiaking::users;

// A real native bridge to an already-authorized upstream user. This does not
// sign in, store credentials, start parties or capture microphone audio.
// Calls must be serialized on a non-GUI control thread. The caller must keep
// the service, signed-in user and listener alive until after this adapter is
// destroyed; listener callbacks must not re-enter the adapter.
class PartyAdapter final {
 public:
  using Refusal = party::VoiceJoinRefusal;
  using JoinResult = std::expected<void, Refusal>;

  PartyAdapter(party::PartyVoice& service, users::PsUser* user,
               party::VoiceChatListener& listener) noexcept
      : service_(service), user_(user), listener_(listener) {}
  ~PartyAdapter() { leave(); }
  PartyAdapter(const PartyAdapter&) = delete;
  PartyAdapter& operator=(const PartyAdapter&) = delete;

  // bridge_only = true restricts the visit to PlayStation's bridge relays
  // and skips direct peer links; false allows both.
  [[nodiscard]] JoinResult join(std::string_view party_id,
                                bool bridge_only = true) {
    if (visit_) return std::unexpected(Refusal::internal);
    if (!user_ || user_->sign_in_state() != users::SignInState::signed_in)
      return std::unexpected(Refusal::signed_out);
    if (!service_.available()) return std::unexpected(Refusal::unavailable);
    if (party_id.empty()) return std::unexpected(Refusal::invalid_party);
    mic_enabled_ = false;
    auto result = service_.join(*user_, party_id, listener_,
                                party::VoiceChatOptions{.bridge_only = bridge_only});
    if (!result) return std::unexpected(result.error());
    if (!*result) return std::unexpected(Refusal::internal);
    visit_ = std::move(*result);
    visit_->set_microphone_muted(true);
    return {};
  }

  // Starts a new invite-only party and joins it as the visit. Mirrors
  // join(); the party's session id becomes visible through status().
  // party_id once PSN has created it.
  [[nodiscard]] JoinResult start_party(bool bridge_only = true) {
    if (visit_) return std::unexpected(Refusal::internal);
    if (!user_ || user_->sign_in_state() != users::SignInState::signed_in)
      return std::unexpected(Refusal::signed_out);
    if (!service_.available()) return std::unexpected(Refusal::unavailable);
    mic_enabled_ = false;
    auto result = service_.start_party(*user_, listener_,
                                       party::VoiceChatOptions{.bridge_only = bridge_only});
    if (!result) return std::unexpected(result.error());
    if (!*result) return std::unexpected(Refusal::internal);
    visit_ = std::move(*result);
    visit_->set_microphone_muted(true);
    return {};
  }

  // The party's session id while a visit is active; empty until PSN has
  // named it (a just-started party) or once the visit is gone.
  [[nodiscard]] std::string party_id() const {
    return visit_ ? visit_->status().party_id : std::string{};
  }

  [[nodiscard]] bool in_party() const noexcept {
    return static_cast<bool>(visit_);
  }
  [[nodiscard]] bool mic_enabled() const noexcept { return mic_enabled_; }

  [[nodiscard]] bool enable_microphone() {
    if (!visit_ || !user_ ||
        user_->sign_in_state() != users::SignInState::signed_in ||
        visit_->status().stage != party::VoiceChatStage::live) return false;
    visit_->set_microphone_muted(false);
    mic_enabled_ = true;
    return true;
  }
  void mute() {
    mic_enabled_ = false;
    if (visit_) visit_->set_microphone_muted(true);
  }
  [[nodiscard]] bool send_microphone(std::span<const std::int16_t> pcm) {
    if (!mic_enabled_ || !visit_ || !user_ ||
        user_->sign_in_state() != users::SignInState::signed_in ||
        pcm.size() != party::VoiceChat::samples_per_frame) return false;
    const auto state = visit_->status();
    if (state.stage != party::VoiceChatStage::live || state.microphone_muted)
      return false;
    return visit_->send_microphone(
        std::span<const std::int16_t, party::VoiceChat::samples_per_frame>{
            pcm.data(), party::VoiceChat::samples_per_frame});
  }
  [[nodiscard]] std::optional<party::VoiceChatStatus> status() const {
    if (!visit_) return std::nullopt;
    return visit_->status();
  }
  void leave() {
    mute();
    if (visit_) {
      visit_->leave();
      visit_.reset();  // Upstream destructor waits for the visit to finish.
    }
  }
 private:
  party::PartyVoice& service_;
  users::PsUser* user_;
  party::VoiceChatListener& listener_;
  std::unique_ptr<party::VoiceChat> visit_;
  bool mic_enabled_ = false;
};
}  // namespace squaddock
