// SPDX-License-Identifier: AGPL-3.0-or-later
#include "bridge_internal.hpp"

#include <chrono>
#include <condition_variable>
#include <cstdlib>
#include <cstring>
#include <random>
#include <string>
#include <utility>

namespace squaddock {
namespace {

constexpr char kHex[] = "0123456789abcdef";

// A random device id with chiaki-ng's standard prefix: it identifies this
// bridge installation to PSN and is not a secret. 16 random bytes become
// the 32 hex digits that follow the 16-digit prefix (48 total).
std::optional<users::DeviceId> make_device_id() {
  std::random_device random;
  constexpr std::size_t random_bytes =
      (users::DeviceId::length - users::DeviceId::prefix.size()) / 2;
  std::string text{users::DeviceId::prefix};
  text.reserve(users::DeviceId::length);
  for (std::size_t i = 0; i < random_bytes; ++i) {
    const auto byte = static_cast<std::uint8_t>(random() & 0xFFu);
    text += kHex[byte >> 4];
    text += kHex[byte & 0x0Fu];
  }
  return users::DeviceId::parse(text);
}

// A random UUIDv4-shaped correlation id for the sign-in request.
std::string make_correlation_id() {
  std::random_device random;
  std::string id;
  id.reserve(36);
  for (int i = 0; i < 36; ++i) {
    if (i == 8 || i == 13 || i == 18 || i == 23) {
      id += '-';
      continue;
    }
    auto nibble = static_cast<std::uint8_t>(random() & 0xFu);
    if (i == 14) nibble = static_cast<std::uint8_t>((nibble & 0x3u) | 0x8u);
    if (i == 19) nibble = 4;
    id += kHex[nibble];
  }
  return id;
}

int map_sign_in_error(users::SignInErrorKind kind) {
  switch (kind) {
    case users::SignInErrorKind::rejected:
    case users::SignInErrorKind::declined:
    case users::SignInErrorKind::verification_required:
      return SB_ERR_SIGN_IN_REJECTED;
    default:
      // transport, rate_limited, unavailable, malformed, expired,
      // invalid_request, cancelled, layout_changed: one opaque code; the
      // cause string from PSN is never surfaced or logged.
      return SB_ERR_SIGN_IN_FAILED;
  }
}

const char* bool_json(bool value) { return value ? "true" : "false"; }

// Maps a consoles/session-manager failure onto the C result codes. The
// sign-in-shaped reasons ask for a new sign-in; everything else is one
// opaque "PSN did not answer" code — PSN's cause strings are never
// surfaced or logged.
int map_unanswered(const users::Unanswered& failure) {
  switch (failure.reason) {
    case users::Unanswered::Reason::signed_out:
    case users::Unanswered::Reason::sign_in_expired:
    case users::Unanswered::Reason::store_access_lapsed:
      return SB_ERR_NOT_SIGNED_IN;
    default:
      // cancelled, rate_limited, unavailable, rejected, malformed,
      // remote_play_access_missing, old_service_refused: one opaque code.
      return SB_ERR_PSN_FAILED;
  }
}

// Maps an invitation join failure onto the C result codes. The session's
// own state (gone, full, unjoinable) reads as an unusable party; a missing
// console gets its own code; everything PSN-side stays opaque.
int map_invitation_join_failure(
    const consoles::InvitationJoinFailure& failure) {
  using Reason = consoles::InvitationJoinFailure::Reason;
  switch (failure.reason) {
    case Reason::no_cloud_console:
    case Reason::console_unavailable:
      return SB_ERR_CONSOLE_UNAVAILABLE;
    case Reason::already_joined:
      return SB_ERR_ALREADY_IN_PARTY;
    case Reason::full:
    case Reason::cannot_join:
    case Reason::session_ended:
    case Reason::invalid_session:
      return SB_ERR_INVALID_PARTY;
    case Reason::refused:
      return SB_ERR_JOIN_REFUSED;
    case Reason::failed:
    case Reason::timed_out:
      return SB_ERR_PSN_FAILED;
    case Reason::cancelled:
      // Nothing through this ABI cancels a join; only an internal fault.
      return SB_ERR_INTERNAL;
    case Reason::unanswered:
      return failure.unanswered ? map_unanswered(*failure.unanswered)
                                : SB_ERR_PSN_FAILED;
  }
  return SB_ERR_PSN_FAILED;
}

}  // namespace

std::string stage_name(party::VoiceChatStage stage) {
  switch (stage) {
    case party::VoiceChatStage::joining:
      return "joining";
    case party::VoiceChatStage::connecting:
      return "connecting";
    case party::VoiceChatStage::live:
      return "live";
    case party::VoiceChatStage::leaving:
      return "leaving";
    case party::VoiceChatStage::left:
      return "left";
    case party::VoiceChatStage::failed:
      return "failed";
  }
  return "failed";
}

std::string problem_name(party::VoiceChatProblem problem) {
  switch (problem) {
    case party::VoiceChatProblem::join_refused:
      return "join_refused";
    case party::VoiceChatProblem::start_refused:
      return "start_refused";
    case party::VoiceChatProblem::party_unreadable:
      return "party_unreadable";
    case party::VoiceChatProblem::bridge_refused:
      return "bridge_refused";
    case party::VoiceChatProblem::connection_failed:
      return "connection_failed";
    case party::VoiceChatProblem::connection_lost:
      return "connection_lost";
    case party::VoiceChatProblem::timeout:
      return "timeout";
    case party::VoiceChatProblem::party_ended:
      return "party_ended";
    case party::VoiceChatProblem::removed:
      return "removed";
    case party::VoiceChatProblem::leave_incomplete:
      return "leave_incomplete";
  }
  return "failed";
}

std::string escape_json(std::string_view text) {
  std::string out;
  out.reserve(text.size());
  for (const char c : text) {
    switch (c) {
      case '"':
        out += "\\\"";
        break;
      case '\\':
        out += "\\\\";
        break;
      case '\b':
        out += "\\b";
        break;
      case '\f':
        out += "\\f";
        break;
      case '\n':
        out += "\\n";
        break;
      case '\r':
        out += "\\r";
        break;
      case '\t':
        out += "\\t";
        break;
      default: {
        const auto byte = static_cast<unsigned char>(c);
        if (byte < 0x20u) {
          out += "\\u00";
          out += kHex[byte >> 4];
          out += kHex[byte & 0x0Fu];
        } else {
          // Passed through verbatim; PSN online ids are valid UTF-8.
          out += c;
        }
      }
    }
  }
  return out;
}

std::string build_chat_message_json(const cn::messages::ChatMessage& m) {
  const auto q = [](std::string_view s) { return "\"" + escape_json(s) + "\""; };
  const bool text = m.kind == cn::messages::ChatMessage::Kind::text;
  return "{\"id\":" + q(m.id) + ",\"kind\":" + q(text ? "text" : "other") +
      ",\"text\":" + q(text ? m.text : "") + ",\"sender\":" + q(m.sender) +
      ",\"sender_account_id\":" + q(m.sender_account_id) +
      ",\"from_user\":" + bool_json(m.from_user) +
      ",\"sent_at_ms\":" + std::to_string(m.sent.time_since_epoch().count()) + "}";
}

std::string build_conversations_json(const std::vector<cn::messages::Conversation>& conversations) {
  const auto q = [](std::string_view s) { return "\"" + escape_json(s) + "\""; };
  std::string json = "[";
  bool first = true;
  for (const auto& c : conversations) {
    if (c.group_id.empty() || c.thread_id.empty()) continue;
    if (!first) json += ',';
    first = false;
    json += "{\"group_id\":" + q(c.group_id) + ",\"thread_id\":" + q(c.thread_id) +
        ",\"group\":" + bool_json(c.group) + ",\"name\":" + q(c.name) + ",\"members\":[";
    bool first_member = true;
    for (const auto& m : c.members) {
      if (!first_member) json += ',';
      first_member = false;
      json += "{\"account_id\":" + q(m.account_id) + ",\"online_id\":" + q(m.online_id) + "}";
    }
    json += "],\"latest\":" + (c.latest ? build_chat_message_json(*c.latest) : "null") +
        ",\"updated_at_ms\":" + std::to_string(c.updated.time_since_epoch().count()) +
        ",\"unread\":" + bool_json(c.unread) + ",\"favorite\":" + bool_json(c.favorite) + "}";
  }
  return json + "]";
}
std::string build_chat_thread_json(const cn::messages::ChatThread& thread) {
  std::string json = "{\"messages\":[";
  bool first = true;
  for (const auto& m : thread.messages) {
    if (!first) json += ',';
    first = false;
    json += build_chat_message_json(m);
  }
  json += "],\"complete\":";
  json += bool_json(thread.complete);
  return json + "}";
}

std::string build_status_json(bool signed_in, bool microphone_enabled,
                              const std::optional<party::VoiceChatStatus>&
                                  status,
                              const std::optional<CachedAccountIdentity>& identity) {
  std::string json = "{\"signed_in\":";
  json += bool_json(signed_in);
  json += ",\"microphone_enabled\":";
  json += bool_json(microphone_enabled);
  if (signed_in && identity && !identity->online_id.empty()) {
    json += ",\"identity\":{\"online_id\":\"";
    json += escape_json(identity->online_id);
    json += "\",\"avatar_url\":";
    if (identity->avatar_url) {
      json += '\"';
      json += escape_json(*identity->avatar_url);
      json += '\"';
    } else {
      json += "null";
    }
    json += '}';
  }
  json += ",\"party\":";
  if (!status) {
    json += "null}";
    return json;
  }
  json += "{\"stage\":\"";
  json += stage_name(status->stage);
  json += "\",\"party_id\":\"";
  json += escape_json(status->party_id);
  json += "\",\"microphone_muted\":";
  json += bool_json(status->microphone_muted);
  json += ",\"problem\":";
  if (status->problem) {
    json += "\"";
    json += problem_name(*status->problem);
    json += "\"";
  } else {
    json += "null";
  }
  json += ",\"members\":[";
  bool first = true;
  for (const auto& member : status->members) {
    if (!first) json += ',';
    first = false;
    json += "{\"account_id\":\"";
    json += std::to_string(member.account_id);
    json += "\",\"online_id\":\"";
    json += escape_json(member.online_id);
    json += "\",\"you\":";
    json += bool_json(member.you);
    json += ",\"talking\":";
    json += bool_json(member.talking);
    json += ",\"muted\":";
    json += bool_json(member.muted);
    json += "}";
  }
  json += "]}}";
  return json;
}

std::string qr_step_name(users::QrSignInStep step) {
  switch (step) {
    case users::QrSignInStep::preparing:
      return "preparing";
    case users::QrSignInStep::awaiting_approval:
      return "awaiting_approval";
    case users::QrSignInStep::signing_in:
      return "signing_in";
    case users::QrSignInStep::signed_in:
      return "signed_in";
    case users::QrSignInStep::failed:
      return "failed";
  }
  return "failed";
}

std::string qr_failure_name(users::SignInErrorKind kind) {
  switch (kind) {
    case users::SignInErrorKind::invalid_request:
      return "invalid_request";
    case users::SignInErrorKind::cancelled:
      return "cancelled";
    case users::SignInErrorKind::transport:
      return "transport";
    case users::SignInErrorKind::rejected:
      return "rejected";
    case users::SignInErrorKind::rate_limited:
      return "rate_limited";
    case users::SignInErrorKind::unavailable:
      return "unavailable";
    case users::SignInErrorKind::malformed:
      return "malformed";
    case users::SignInErrorKind::declined:
      return "declined";
    case users::SignInErrorKind::verification_required:
      return "verification_required";
    case users::SignInErrorKind::expired:
      return "expired";
    case users::SignInErrorKind::layout_changed:
      return "layout_changed";
  }
  return "failed";
}

std::string build_qr_state_json(bool active,
                                const users::QrSignInState& state) {
  std::string json = "{\"active\":";
  json += bool_json(active);
  json += ",\"attempt\":";
  json += std::to_string(state.attempt());
  json += ",\"step\":\"";
  json += qr_step_name(state.step());
  json += "\",\"user_code\":\"";
  json += escape_json(state.user_code());
  json += "\",\"approval_url\":\"";
  json += escape_json(state.approval_url());
  json += "\",\"expires_at\":";
  if (state.expires_at()) {
    json += std::to_string(
        std::chrono::duration_cast<std::chrono::milliseconds>(
            state.expires_at()->time_since_epoch())
            .count());
  } else {
    json += "0";
  }
  json += ",\"failure\":";
  if (state.failure()) {
    json += "\"";
    json += qr_failure_name(*state.failure());
    json += "\"";
  } else {
    json += "null";
  }
  json += "}";
  return json;
}

cn::ChiakiNg::Stores Bridge::stores() noexcept {
  return cn::ChiakiNg::Stores{credentials_, consoles_, datacenters_, nullptr,
                              records_};
}

auto Bridge::create(BridgeCallbacks callbacks, pf::PlatformFactory* factory)
    -> std::expected<std::unique_ptr<Bridge>, std::string> {
  auto bridge = std::unique_ptr<Bridge>(new Bridge(std::move(callbacks)));
  const auto opened =
      factory != nullptr ? cn::ChiakiNg::open(*factory, bridge->stores())
                          : cn::ChiakiNg::open(bridge->stores());
  if (!opened) {
    return std::unexpected(
        opened.error() == cn::ChiakiNg::Missing::http
            ? "chiaki-ng-core build lacks an HTTP provider; curl with "
              "WebSocket support is required (see native/chiaki-party/README.md)"
            : "chiaki-ng-core build lacks a crypto provider; OpenSSL or "
              "BoringSSL is required (see native/chiaki-party/README.md)");
  }
  bridge->chiaki_.emplace(std::move(*opened));
  return bridge;
}

Bridge::~Bridge() {
  // Body runs before members are destroyed (reverse declaration order):
  // stop and join the QR worker first so it never touches a half-destroyed
  // bridge, then leave the visit, then wipe the sign-in while the wiring
  // lives. The worker sees the stop before committing, so it leaves any
  // current sign-in alone.
  {
    std::lock_guard lock{mutex_};
    if (qr_active_.load() && qr_stop_) qr_stop_->request_stop();
  }
  if (qr_thread_.joinable()) qr_thread_.join();
  if (adapter_) adapter_->leave();
  if (chiaki_ && user_)
    (void)chiaki_->users().sign_out(user_->account_id());
}

int Bridge::sign_in_npsso(std::string_view npsso) {
  messages_cancel();
  std::lock_guard messages_lock{messages_operation_mutex_};
  std::string snapshot;
  {
    std::lock_guard lock{mutex_};
    if (!chiaki_) return SB_ERR_NOT_OPEN;
    if (npsso.empty() || npsso.size() > users::NpssoKind::maximum_bytes)
      return SB_ERR_INVALID_ARG;
    // A new sign-in replaces a running QR exchange too; the worker sees the
    // stop before committing, so it cannot resurrect the old attempt.
    if (qr_active_.load() && qr_stop_) qr_stop_->request_stop();
    message_conversations_.clear();
    if (user_) {
      // A new sign-in replaces the previous one, predictably.
      if (adapter_) adapter_->leave();
      adapter_.reset();
      (void)chiaki_->users().sign_out(user_->account_id());
      user_.reset();
      microphone_enabled_.store(false);
    }
    const auto device = make_device_id();
    if (!device) return SB_ERR_INTERNAL;
    const users::Npsso credential{npsso};
    const auto result = chiaki_->users().sign_in(credential, *device,
                                                 make_correlation_id());
    if (!result) return map_sign_in_error(result.error().kind());
    user_ = *result;
    adapter_ =
        std::make_unique<PartyAdapter>(chiaki_->party_voice(), user_.get(), *this);
    snapshot = status_json_locked();
  }
  dispatch_status(snapshot);
  return SB_OK;
}

void Bridge::sign_out() {
  messages_cancel();
  std::lock_guard messages_lock{messages_operation_mutex_};
  std::string snapshot;
  {
    std::lock_guard lock{mutex_};
    if (!chiaki_) return;
    // Signing out also cancels a running QR exchange; the worker checks the
    // stop before committing, so it cannot sign anyone back in.
    if (qr_active_.load() && qr_stop_) qr_stop_->request_stop();
    if (adapter_) {
      adapter_->leave();
      adapter_.reset();
    }
    microphone_enabled_.store(false);
    message_conversations_.clear();
    if (user_) {
      (void)chiaki_->users().sign_out(user_->account_id());
      user_.reset();
    }
    snapshot = status_json_locked();
  }
  dispatch_status(snapshot);
}

bool Bridge::is_signed_in() const {
  std::lock_guard lock{mutex_};
  return user_ != nullptr;
}

bool Bridge::party_available() {
  std::lock_guard lock{mutex_};
  return chiaki_ && chiaki_->party_voice().available();
}

int Bridge::join(std::string_view party_id, bool bridge_only) {
  std::string snapshot;
  int code;
  {
    std::lock_guard lock{mutex_};
    if (!chiaki_) return SB_ERR_NOT_OPEN;
    if (!user_) return SB_ERR_NOT_SIGNED_IN;
    if (adapter_->in_party()) return SB_ERR_ALREADY_IN_PARTY;
    if (!chiaki_->party_voice().available()) return SB_ERR_PARTY_UNAVAILABLE;
    if (party_id.empty()) return SB_ERR_INVALID_PARTY;
    const auto result = adapter_->join(party_id, bridge_only);
    if (!result) {
      switch (result.error()) {
        case party::VoiceJoinRefusal::signed_out:
          code = SB_ERR_NOT_SIGNED_IN;
          break;
        case party::VoiceJoinRefusal::unavailable:
          code = SB_ERR_PARTY_UNAVAILABLE;
          break;
        case party::VoiceJoinRefusal::invalid_party:
          code = SB_ERR_INVALID_PARTY;
          break;
        case party::VoiceJoinRefusal::internal:
        default:
          code = SB_ERR_JOIN_REFUSED;
          break;
      }
      return code;
    }
    snapshot = status_json_locked();
    code = SB_OK;
  }
  dispatch_status(snapshot);
  return code;
}

int Bridge::leave() {
  std::string snapshot;
  {
    std::lock_guard lock{mutex_};
    if (!chiaki_) return SB_ERR_NOT_OPEN;
    if (!adapter_ || !adapter_->in_party()) return SB_ERR_NOT_IN_PARTY;
    adapter_->leave();
    microphone_enabled_.store(false);
    snapshot = status_json_locked();
  }
  dispatch_status(snapshot);
  return SB_OK;
}

int Bridge::enable_microphone() {
  std::string snapshot;
  {
    std::lock_guard lock{mutex_};
    if (!chiaki_) return SB_ERR_NOT_OPEN;
    if (!user_) return SB_ERR_NOT_SIGNED_IN;
    if (!adapter_ || !adapter_->in_party()) return SB_ERR_NOT_IN_PARTY;
    if (!adapter_->enable_microphone()) return SB_ERR_MIC_DISABLED;
    microphone_enabled_.store(true);
    snapshot = status_json_locked();
  }
  dispatch_status(snapshot);
  return SB_OK;
}

int Bridge::mute() {
  std::string snapshot;
  {
    std::lock_guard lock{mutex_};
    if (!chiaki_) return SB_ERR_NOT_OPEN;
    if (adapter_) adapter_->mute();
    microphone_enabled_.store(false);
    snapshot = status_json_locked();
  }
  dispatch_status(snapshot);
  return SB_OK;
}

int Bridge::send_microphone(std::span<const std::int16_t> pcm) {
  std::lock_guard lock{mutex_};
  if (!chiaki_) return SB_ERR_NOT_OPEN;
  if (!user_) return SB_ERR_NOT_SIGNED_IN;
  if (!adapter_ || !adapter_->in_party()) return SB_ERR_NOT_IN_PARTY;
  if (pcm.data() == nullptr || pcm.size() != party::VoiceChat::samples_per_frame)
    return SB_ERR_INVALID_ARG;
  if (!microphone_enabled_.load() || !adapter_->send_microphone(pcm))
    return SB_ERR_MIC_DISABLED;
  return SB_OK;
}

std::string Bridge::status_json() const {
  std::lock_guard lock{mutex_};
  return status_json_locked();
}

std::string Bridge::status_json_locked() const {
  // The caller holds mutex_. Unlike the callback thread, we can safely
  // dereference the current user. These documented accessors return only
  // the existing online id and last cached avatar; no profile/network call.
  std::optional<CachedAccountIdentity> identity;
  if (user_) {
    identity = CachedAccountIdentity{user_->online_id(), std::nullopt};
    try {
      identity->avatar_url = user_->avatar_url();
    } catch (...) {
      // Avatar is optional; do not make a status snapshot/party action fail.
    }
  }
  return build_status_json(user_ != nullptr, microphone_enabled_.load(),
                           adapter_ ? adapter_->status()
                                    : std::optional<party::VoiceChatStatus>{},
                           identity);
}

std::expected<std::string, int> Bridge::friends_json() {
  std::lock_guard lock{mutex_};
  if (!chiaki_) return std::unexpected(SB_ERR_NOT_OPEN);
  if (!user_) return std::unexpected(SB_ERR_NOT_SIGNED_IN);
  const auto stop = threading_.create_stop_source();
  if (!stop) return std::unexpected(SB_ERR_INTERNAL);
  const auto result = chiaki_->consoles().friends(*user_, stop.value()->token());
  if (!result) return std::unexpected(map_unanswered(result.error()));
  std::string json = "[";
  bool first = true;
  for (const auto& f : *result) {
    if (!first) json += ',';
    first = false;
    json += "{\"account_id\":\"";
    json += f.account_id.decimal();
    json += "\",\"online_id\":\"";
    json += escape_json(f.online_id);
    json += "\",\"online\":";
    json += bool_json(f.online);
    json += ",\"playing\":\"";
    json += escape_json(f.playing);
    json += "\",\"avatar_url\":\"";
    json += escape_json(f.avatar_url);
    json += "\"}";
  }
  json += "]";
  return json;
}

void Bridge::messages_cancel() {
  std::lock_guard lock{mutex_};
  if (messages_stop_) messages_stop_->request_stop();
}
std::expected<std::string, int> Bridge::message_operation(bool list,
    std::string_view group, std::string_view thread, const MessageOperation& action) {
  std::unique_lock operation_lock{messages_operation_mutex_, std::try_to_lock};
  if (!operation_lock.owns_lock()) return std::unexpected(SB_ERR_BUSY);
  std::shared_ptr<users::PsUser> current;
  std::shared_ptr<pf::StopSource> stop;
  {
    std::lock_guard lock{mutex_};
    if (!chiaki_) return std::unexpected(SB_ERR_NOT_OPEN);
    if (!user_) return std::unexpected(SB_ERR_NOT_SIGNED_IN);
    if (!list && !message_conversations_.contains({std::string(group), std::string(thread)}))
      return std::unexpected(SB_ERR_INVALID_ARG);
    current = user_;
    stop = std::make_shared<pf::StopSource>();
    messages_stop_ = stop;
  }
  auto reset = [this, &stop] {
    std::lock_guard lock{mutex_};
    if (messages_stop_ == stop) messages_stop_.reset();
  };
  try {
    // Limit a request to a single foreground operation: the documented
    // service observes cancellation. The voice mutex is not held here.
    std::jthread deadline([stop](std::stop_token done) {
      std::mutex mutex;
      std::condition_variable_any cv;
      std::unique_lock lock{mutex};
      (void)cv.wait_for(lock, done, std::chrono::seconds(20), [] { return false; });
      if (!done.stop_requested()) stop->request_stop();
    });
    auto result = action(chiaki_->messages(), *current, stop->token());
    deadline.request_stop();
    reset();
    return result;
  } catch (...) {
    reset();
    return std::unexpected(SB_ERR_INTERNAL);
  }
}
std::expected<std::string, int> Bridge::conversations_json() {
  return message_operation(true, {}, {}, [this](auto& api, auto& user, const auto& stop) -> std::expected<std::string, int> {
    auto result = api.conversations(user, stop);
    if (!result) return std::unexpected(map_unanswered(result.error()));
    auto json = build_conversations_json(*result);
    std::set<std::pair<std::string, std::string>> allowed;
    for (const auto& c : *result)
      if (!c.group_id.empty() && !c.thread_id.empty()) allowed.emplace(c.group_id, c.thread_id);
    {
      std::lock_guard lock{mutex_};
      message_conversations_ = std::move(allowed);
    }
    return json;
  });
}
std::expected<std::string, int> Bridge::messages_thread_json(std::string_view group, std::string_view thread, std::string_view before) {
  // IDs are opaque and only from this user's returned list; reject unbounded
  // caller data before making a request.
  if (group.empty() || thread.empty() || group.size() > 1024 || thread.size() > 1024 || before.size() > 1024)
    return std::unexpected(SB_ERR_INVALID_ARG);
  return message_operation(false, group, thread, [&](auto& api, auto& user, const auto& stop) -> std::expected<std::string, int> {
    auto result = api.thread(user, group, thread, before, stop);
    if (!result) return std::unexpected(map_unanswered(result.error()));
    return build_chat_thread_json(*result);
  });
}
std::expected<std::string, int> Bridge::send_text_json(std::string_view group, std::string_view thread, std::string_view text) {
  // Upstream validates UTF-8/trim/512 UTF-16 code units. This bound also
  // limits size passed through this bridge before validation.
  if (group.empty() || thread.empty() || text.empty() || group.size() > 1024 ||
      thread.size() > 1024 || text.size() > cn::messages::Messages::longest_text * 4)
    return std::unexpected(SB_ERR_INVALID_ARG);
  return message_operation(false, group, thread, [&](auto& api, auto& user, const auto& stop) -> std::expected<std::string, int> {
    auto result = api.send(user, group, thread, text, stop); // exactly one service invocation
    if (!result) return std::unexpected(map_unanswered(result.error()));
    return build_chat_message_json(*result);
  });
}

std::expected<std::string, int> Bridge::invitations_json() {
  std::lock_guard lock{mutex_};
  if (!chiaki_) return std::unexpected(SB_ERR_NOT_OPEN);
  if (!user_) return std::unexpected(SB_ERR_NOT_SIGNED_IN);
  const auto stop = threading_.create_stop_source();
  if (!stop) return std::unexpected(SB_ERR_INTERNAL);
  const auto result =
      chiaki_->consoles().game_invitations(*user_, stop.value()->token());
  if (!result) return std::unexpected(map_unanswered(result.error()));
  std::string json = "[";
  bool first = true;
  for (const auto& invitation : *result) {
    if (!first) json += ',';
    first = false;
    const auto sent_ms =
        std::chrono::duration_cast<std::chrono::milliseconds>(
            invitation.sent.time_since_epoch())
            .count();
    json += "{\"kind\":\"";
    json += invitation.kind == consoles::GameInvitation::Kind::party
                ? "party"
                : "game";
    json += "\",\"session_id\":\"";
    json += escape_json(invitation.session_id);
    json += "\",\"inviter\":\"";
    json += escape_json(invitation.inviter);
    json += "\",\"session_name\":\"";
    json += escape_json(invitation.session_name);
    json += "\",\"sent\":";
    json += std::to_string(sent_ms);
    json += ",\"players\":";
    json += std::to_string(invitation.players);
    json += ",\"max_players\":";
    json += std::to_string(invitation.max_players);
    json += ",\"unread\":";
    json += bool_json(invitation.unread);
    json += ",\"joining\":\"";
    switch (invitation.joining) {
      case consoles::GameInvitation::Joining::joinable:
        json += "joinable";
        break;
      case consoles::GameInvitation::Joining::already_joined:
        json += "already_joined";
        break;
      case consoles::GameInvitation::Joining::full:
        json += "full";
        break;
      case consoles::GameInvitation::Joining::cannot_join:
      default:
        json += "cannot_join";
        break;
    }
    json += "\"}";
  }
  json += "]";
  return json;
}

int Bridge::start_party(bool bridge_only) {
  std::string snapshot;
  int code;
  {
    std::lock_guard lock{mutex_};
    if (!chiaki_) return SB_ERR_NOT_OPEN;
    if (!user_) return SB_ERR_NOT_SIGNED_IN;
    if (adapter_->in_party()) return SB_ERR_ALREADY_IN_PARTY;
    if (!chiaki_->party_voice().available()) return SB_ERR_PARTY_UNAVAILABLE;
    const auto result = adapter_->start_party(bridge_only);
    if (!result) {
      switch (result.error()) {
        case party::VoiceJoinRefusal::signed_out:
          code = SB_ERR_NOT_SIGNED_IN;
          break;
        case party::VoiceJoinRefusal::unavailable:
          code = SB_ERR_PARTY_UNAVAILABLE;
          break;
        case party::VoiceJoinRefusal::invalid_party:
          code = SB_ERR_INVALID_PARTY;
          break;
        case party::VoiceJoinRefusal::internal:
        default:
          code = SB_ERR_JOIN_REFUSED;
          break;
      }
      return code;
    }
    snapshot = status_json_locked();
    code = SB_OK;
  }
  dispatch_status(snapshot);
  return code;
}

int Bridge::invite_friends(std::string_view account_ids_csv) {
  // Parse before taking the lock: bad input must not touch any state.
  std::vector<cn::AccountId> ids;
  std::size_t pos = 0;
  while (true) {
    const auto comma = account_ids_csv.find(',', pos);
    auto token = account_ids_csv.substr(
        pos, comma == std::string_view::npos ? comma : comma - pos);
    const auto first = token.find_first_not_of(" \t\r\n");
    if (first != std::string_view::npos) {
      const auto last = token.find_last_not_of(" \t\r\n");
      const auto id = cn::AccountId::parse(token.substr(first, last - first + 1));
      if (!id) return SB_ERR_INVALID_ARG;
      ids.push_back(*id);
    }
    if (comma == std::string_view::npos) break;
    pos = comma + 1;
  }
  if (ids.empty()) return SB_ERR_INVALID_ARG;
  std::lock_guard lock{mutex_};
  if (!chiaki_) return SB_ERR_NOT_OPEN;
  if (!user_) return SB_ERR_NOT_SIGNED_IN;
  if (!adapter_ || !adapter_->in_party()) return SB_ERR_NOT_IN_PARTY;
  const auto party_id = adapter_->party_id();
  if (party_id.empty()) return SB_ERR_INVALID_PARTY;
  const auto stop = threading_.create_stop_source();
  if (!stop) return SB_ERR_INTERNAL;
  const consoles::InvitationTarget target{
      .kind = consoles::InvitationTarget::Kind::party,
      .session_id = party_id};
  const auto result =
      chiaki_->consoles().invite_friends(*user_, target, ids, stop.value()->token());
  if (!result) return map_unanswered(result.error());
  return SB_OK;
}

int Bridge::qr_sign_in_start(std::optional<std::string> device_name) {
  // Validate the device-name choice before touching any state or spawning:
  // an unusable name must fail without a worker or a PSN request.
  users::QrSignInOptions options;
  if (device_name) options.device_name(*device_name);
  if (!options.device_name_usable()) return SB_ERR_INVALID_ARG;
  {
    std::lock_guard lock{mutex_};
    if (!chiaki_) return SB_ERR_NOT_OPEN;
    if (qr_active_.load()) return SB_ERR_BUSY;
    // A worker that cleared qr_active_ never takes the mutex again (see the
    // member's invariant), so joining it here cannot deadlock against it.
    if (qr_thread_.joinable()) qr_thread_.join();
    qr_stop_ = std::make_shared<pf::StopSource>();
    qr_active_.store(true);
    qr_last_state_.reset();
    qr_thread_ =
        std::thread([this, stop = qr_stop_,
                     opts = std::move(options)]() mutable {
          qr_worker(std::move(stop), std::move(opts));
        });
  }
  return SB_OK;
}

void Bridge::qr_sign_in_cancel() {
  std::lock_guard lock{mutex_};
  // Idempotent: nothing to do when no exchange runs. The worker finalizes
  // itself (a cancelled terminal snapshot), so this never joins.
  if (qr_active_.load() && qr_stop_) qr_stop_->request_stop();
}

std::expected<std::string, int> Bridge::qr_state_json() {
  std::lock_guard lock{mutex_};
  if (!chiaki_) return std::unexpected(SB_ERR_NOT_OPEN);
  if (!qr_last_state_)
    return build_qr_state_json(false, users::QrSignInState{});
  return build_qr_state_json(qr_active_.load(), *qr_last_state_);
}

void Bridge::qr_worker(std::shared_ptr<pf::StopSource> stop,
                       users::QrSignInOptions options) {
  std::string snapshot;
  try {
    // The observer runs on this thread, in order, with every state change;
    // each snapshot is cloned into the polled state under the lock.
    const auto observer = [this](const users::QrSignInState& state) {
      std::lock_guard lock{mutex_};
      qr_last_state_ = state.clone();
    };
    std::optional<users::SignInErrorKind> error;
    const auto device = make_device_id();
    if (!device) {
      error = users::SignInErrorKind::invalid_request;
    } else {
      const auto result = chiaki_->users().sign_in_with_qr(
          *device, make_correlation_id(), stop->token(), observer, options);
      if (result) {
        messages_cancel();
        std::lock_guard messages_lock{messages_operation_mutex_};
        std::lock_guard lock{mutex_};
        if (!stop->stop_requested()) {
          // Commit only if the sign-in was not cancelled meanwhile. The
          // adapter holds a raw user pointer, so it is torn down before the
          // previous account is released; a same-account re-sign-in still
          // replaces the visit, exactly like sb_sign_in_npsso.
          if (adapter_) {
            adapter_->leave();
            adapter_.reset();
          }
          microphone_enabled_.store(false);
          if (user_ && user_->account_id() != (*result)->account_id())
            (void)chiaki_->users().sign_out(user_->account_id());
          message_conversations_.clear();
          user_ = *result;
          adapter_ = std::make_unique<PartyAdapter>(
              chiaki_->party_voice(), user_.get(), *this);
          snapshot = status_json_locked();
        }
      } else {
        error = result.error().kind();
      }
    }
    std::lock_guard lock{mutex_};
    // The observer delivers the terminal snapshot on every path run() takes;
    // synthesize one only if it somehow did not, so the GUI always sees a
    // terminal step with active cleared.
    const bool terminal =
        qr_last_state_ &&
        (qr_last_state_->step() == users::QrSignInStep::signed_in ||
         qr_last_state_->step() == users::QrSignInStep::failed);
    if (!terminal) {
      users::QrSignInState failed_state(
          qr_last_state_ ? qr_last_state_->attempt() : 0u,
          users::QrSignInStep::failed, libchiaking::SecretString{},
          libchiaking::SecretString{}, std::nullopt, error);
      qr_last_state_ = std::move(failed_state);
    }
    qr_active_.store(false);
  } catch (...) {
    // A fault inside the exchange (or the observer) must still end with a
    // terminal snapshot, never a thread that dies mid-sign-in.
    std::lock_guard lock{mutex_};
    qr_last_state_ = users::QrSignInState(
        0u, users::QrSignInStep::failed, libchiaking::SecretString{},
        libchiaking::SecretString{}, std::nullopt, std::nullopt);
    qr_active_.store(false);
  }
  if (!snapshot.empty()) dispatch_status(snapshot);
}

int Bridge::accept_invitation(std::string_view kind,
                              std::string_view session_id) {
  if (session_id.empty()) return SB_ERR_INVALID_ARG;
  if (kind == "party") return join(session_id, /*bridge_only=*/true);
  if (kind != "game") return SB_ERR_INVALID_ARG;
  std::lock_guard lock{mutex_};
  if (!chiaki_) return SB_ERR_NOT_OPEN;
  if (!user_) return SB_ERR_NOT_SIGNED_IN;
  // A local stop source: nothing through this ABI cancels a join yet, but
  // join_in_cloud requires a token and one that is never triggered keeps
  // the call bounded by PSN's own deadlines.
  const pf::StopSource stop;
  const auto result = chiaki_->consoles().join_in_cloud(
      *user_, session_id, nullptr, stop.token());
  if (!result) return map_invitation_join_failure(result.error());
  return SB_OK;
}

void Bridge::dispatch_status(const std::string& json) const {
  if (callbacks_.on_status) callbacks_.on_status(json);
}

// Called on a bridge thread; never takes the mutex, never re-enters the
// adapter. Reading user_ without the lock is a benign pointer read: it is
// only ever written under the lock, and a stale value only affects the
// "signed_in" field of one snapshot.
void Bridge::on_status(const party::VoiceChatStatus& status) {
  dispatch_status(
      build_status_json(user_ != nullptr, microphone_enabled_.load(), status));
}

void Bridge::on_playback(std::span<const std::int16_t> samples) {
  if (callbacks_.on_playback) callbacks_.on_playback(samples);
}

}  // namespace squaddock

