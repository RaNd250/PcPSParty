// SPDX-License-Identifier: AGPL-3.0-or-later
// Offline squadbridge tests. No network, no credentials, no audio devices:
// the sign-in path is exercised against an injected HTTP provider that
// refuses every request, and the pure JSON helpers need no platform at all.
#include "bridge_internal.hpp"
#include "squadbridge.h"

#include <chrono>
#include <cstdio>
#include <cstring>
#include <string>
#include <thread>
#include <vector>

namespace {

int failures = 0;

void check(bool condition, const char* what, int line) {
  if (!condition) {
    std::fprintf(stderr, "FAIL %s:%d: %s\n", __FILE__, line, what);
    ++failures;
  }
}
#define CHECK(cond) check(static_cast<bool>(cond), #cond, __LINE__)

void check_eq(int actual, int expected, const char* what, int line) {
  if (actual != expected) {
    std::fprintf(stderr, "FAIL %s:%d: %s: expected %d, got %d\n", __FILE__,
                 line, what, expected, actual);
    ++failures;
  }
}
#define CHECK_EQ(actual, expected) \
  check_eq((actual), (expected), #actual " == " #expected, __LINE__)

namespace pf = libchiaking::platform;

// Every request fails: the bridge must never reach a real network here.
class RefusingHttp final : public pf::HttpProvider {
 public:
  auto perform(const pf::HttpRequest&, const pf::StopToken&)
      -> libchiaking::Expected<pf::HttpResponse, pf::HttpError> override {
    return libchiaking::unexpected(pf::HttpError::disconnected);
  }
};

// Every crypto operation fails; the provider only needs to exist for the
// library to open (sign-in fails at the transport layer first).
class NoCrypto final : public pf::CryptoProvider {
 public:
  auto sha256(std::span<const std::byte>, std::span<std::byte>)
      -> libchiaking::Expected<void, pf::CryptoError> override {
    return libchiaking::unexpected(pf::CryptoError::backend_failure);
  }
  auto hmac_sha256(std::span<const std::byte>, std::span<const std::byte>,
                   std::span<std::byte>)
      -> libchiaking::Expected<void, pf::CryptoError> override {
    return libchiaking::unexpected(pf::CryptoError::backend_failure);
  }
  auto aes128_encrypt_block(std::span<const std::byte>,
                            std::span<const std::byte>, std::span<std::byte>)
      -> libchiaking::Expected<void, pf::CryptoError> override {
    return libchiaking::unexpected(pf::CryptoError::backend_failure);
  }
  auto aes128_gmac(std::span<const std::byte>, std::span<const std::byte>,
                   std::span<const std::byte>, std::span<std::byte>)
      -> libchiaking::Expected<void, pf::CryptoError> override {
    return libchiaking::unexpected(pf::CryptoError::backend_failure);
  }
};

void test_pure_helpers() {
  CHECK(squaddock::stage_name(libchiaking::party::VoiceChatStage::live) ==
        "live");
  CHECK(squaddock::stage_name(libchiaking::party::VoiceChatStage::joining) ==
        "joining");
  CHECK(squaddock::problem_name(libchiaking::party::VoiceChatProblem::timeout) ==
        "timeout");
  CHECK(squaddock::problem_name(
            libchiaking::party::VoiceChatProblem::connection_lost) ==
        "connection_lost");

  CHECK(squaddock::escape_json("plain") == "plain");
  CHECK(squaddock::escape_json("a\"b") == "a\\\"b");
  CHECK(squaddock::escape_json("a\\b") == "a\\\\b");
  CHECK(squaddock::escape_json("\n\t\r\b\f") == "\\n\\t\\r\\b\\f");
  CHECK(squaddock::escape_json(std::string_view("\x01", 1)) == "\\u0001");
  CHECK(squaddock::escape_json("\xce\xb3") == "\xce\xb3");  // UTF-8 passes
}

void test_status_json() {
  const auto signed_out = squaddock::build_status_json(false, false, std::nullopt);
  CHECK(signed_out.find("\"signed_in\":false") != std::string::npos);
  CHECK(signed_out.find("\"party\":null") != std::string::npos);

  libchiaking::party::VoiceChatStatus status;
  status.stage = libchiaking::party::VoiceChatStage::live;
  status.party_id = "42";
  status.microphone_muted = true;
  status.members.push_back(libchiaking::party::VoiceMember{
      .account_id = 7, .online_id = "a\"b\\c", .you = true, .talking = false,
      .muted = false});
  status.problem = libchiaking::party::VoiceChatProblem::join_refused;
  const auto json = squaddock::build_status_json(true, true, status);
  CHECK(json.find("\"signed_in\":true") != std::string::npos);
  CHECK(json.find("\"microphone_enabled\":true") != std::string::npos);
  CHECK(json.find("\"stage\":\"live\"") != std::string::npos);
  CHECK(json.find("\"party_id\":\"42\"") != std::string::npos);
  CHECK(json.find("\"microphone_muted\":true") != std::string::npos);
  CHECK(json.find("\"problem\":\"join_refused\"") != std::string::npos);
  CHECK(json.find("a\\\"b\\\\c") != std::string::npos);
  CHECK(json.find("\"you\":true") != std::string::npos);
  CHECK(json.find("\"account_id\":\"7\"") != std::string::npos);
  CHECK(json.ends_with("]}}"));
  CHECK(json.find("\"identity\"") == std::string::npos);
  const squaddock::CachedAccountIdentity cached{"qa\"name", "https://image.playstation.com/a.png"};
  const auto self = squaddock::build_status_json(true, false, std::nullopt, cached);
  CHECK(self == R"({"signed_in":true,"microphone_enabled":false,"identity":{"online_id":"qa\"name","avatar_url":"https://image.playstation.com/a.png"},"party":null})");
  const auto no_avatar = squaddock::build_status_json(
      true, false, std::nullopt, squaddock::CachedAccountIdentity{"QA", std::nullopt});
  CHECK(no_avatar == R"({"signed_in":true,"microphone_enabled":false,"identity":{"online_id":"QA","avatar_url":null},"party":null})");
  CHECK(squaddock::build_status_json(false, false, std::nullopt, cached) == signed_out);
  const auto in_party = squaddock::build_status_json(true, true, status, cached);
  CHECK(in_party.ends_with("]}}"));
  CHECK(in_party.find("\"identity\":{") != std::string::npos);
}

