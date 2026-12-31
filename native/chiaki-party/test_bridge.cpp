// SPDX-License-Identifier: AGPL-3.0-or-later
// Offline squadbridge tests. No network, no credentials, no audio devices:
// the sign-in path is exercised against an injected HTTP provider that
// refuses every request, and the pure JSON helpers need no platform at all.
#include "bridge_internal.hpp"
#include "squadbridge.h"

#include <cstdio>
#include <cstring>
#include <string>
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
      .online_id = "a\"b\\c", .you = true, .talking = false, .muted = false});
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
  CHECK(sb_start_party(nullptr, 1) == SB_ERR_NOT_OPEN);
  CHECK(sb_invite_friends(nullptr, "1") == SB_ERR_INVALID_ARG);
  CHECK(sb_invite_friends(nullptr, nullptr) == SB_ERR_INVALID_ARG);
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
  CHECK(sb_start_party(bridge, 1) == SB_ERR_NOT_SIGNED_IN);
  CHECK(sb_invite_friends(bridge, "1") == SB_ERR_NOT_SIGNED_IN);
  CHECK(sb_invite_friends(bridge, "") == SB_ERR_INVALID_ARG);
  CHECK(sb_invite_friends(bridge, "abc") == SB_ERR_INVALID_ARG);
  CHECK(sb_invite_friends(bridge, nullptr) == SB_ERR_INVALID_ARG);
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
  auto friends = bridge.friends_json();
  CHECK(!friends.has_value());
  if (!friends) CHECK_EQ(friends.error(), SB_ERR_NOT_SIGNED_IN);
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

}  // namespace

int main() {
  test_pure_helpers();
  test_status_json();
  test_c_abi_null_safety();
  test_open_flow();
  test_injected_factory_sign_in_fails_offline();
  if (failures == 0) {
    std::printf("squaddock_bridge_test: all checks passed\n");
    return 0;
  }
  std::fprintf(stderr, "squaddock_bridge_test: %d failure(s)\n", failures);
  return 1;
}