// SPDX-License-Identifier: AGPL-3.0-or-later
// Compile only. Do not link or run a PSN session here.
#include "party_adapter.hpp"
#include <type_traits>
using squaddock::PartyAdapter;
static_assert(!std::is_copy_constructible_v<PartyAdapter>);
static_assert(!std::is_copy_assignable_v<PartyAdapter>);
static_assert(libchiaking::party::VoiceChat::samples_per_frame == 960);
static_assert(libchiaking::party::VoiceChat::sample_rate == 48000);
static_assert(std::is_same_v<PartyAdapter::JoinResult,
                            libchiaking::Expected<void, libchiaking::party::VoiceJoinRefusal>>);
// Check actual native method signatures, but never invoke them at runtime.
static_assert(std::is_same_v<decltype(&PartyAdapter::enable_microphone), bool (PartyAdapter::*)()>);
static_assert(std::is_same_v<decltype(&PartyAdapter::in_party), bool (PartyAdapter::*)() const noexcept>);
static_assert(std::is_same_v<decltype(&PartyAdapter::mic_enabled), bool (PartyAdapter::*)() const noexcept>);
static_assert(std::is_same_v<decltype(&PartyAdapter::join),
                            PartyAdapter::JoinResult (PartyAdapter::*)(std::string_view, bool)>);