void test_qr_state_json() {
  // Never ran: inactive with default fields.
  const auto idle =
      squaddock::build_qr_state_json(false, libchiaking::users::QrSignInState{});
  CHECK(idle.find("\"active\":false") != std::string::npos);
  CHECK(idle.find("\"attempt\":0") != std::string::npos);
  CHECK(idle.find("\"step\":\"preparing\"") != std::string::npos);
  CHECK(idle.find("\"user_code\":\"\"") != std::string::npos);
  CHECK(idle.find("\"approval_url\":\"\"") != std::string::npos);
  CHECK(idle.find("\"expires_at\":0") != std::string::npos);
  CHECK(idle.find("\"failure\":null") != std::string::npos);

  // Awaiting approval: the code, URL and expiry are present.
  const libchiaking::users::QrSignInState awaiting(
      2u, libchiaking::users::QrSignInStep::awaiting_approval,
      libchiaking::SecretString("https://sign-in.sony.com/approval?x=1&y=2"),
      libchiaking::SecretString("123456"),
      std::chrono::system_clock::time_point{std::chrono::milliseconds(
          1735689600123)},
      std::nullopt);
  const auto json = squaddock::build_qr_state_json(true, awaiting);
  CHECK(json.find("\"active\":true") != std::string::npos);
  CHECK(json.find("\"attempt\":2") != std::string::npos);
  CHECK(json.find("\"step\":\"awaiting_approval\"") != std::string::npos);
  CHECK(json.find("\"user_code\":\"123456\"") != std::string::npos);
  CHECK(json.find("\"expires_at\":1735689600123") != std::string::npos);
  CHECK(json.find("\"failure\":null") != std::string::npos);
  CHECK(json.find("https://sign-in.sony.com/approval?x=1&y=2") !=
        std::string::npos);

  // Failed with a kind: the stable failure key is present.
  const libchiaking::users::QrSignInState failed(
      1u, libchiaking::users::QrSignInStep::failed,
      libchiaking::SecretString{}, libchiaking::SecretString{}, std::nullopt,
      libchiaking::users::SignInErrorKind::declined);
  const auto failed_json = squaddock::build_qr_state_json(false, failed);
  CHECK(failed_json.find("\"step\":\"failed\"") != std::string::npos);
  CHECK(failed_json.find("\"failure\":\"declined\"") != std::string::npos);

  // Step and failure names are stable keys.
  CHECK(squaddock::qr_step_name(
            libchiaking::users::QrSignInStep::signed_in) == "signed_in");
  CHECK(squaddock::qr_step_name(
            libchiaking::users::QrSignInStep::signing_in) == "signing_in");
  CHECK(squaddock::qr_failure_name(
            libchiaking::users::SignInErrorKind::verification_required) ==
        "verification_required");
  CHECK(squaddock::qr_failure_name(
            libchiaking::users::SignInErrorKind::transport) == "transport");
  CHECK(squaddock::qr_failure_name(
            libchiaking::users::SignInErrorKind::layout_changed) ==
        "layout_changed");
}

