/* Original SquadDock synthetic peer QA, AGPL-3.0-or-later.
 * This is a fixed executable: no user messages, external SDP or real media.
 * It will not open a peer unless the OS network namespace is loopback-only.
 */
#include <libchiaking/platform/webrtc/provider.hpp>
#include <libchiaking/platform/runtime/threading.hpp>
#include <libchiaking/platform/runtime/clock_provider.hpp>
#include <libchiaking/detail/media/voice_encoder.hpp>
#include <libchiaking/detail/media/audio_decoder.hpp>
#include "src/core/party/model/audio_level.hpp"

#ifdef _WIN32
#include <iostream>
// No equivalent verified network isolation on hosted Windows. The volatile
// pointer forces a real link to the provider, but never calls it.
int main() {
    auto* volatile provider_link = &libchiaking::platform::make_peer_connection_provider;
    if (!provider_link) return 2;
    std::cerr << "Refused: Windows peer execution is not authorized by an isolated network namespace.\n";
    return 1;
}
#else
#include <ifaddrs.h>
#include <net/if.h>
#include <arpa/inet.h>

#include <algorithm>
#include <array>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <deque>
#include <iostream>
#include <optional>
#include <sstream>
#include <string>
#include <variant>
#include <vector>

using namespace std::chrono_literals;
namespace pf = libchiaking::platform;
namespace media = libchiaking::media;

// getifaddrs reads the current network namespace, unlike a stale sysfs mount.
bool only_loopback() {
    ifaddrs *list = nullptr;
    if (getifaddrs(&list) != 0) return false;
    bool saw_loopback = false;
    bool ok = true;
    for (auto *entry = list; entry; entry = entry->ifa_next) {
        if (!entry->ifa_name || std::string{entry->ifa_name} != "lo" ||
            !(entry->ifa_flags & IFF_LOOPBACK)) {
            ok = false;
            break;
        }
        if (!entry->ifa_addr || !(entry->ifa_flags & IFF_UP)) continue;
        if (entry->ifa_addr->sa_family == AF_INET) {
            const auto *addr = reinterpret_cast<const sockaddr_in *>(entry->ifa_addr);
            if (ntohl(addr->sin_addr.s_addr) != INADDR_LOOPBACK) {
                ok = false;
                break;
            }
            saw_loopback = true;
        } else if (entry->ifa_addr->sa_family == AF_INET6) {
            const auto *addr = reinterpret_cast<const sockaddr_in6 *>(entry->ifa_addr);
            if (!IN6_IS_ADDR_LOOPBACK(&addr->sin6_addr)) {
                ok = false;
                break;
            }
        }
    }
    freeifaddrs(list);
    return ok && saw_loopback;
}

bool only_local_candidates(const std::string &description) {
    std::istringstream input(description);
    std::string line;
    bool found = false;
    while (std::getline(input, line)) {
        if (!line.starts_with("a=candidate:")) continue;
        std::istringstream fields(line);
        std::string foundation, component, transport, priority, address, port, typ, kind;
        if (!(fields >> foundation >> component >> transport >> priority >> address >> port >> typ >> kind))
            return false;
        if (!kind.empty() && kind.back() == '\r') kind.pop_back();
        if (typ != "typ" || kind != "host" || address != "127.0.0.1")
            return false;
        found = true;
    }
    return found;
}

struct Observed {
    bool connected = false;
    bool failed = false;
    std::optional<std::string> offer, answer;
    std::optional<std::uint16_t> channel;
    std::deque<std::vector<std::byte>> payloads;
    std::optional<std::vector<std::byte>> message;

    void take(pf::PeerConnection &peer) {
        auto event = peer.next_event({}, 20ms);
        if (!event) { failed = true; return; }
        if (!*event) return;
        auto &e = **event;
        if (const auto *state = std::get_if<pf::PeerStateChanged>(&e)) {
            if (state->state == pf::PeerConnectionState::connected) connected = true;
            if (state->state == pf::PeerConnectionState::failed ||
                state->state == pf::PeerConnectionState::closed) failed = true;
        } else if (const auto *ready = std::get_if<pf::PeerOfferReady>(&e)) {
            offer = ready->sdp;
        } else if (const auto *ready = std::get_if<pf::PeerAnswerReady>(&e)) {
            answer = ready->sdp;
        } else if (const auto *opened = std::get_if<pf::PeerChannelOpened>(&e)) {
            if (opened->label == "squaddock-loopback-qa") channel = opened->stream;
        } else if (const auto *packet = std::get_if<pf::PeerMediaPacket>(&e)) {
            if (payloads.size() >= 16) failed = true;
            else payloads.push_back(packet->payload);
        } else if (const auto *msg = std::get_if<pf::PeerChannelMessage>(&e)) {
            message = msg->data;
        }
    }
};