// Matches the opaque `typedef struct SbBridge SbBridge;` in squadbridge.h.
struct SbBridge {
  std::unique_ptr<squaddock::Bridge> bridge;
};

extern "C" SbBridge* sb_open(SbStatusFn on_status, SbPlaybackFn on_playback,
                             void* user, const char** err_out) {
  try {
    squaddock::BridgeCallbacks callbacks;
    if (on_status != nullptr)
      callbacks.on_status = [on_status, user](const std::string& json) {
        on_status(json.c_str(), user);
      };
    if (on_playback != nullptr)
      callbacks.on_playback =
          [on_playback, user](std::span<const std::int16_t> samples) {
            on_playback(samples.data(), samples.size(), user);
          };
    auto created = squaddock::Bridge::create(std::move(callbacks));
    if (!created) {
      // Static message: err_out must outlive the returned error string.
      if (err_out != nullptr)
        *err_out =
            "chiaki-ng-core build lacks a required provider (HTTP via curl "
            "with WebSocket support; crypto via OpenSSL or BoringSSL); see "
            "native/chiaki-party/README.md";
      return nullptr;
    }
    return new SbBridge{std::move(*created)};
  } catch (...) {
    if (err_out != nullptr) *err_out = "squadbridge: unexpected internal error";
    return nullptr;
  }
}