void test_c_abi_null_safety() {
  sb_close(nullptr);
  sb_sign_out(nullptr);
  sb_free_string(nullptr);
  CHECK(sb_is_signed_in(nullptr) == 0);
  CHECK(sb_party_available(nullptr) == 0);
  CHECK(sb_status_json(nullptr) == nullptr);
  CHECK(sb_sign_in_npsso(nullptr, "x") == SB_ERR_NOT_OPEN);
  CHECK(sb_sign_in_npsso(static_cast<SbBridge*>(nullptr), nullptr) ==
        SB_ERR_NOT_OPEN);
  CHECK(sb_join(nullptr, "1", 0) == SB_ERR_NOT_OPEN);
  CHECK(sb_join(static_cast<SbBridge*>(nullptr), nullptr, 0) ==
        SB_ERR_NOT_OPEN);
  CHECK(sb_leave(nullptr) == SB_ERR_NOT_OPEN);
  CHECK(sb_enable_microphone(nullptr) == SB_ERR_NOT_OPEN);
  CHECK(sb_mute(nullptr) == SB_ERR_NOT_OPEN);
  short samples[960] = {};
  CHECK(sb_send_microphone(nullptr, samples, 960) == SB_ERR_NOT_OPEN);
  CHECK(sb_send_microphone(static_cast<SbBridge*>(nullptr), nullptr, 960) ==
        SB_ERR_NOT_OPEN);
  const char* err = nullptr;
  char* friends = reinterpret_cast<char*>(1);
  CHECK(sb_friends_json(nullptr, &friends, &err) == SB_ERR_NOT_OPEN);
  CHECK(friends == nullptr);
  CHECK(sb_friends_json(nullptr, nullptr, nullptr) == SB_ERR_NOT_OPEN);
  char* invitations = reinterpret_cast<char*>(1);
  CHECK(sb_invitations_json(nullptr, &invitations, &err) == SB_ERR_NOT_OPEN);
  CHECK(invitations == nullptr);
  CHECK(sb_invitations_json(nullptr, nullptr, nullptr) == SB_ERR_NOT_OPEN);
  CHECK(sb_start_party(nullptr, 1) == SB_ERR_NOT_OPEN);
  CHECK(sb_invite_friends(nullptr, "1") == SB_ERR_INVALID_ARG);
  CHECK(sb_invite_friends(nullptr, nullptr) == SB_ERR_INVALID_ARG);
  CHECK(sb_qr_sign_in_start(nullptr, "name") == SB_ERR_NOT_OPEN);
  CHECK(sb_qr_sign_in_start(nullptr, nullptr) == SB_ERR_NOT_OPEN);
  sb_qr_sign_in_cancel(nullptr);  // must not crash
  char* qrjson = reinterpret_cast<char*>(1);
  CHECK(sb_qr_state_json(nullptr, &qrjson, &err) == SB_ERR_NOT_OPEN);
  CHECK(qrjson == nullptr);
  CHECK(sb_qr_state_json(nullptr, nullptr, nullptr) == SB_ERR_NOT_OPEN);
  CHECK(sb_accept_invitation(nullptr, "game", "1") == SB_ERR_NOT_OPEN);
  CHECK(sb_accept_invitation(nullptr, nullptr, "1") == SB_ERR_NOT_OPEN);
  CHECK(sb_accept_invitation(nullptr, "game", nullptr) == SB_ERR_NOT_OPEN);
}