template <class Predicate>
bool wait_for(pf::PeerConnection &a, Observed &oa, pf::PeerConnection &b,
              Observed &ob, Predicate done) {
    const auto deadline = std::chrono::steady_clock::now() + 10s;
    while (!done() && !oa.failed && !ob.failed &&
           std::chrono::steady_clock::now() < deadline) {
        oa.take(a);
        ob.take(b);
    }
    return done() && !oa.failed && !ob.failed;
}

int main() {
    if (!only_loopback()) {
        std::cerr << "Refused: current OS network namespace is not loopback-only.\n";
        return 1;
    }
    pf::DefaultThreadingProvider threading;
    pf::SteadyClock clock;
    auto provider = pf::make_peer_connection_provider(threading, clock);

    // Check both unsafe profiles are rejected before creating a connection.
    auto bad = pf::PeerConnectionProfile{};
    bad.ice_servers = {"stun:127.0.0.1:9"};
    auto rejected_ice = provider->open(bad);
    if (rejected_ice || rejected_ice.error() != pf::PeerConnectionError::invalid_argument)
        return 2;
    bad.ice_servers.clear();
    bad.accept_sha1_signatures = true;
    auto rejected_legacy = provider->open(bad);
    if (rejected_legacy || rejected_legacy.error() != pf::PeerConnectionError::invalid_argument)
        return 3;

    pf::PeerConnectionProfile profile{};
    profile.media_name = "squaddock-offline";
    profile.track_name = "generated-qa";
    auto aa = provider->open(profile);
    auto bb = provider->open(profile);
    if (!aa || !bb) return 4;
    auto &a = **aa;
    auto &b = **bb;
    Observed oa, ob;
    pf::PeerOfferLine line{};
    line.channel_label = "squaddock-loopback-qa";
    auto offered = a.offer(line);
    if (!offered || !wait_for(a, oa, b, ob, [&] { return oa.offer.has_value(); })) return 5;
    // No SDP is logged or accepted from outside this executable.
    if (!only_local_candidates(*oa.offer)) {
        std::cerr << "Refused: local offer candidate did not meet loopback rules.\n";
        return 6;
    }
    auto answered = b.answer(*oa.offer);
    if (!answered || !wait_for(a, oa, b, ob, [&] { return ob.answer.has_value(); })) return 7;
    if (!only_local_candidates(*ob.answer)) return 8;
    if (!a.accept_answer(*ob.answer)) return 9;
    if (!wait_for(a, oa, b, ob, [&] {
        return oa.connected && ob.connected && oa.channel && ob.channel;
    })) return 10;

    // Fixed test bytes, never taken from an account, user or external input.
    const std::vector<std::byte> data{std::byte{1}, std::byte{7}, std::byte{3}};
    if (!a.send_message(*oa.channel, data, true) ||
        !wait_for(a, oa, b, ob, [&] { return ob.message.has_value(); }) ||
        *ob.message != data) return 11;

    auto encoder = media::VoiceEncoder::create();
    auto decoder = media::AudioDecoder::create(media::AudioFormat{
        .channels = 1, .bits = 16, .rate = 48000, .frame_size = 960});
    if (!encoder || !decoder) return 12;
    std::array<std::int16_t, media::VoiceEncoder::samples_per_frame> samples{};
    for (std::size_t i = 0; i < samples.size(); ++i)
        samples[i] = (i % 64 < 32) ? 6000 : -6000;
    const auto level = libchiaking::party::AudioLevel::of(samples);
    std::size_t decoded_samples = 0;
    std::size_t encoded_bytes = 0;
    for (std::uint32_t frame = 0; frame < 10; ++frame) {
        auto encoded = encoder->encode(samples);
        if (!encoded || encoded->empty()) return 13;
        if (!a.send_audio(offered->mid, *encoded, frame * 960, level.extension_byte()))
            return 14;
        if (!wait_for(a, oa, b, ob, [&] { return !ob.payloads.empty(); }))
            return 15;
        auto packet = std::move(ob.payloads.front());
        ob.payloads.pop_front();
        if (packet != *encoded) return 16;
        auto decoded = decoder->decode(packet);
        if (!decoded || decoded->size() != samples.size()) return 17;
        decoded_samples += decoded->size();
        encoded_bytes += packet.size();
    }
    a.close();
    b.close();
    std::cout << "PASS isolated standard DTLS-SRTP peer loopback: 2 peers, "
              << "10 synthetic Opus frames; bytes=" << encoded_bytes
              << "; decoded_samples=" << decoded_samples
              << "; datachannel message verified; ICE servers=0; legacy SHA1=off\n";
}

#endif // _WIN32