extern "C" void sb_close(SbBridge* bridge) { delete bridge; }

extern "C" int sb_sign_in_npsso(SbBridge* bridge, const char* npsso) {
  if (bridge == nullptr) return SB_ERR_NOT_OPEN;
  if (npsso == nullptr) return SB_ERR_INVALID_ARG;
  try {
    return bridge->bridge->sign_in_npsso(npsso);
  } catch (...) {
    return SB_ERR_INTERNAL;
  }
}

extern "C" void sb_sign_out(SbBridge* bridge) {
  if (bridge == nullptr) return;
  try {
    bridge->bridge->sign_out();
  } catch (...) {
  }
}

extern "C" int sb_is_signed_in(SbBridge* bridge) {
  if (bridge == nullptr) return 0;
  try {
    return bridge->bridge->is_signed_in() ? 1 : 0;
  } catch (...) {
    return 0;
  }
}

extern "C" int sb_party_available(SbBridge* bridge) {
  if (bridge == nullptr) return 0;
  try {
    return bridge->bridge->party_available() ? 1 : 0;
  } catch (...) {
    return 0;
  }
}

extern "C" int sb_join(SbBridge* bridge, const char* party_id,
                       int bridge_only) {
  if (bridge == nullptr) return SB_ERR_NOT_OPEN;
  if (party_id == nullptr) return SB_ERR_INVALID_ARG;
  try {
    return bridge->bridge->join(party_id, bridge_only != 0);
  } catch (...) {
    return SB_ERR_INTERNAL;
  }
}