void test_open_flow() {
  const char* err = nullptr;
  SbBridge* bridge = sb_open(nullptr, nullptr, nullptr, &err);
  if (bridge == nullptr) {
    // Expected on builds without the curl WebSocket backend: the failure
    // must be explained, not silent.
    CHECK(err != nullptr);
    return;
  }
  CHECK(sb_is_signed_in(bridge) == 0);
  CHECK(sb_join(bridge, "123", 1) == SB_ERR_NOT_SIGNED_IN);
  CHECK(sb_leave(bridge) == SB_ERR_NOT_IN_PARTY);
  CHECK(sb_enable_microphone(bridge) == SB_ERR_NOT_SIGNED_IN);
  CHECK(sb_mute(bridge) == SB_OK);
  short samples[960] = {};
  CHECK(sb_send_microphone(bridge, samples, 960) == SB_ERR_NOT_SIGNED_IN);
  CHECK(sb_sign_in_npsso(bridge, "") == SB_ERR_INVALID_ARG);
  // Friends/party management is fail-closed while signed out.
  const char* frerr = nullptr;
  char* frjson = reinterpret_cast<char*>(1);
  CHECK(sb_friends_json(bridge, &frjson, &frerr) == SB_ERR_NOT_SIGNED_IN);
  CHECK(frjson == nullptr);
  CHECK(frerr != nullptr);
  const char* inerr = nullptr;
  char* injson = reinterpret_cast<char*>(1);
  CHECK(sb_invitations_json(bridge, &injson, &inerr) == SB_ERR_NOT_SIGNED_IN);
  CHECK(injson == nullptr);
  CHECK(inerr != nullptr);
  char* message_json = reinterpret_cast<char*>(1);
  CHECK(sb_conversations_json(bridge, &message_json, nullptr) == SB_ERR_NOT_SIGNED_IN);
  CHECK(message_json == nullptr);
  CHECK(sb_messages_thread_json(bridge, "synthetic-group", "synthetic-thread", "", &message_json, nullptr) == SB_ERR_NOT_SIGNED_IN);
  CHECK(message_json == nullptr);
  CHECK(sb_send_text_json(bridge, "synthetic-group", "synthetic-thread", "test", &message_json, nullptr) == SB_ERR_NOT_SIGNED_IN);
  CHECK(message_json == nullptr);
  sb_messages_cancel(bridge);
  CHECK(sb_conversations_json(nullptr, &message_json, nullptr) == SB_ERR_NOT_OPEN);
  CHECK(sb_conversations_json(bridge, nullptr, nullptr) == SB_ERR_INVALID_ARG);
  CHECK(sb_send_text_json(bridge, nullptr, "t", "test", &message_json, nullptr) == SB_ERR_INVALID_ARG);
  CHECK(sb_start_party(bridge, 1) == SB_ERR_NOT_SIGNED_IN);
  CHECK(sb_invite_friends(bridge, "1") == SB_ERR_NOT_SIGNED_IN);
  CHECK(sb_invite_friends(bridge, "") == SB_ERR_INVALID_ARG);
  CHECK(sb_invite_friends(bridge, "abc") == SB_ERR_INVALID_ARG);
  CHECK(sb_invite_friends(bridge, nullptr) == SB_ERR_INVALID_ARG);
  // QR sign-in: the state is readable without any exchange running, cancel
  // is a safe no-op, and a bad device name is refused before a worker runs
  // (all of this stays off the network).
  char* qrjson = reinterpret_cast<char*>(1);
  CHECK(sb_qr_state_json(bridge, &qrjson, &err) == SB_OK);
  CHECK(qrjson != nullptr);
  if (qrjson != nullptr) {
    CHECK(std::strstr(qrjson, "\"active\":false") != nullptr);
    CHECK(std::strstr(qrjson, "\"step\":\"preparing\"") != nullptr);
    sb_free_string(qrjson);
  }
  sb_qr_sign_in_cancel(bridge);
  CHECK(sb_qr_sign_in_start(bridge, "") == SB_ERR_INVALID_ARG);
  CHECK(sb_qr_sign_in_start(bridge, std::string(65, 'x').c_str()) ==
        SB_ERR_INVALID_ARG);
  CHECK(sb_qr_sign_in_start(bridge, "\x01" "bad") == SB_ERR_INVALID_ARG);
  // Accepting is fail-closed while signed out, with no PSN call.
  CHECK(sb_accept_invitation(bridge, "game", "session-1") ==
        SB_ERR_NOT_SIGNED_IN);
  CHECK(sb_accept_invitation(bridge, "party", "session-1") ==
        SB_ERR_NOT_SIGNED_IN);
  CHECK(sb_accept_invitation(bridge, "bogus", "session-1") ==
        SB_ERR_INVALID_ARG);
  CHECK(sb_accept_invitation(bridge, "game", "") == SB_ERR_INVALID_ARG);
  char* json = sb_status_json(bridge);
  CHECK(json != nullptr);
  if (json != nullptr) {
    CHECK(std::strstr(json, "\"signed_in\":false") != nullptr);
    sb_free_string(json);
  }
  sb_close(bridge);
}

