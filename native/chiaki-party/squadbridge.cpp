// SPDX-License-Identifier: AGPL-3.0-or-later
#include "bridge_internal.hpp"

#include <cstdlib>
#include <cstring>
#include <random>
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

std::string build_status_json(bool signed_in, bool microphone_enabled,
                              const std::optional<party::VoiceChatStatus>&
                                  status) {
  std::string json = "{\"signed_in\":";
  json += bool_json(signed_in);
  json += ",\"microphone_enabled\":";
  json += bool_json(microphone_enabled);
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
    json += "{\"online_id\":\"";
    json += escape_json(member.online_id);
    json += "\",\"you\":";
    json += bool_json(member.you);
    json += ",\"talking\":";
    json += bool_json(member.talking);
    json += ",\"muted\":";
    json += bool_json(member.muted);
    json += "}";
  }
  json += "]}";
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
  // leave the visit first, then wipe the sign-in while the wiring lives.
  if (adapter_) adapter_->leave();
  if (chiaki_ && user_)
    (void)chiaki_->users().sign_out(user_->account_id());
}

int Bridge::sign_in_npsso(std::string_view npsso) {
  std::string snapshot;
  {
    std::lock_guard lock{mutex_};
    if (!chiaki_) return SB_ERR_NOT_OPEN;
    if (npsso.empty() || npsso.size() > users::NpssoKind::maximum_bytes)
      return SB_ERR_INVALID_ARG;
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
  std::string snapshot;
  {
    std::lock_guard lock{mutex_};
    if (!chiaki_) return;
    if (adapter_) {
      adapter_->leave();
      adapter_.reset();
    }
    microphone_enabled_.store(false);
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
  return build_status_json(user_ != nullptr, microphone_enabled_.load(),
                           adapter_ ? adapter_->status()
                                    : std::optional<party::VoiceChatStatus>{});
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