extern "C" int sb_leave(SbBridge* bridge) {
  if (bridge == nullptr) return SB_ERR_NOT_OPEN;
  try {
    return bridge->bridge->leave();
  } catch (...) {
    return SB_ERR_INTERNAL;
  }
}

extern "C" int sb_enable_microphone(SbBridge* bridge) {
  if (bridge == nullptr) return SB_ERR_NOT_OPEN;
  try {
    return bridge->bridge->enable_microphone();
  } catch (...) {
    return SB_ERR_INTERNAL;
  }
}

extern "C" int sb_mute(SbBridge* bridge) {
  if (bridge == nullptr) return SB_ERR_NOT_OPEN;
  try {
    return bridge->bridge->mute();
  } catch (...) {
    return SB_ERR_INTERNAL;
  }
}

extern "C" int sb_send_microphone(SbBridge* bridge, const short* samples,
                                  size_t count) {
  if (bridge == nullptr) return SB_ERR_NOT_OPEN;
  if (samples == nullptr) return SB_ERR_INVALID_ARG;
  try {
    return bridge->bridge->send_microphone(
        std::span<const std::int16_t>{samples, count});
  } catch (...) {
    return SB_ERR_INTERNAL;
  }
}

extern "C" char* sb_status_json(SbBridge* bridge) {
  if (bridge == nullptr) return nullptr;
  try {
    const auto json = bridge->bridge->status_json();
    auto* text = static_cast<char*>(std::malloc(json.size() + 1));
    if (text == nullptr) return nullptr;
    std::memcpy(text, json.data(), json.size() + 1);
    return text;
  } catch (...) {
    return nullptr;
  }
}