void test_injected_factory_sign_in_fails_offline() {
  RefusingHttp http;
  NoCrypto crypto;
  pf::DefaultPlatformFactory factory{
      pf::PlatformProviders{.crypto = &crypto, .http = &http}};
  int status_calls = 0;
  squaddock::BridgeCallbacks callbacks;
  callbacks.on_status = [&status_calls](const std::string&) { ++status_calls; };
  auto created = squaddock::Bridge::create(std::move(callbacks), &factory);
  CHECK(created.has_value());
  if (!created) return;
  auto& bridge = **created;

  CHECK(!bridge.is_signed_in());
  CHECK(bridge.sign_in_npsso("") == SB_ERR_INVALID_ARG);
  CHECK_EQ(bridge.sign_in_npsso(std::string(64, 'A')), SB_ERR_SIGN_IN_FAILED);
  CHECK(!bridge.is_signed_in());
  CHECK(bridge.join("123", true) == SB_ERR_NOT_SIGNED_IN);
  CHECK(bridge.leave() == SB_ERR_NOT_IN_PARTY);
  CHECK(bridge.enable_microphone() == SB_ERR_NOT_SIGNED_IN);
  short samples[960] = {};
  CHECK(bridge.send_microphone(samples) == SB_ERR_NOT_SIGNED_IN);
  // Friends/party management is fail-closed while signed out, and none of
  // it dispatches a status snapshot.
  auto conversations = bridge.conversations_json();
  CHECK(!conversations.has_value());
  if (!conversations) CHECK_EQ(conversations.error(), SB_ERR_NOT_SIGNED_IN);
  auto thread = bridge.messages_thread_json("synthetic-group", "synthetic-thread", "");
  CHECK(!thread.has_value());
  if (!thread) CHECK_EQ(thread.error(), SB_ERR_NOT_SIGNED_IN);
  auto sent = bridge.send_text_json("synthetic-group", "synthetic-thread", "test");
  CHECK(!sent.has_value());
  if (!sent) CHECK_EQ(sent.error(), SB_ERR_NOT_SIGNED_IN);
  bridge.messages_cancel();
  auto friends = bridge.friends_json();
  CHECK(!friends.has_value());
  if (!friends) CHECK_EQ(friends.error(), SB_ERR_NOT_SIGNED_IN);
  auto invitations = bridge.invitations_json();
  CHECK(!invitations.has_value());
  if (!invitations) CHECK_EQ(invitations.error(), SB_ERR_NOT_SIGNED_IN);
  CHECK_EQ(bridge.start_party(true), SB_ERR_NOT_SIGNED_IN);
  CHECK_EQ(bridge.invite_friends("1"), SB_ERR_NOT_SIGNED_IN);
  CHECK_EQ(bridge.invite_friends(" 1 , 2 "), SB_ERR_NOT_SIGNED_IN);
  CHECK_EQ(bridge.invite_friends(""), SB_ERR_INVALID_ARG);
  CHECK_EQ(bridge.invite_friends("abc"), SB_ERR_INVALID_ARG);
  CHECK(status_calls == 0);  // nothing dispatched: no visit, failed sign-in
  CHECK(bridge.mute() == SB_OK);
  CHECK(status_calls == 1);  // mute pushes a snapshot
  const auto json = bridge.status_json();
  CHECK(json.find("\"signed_in\":false") != std::string::npos);
  CHECK(json.find("\"party\":null") != std::string::npos);
}