extern "C" void sb_free_string(char* text) { std::free(text); }

namespace {
template <typename Action>
int message_json_call(SbBridge* bridge, char** out, const char** err, Action action) {
  if (out) *out = nullptr;
  if (err) *err = nullptr;
  if (!bridge) return SB_ERR_NOT_OPEN;
  if (!out) return SB_ERR_INVALID_ARG;
  try {
    auto result = action(*bridge->bridge);
    if (!result) {
      if (err) *err = "squadbridge: messaging request unsuccessful";
      return result.error();
    }
    auto* text = static_cast<char*>(std::malloc(result->size() + 1));
    if (!text) return SB_ERR_INTERNAL;
    std::memcpy(text, result->c_str(), result->size() + 1);
    *out = text;
    return SB_OK;
  } catch (...) {
    if (err) *err = "squadbridge: unexpected messaging error";
    return SB_ERR_INTERNAL;
  }
}
}
extern "C" int sb_conversations_json(SbBridge* b, char** out, const char** err) {
  return message_json_call(b, out, err, [](auto& bridge) { return bridge.conversations_json(); });
}
extern "C" int sb_messages_thread_json(SbBridge* b, const char* group, const char* thread,
    const char* before, char** out, const char** err) {
  return message_json_call(b, out, err, [&](auto& bridge) {
    if (!group || !thread || !before) return std::expected<std::string, int>{std::unexpected(SB_ERR_INVALID_ARG)};
    return bridge.messages_thread_json(group, thread, before);
  });
}
extern "C" int sb_send_text_json(SbBridge* b, const char* group, const char* thread,
    const char* text, char** out, const char** err) {
  return message_json_call(b, out, err, [&](auto& bridge) {
    if (!group || !thread || !text) return std::expected<std::string, int>{std::unexpected(SB_ERR_INVALID_ARG)};
    return bridge.send_text_json(group, thread, text);
  });
}
extern "C" void sb_messages_cancel(SbBridge* b) {
  if (b) { try { b->bridge->messages_cancel(); } catch (...) {} }
}
extern "C" int sb_friends_json(SbBridge* bridge, char** json_out,
                               const char** err_out) {
  if (json_out != nullptr) *json_out = nullptr;
  if (bridge == nullptr) {
    if (err_out != nullptr) *err_out = "squadbridge: null bridge handle";
    return SB_ERR_NOT_OPEN;
  }
  try {
    const auto json = bridge->bridge->friends_json();
    if (!json) {
      // Static message: err_out must outlive the returned error string.
      if (err_out != nullptr)
        *err_out = json.error() == SB_ERR_NOT_SIGNED_IN
                       ? "squadbridge: sign in first"
                       : "squadbridge: PSN did not answer the friends request";
      return json.error();
    }
    auto* text = static_cast<char*>(std::malloc(json->size() + 1));
    if (text == nullptr) return SB_ERR_INTERNAL;
    std::memcpy(text, json->data(), json->size() + 1);
    if (json_out != nullptr) *json_out = text;
    return SB_OK;
  } catch (...) {
    if (err_out != nullptr) *err_out = "squadbridge: unexpected internal error";
    return SB_ERR_INTERNAL;
  }
}

extern "C" int sb_invitations_json(SbBridge* bridge, char** json_out,
                                   const char** err_out) {
  if (json_out != nullptr) *json_out = nullptr;
  if (bridge == nullptr) {
    if (err_out != nullptr) *err_out = "squadbridge: null bridge handle";
    return SB_ERR_NOT_OPEN;
  }
  try {
    const auto json = bridge->bridge->invitations_json();
    if (!json) {
      // Static message: err_out must outlive the returned error string.
      if (err_out != nullptr)
        *err_out = json.error() == SB_ERR_NOT_SIGNED_IN
                       ? "squadbridge: sign in first"
                       : "squadbridge: PSN did not answer the invitations request";
      return json.error();
    }
    auto* text = static_cast<char*>(std::malloc(json->size() + 1));
    if (text == nullptr) return SB_ERR_INTERNAL;
    std::memcpy(text, json->data(), json->size() + 1);
    if (json_out != nullptr) *json_out = text;
    return SB_OK;
  } catch (...) {
    if (err_out != nullptr) *err_out = "squadbridge: unexpected internal error";
    return SB_ERR_INTERNAL;
  }
}

extern "C" int sb_start_party(SbBridge* bridge, int bridge_only) {
  if (bridge == nullptr) return SB_ERR_NOT_OPEN;
  try {
    return bridge->bridge->start_party(bridge_only != 0);
  } catch (...) {
    return SB_ERR_INTERNAL;
  }
}