void test_qr_sign_in_fails_offline() {
  RefusingHttp http;
  NoCrypto crypto;
  pf::DefaultPlatformFactory factory{
      pf::PlatformProviders{.crypto = &crypto, .http = &http}};
  squaddock::BridgeCallbacks callbacks;
  auto created = squaddock::Bridge::create(std::move(callbacks), &factory);
  CHECK(created.has_value());
  if (!created) return;
  auto& bridge = **created;

  // The default device name is usable; the exchange then fails at the first
  // request against the refusing provider, never reaching a real network.
  CHECK_EQ(bridge.qr_sign_in_start(std::nullopt), SB_OK);
  // While the worker runs, a second start is refused as busy (the worker
  // may also have finished already against the fast-refusing provider; both
  // outcomes are valid, the lifecycle assertions below are not).
  const int second = bridge.qr_sign_in_start(std::nullopt);
  CHECK(second == SB_ERR_BUSY || second == SB_OK);
  // Wait for the worker to reach a terminal snapshot (bounded, no hang).
  std::string state_json;
  for (int i = 0; i < 3000; ++i) {
    std::this_thread::sleep_for(std::chrono::milliseconds(10));
    const auto snap = bridge.qr_state_json();
    if (snap && snap->find("\"active\":false") != std::string::npos) {
      state_json = *snap;
      break;
    }
  }
  CHECK(!state_json.empty());
  CHECK(state_json.find("\"step\":\"failed\"") != std::string::npos);
  CHECK(state_json.find("\"active\":false") != std::string::npos);
  CHECK(!bridge.is_signed_in());
  // After the exchange ended, starting again is allowed (not busy) and the
  // state remains readable.
  CHECK_EQ(bridge.qr_sign_in_start(std::nullopt), SB_OK);
  for (int i = 0; i < 3000; ++i) {
    std::this_thread::sleep_for(std::chrono::milliseconds(10));
    const auto snap = bridge.qr_state_json();
    if (snap && snap->find("\"active\":false") != std::string::npos) break;
  }
  const auto final_state = bridge.qr_state_json();
  CHECK(final_state.has_value());
  CHECK(!bridge.is_signed_in());
}

}  // namespace

int main() {
  {
    libchiaking::messages::ChatMessage message;
    message.id = "synthetic";
    message.text = "hello";
    message.sender = "player";
    auto json = squaddock::build_chat_message_json(message);
    CHECK(json.find("\"text\":\"hello\"") != std::string::npos);
    message.kind = libchiaking::messages::ChatMessage::Kind::other;
    json = squaddock::build_chat_message_json(message);
    CHECK(json.find("hello") == std::string::npos);
    CHECK(json.find("\"kind\":\"other\"") != std::string::npos);
    libchiaking::messages::Conversation conv;
    conv.group_id = "group"; conv.thread_id = "thread";
    conv.latest = message;
    auto list = squaddock::build_conversations_json({conv});
    CHECK(list.find("\"group_id\":\"group\"") != std::string::npos);
    CHECK(list.find("\"thread_id\":\"thread\"") != std::string::npos);
    libchiaking::messages::ChatThread thread;
    thread.messages = {message}; thread.complete = true;
    CHECK(squaddock::build_chat_thread_json(thread).find("\"complete\":true") != std::string::npos);
  }
  test_pure_helpers();
  test_status_json();
  test_qr_state_json();
  test_c_abi_null_safety();
  test_open_flow();
  test_injected_factory_sign_in_fails_offline();
  test_qr_sign_in_fails_offline();
  if (failures == 0) {
    std::printf("squaddock_bridge_test: all checks passed\n");
    return 0;
  }
  std::fprintf(stderr, "squaddock_bridge_test: %d failure(s)\n", failures);
  return 1;
}