extern "C" int sb_invite_friends(SbBridge* bridge, const char* account_ids_csv) {
  if (bridge == nullptr || account_ids_csv == nullptr) return SB_ERR_INVALID_ARG;
  try {
    return bridge->bridge->invite_friends(account_ids_csv);
  } catch (...) {
    return SB_ERR_INTERNAL;
  }
}

extern "C" int sb_qr_sign_in_start(SbBridge* bridge, const char* device_name) {
  if (bridge == nullptr) return SB_ERR_NOT_OPEN;
  try {
    return bridge->bridge->qr_sign_in_start(
        device_name != nullptr
            ? std::optional<std::string>{device_name}
            : std::nullopt);
  } catch (...) {
    return SB_ERR_INTERNAL;
  }
}

extern "C" void sb_qr_sign_in_cancel(SbBridge* bridge) {
  if (bridge == nullptr) return;
  try {
    bridge->bridge->qr_sign_in_cancel();
  } catch (...) {
  }
}

extern "C" int sb_qr_state_json(SbBridge* bridge, char** json_out,
                                const char** err_out) {
  if (json_out != nullptr) *json_out = nullptr;
  if (bridge == nullptr) {
    if (err_out != nullptr) *err_out = "squadbridge: null bridge handle";
    return SB_ERR_NOT_OPEN;
  }
  try {
    const auto json = bridge->bridge->qr_state_json();
    if (!json) {
      // Static message: err_out must outlive the returned error string.
      if (err_out != nullptr) *err_out = "squadbridge: bridge is not open";
      return json.error();
    }
    auto* text = static_cast<char*>(std::malloc(json->size() + 1));
    if (text == nullptr) return SB_ERR_INTERNAL;
    std::memcpy(text, json->data(), json->size() + 1);
    if (json_out != nullptr) *json_out = text;
    return SB_OK;
  } catch (...) {
    if (err_out != nullptr) *err_out = "squadbridge: unexpected internal error";
    return SB_ERR_INTERNAL;
  }
}

extern "C" int sb_accept_invitation(SbBridge* bridge, const char* kind,
                                    const char* session_id) {
  if (bridge == nullptr) return SB_ERR_NOT_OPEN;
  if (kind == nullptr || session_id == nullptr) return SB_ERR_INVALID_ARG;
  try {
    return bridge->bridge->accept_invitation(kind, session_id);
  } catch (...) {
    return SB_ERR_INTERNAL;
  }
}