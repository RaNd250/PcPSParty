/* Original SquadDock adapter, AGPL-3.0-or-later.
 * Links only selected upstream AGPL audio code and Opus for a synthetic test.
 */
#include "voice_probe.h"
#include "libchiaking/detail/media/audio_decoder.hpp"
#include "libchiaking/detail/media/voice_encoder.hpp"
#include "src/core/party/model/audio_level.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <opus.h>

using libchiaking::media::AudioDecoder;
using libchiaking::media::AudioFormat;
using libchiaking::media::VoiceEncoder;
using libchiaking::party::AudioLevel;

static_assert(sizeof(sd_audio_result) == 8 * sizeof(std::uint32_t));
static_assert(VoiceEncoder::samples_per_frame == 960);

uint32_t sd_audio_abi_version(void) {
    return SD_AUDIO_ABI_VERSION;
}

const char *sd_audio_opus_version(void) {
    return opus_get_version_string();
}

int sd_audio_run_probe(uint32_t abi_version, uint32_t result_size,
                       sd_audio_result *out) {
    if (!out || abi_version != SD_AUDIO_ABI_VERSION ||
        result_size != sizeof(sd_audio_result))
        return SD_AUDIO_INVALID_ARGUMENT;

    try {
        auto encoder = VoiceEncoder::create();
        auto decoder = AudioDecoder::create(AudioFormat{
            .channels = 1, .bits = 16, .rate = 48000, .frame_size = 960});
        if (!encoder || !decoder)
            return SD_AUDIO_CODEC_UNAVAILABLE;

        sd_audio_result local{};
        local.abi_version = SD_AUDIO_ABI_VERSION;
        std::array<std::int16_t, VoiceEncoder::samples_per_frame> samples{};
        auto silence = AudioLevel::of(samples);
        local.silence_detected = !silence.talking() && silence.dbov() == 127;

        // A fixed mathematical square wave, not a recording or musical sample.
        for (std::size_t sample = 0; sample < samples.size(); ++sample)
            samples[sample] = (sample % 64 < 32) ? 6000 : -6000;
        local.voice_detected = AudioLevel::of(samples).talking();

        for (int block = 0; block < 50; ++block) {
            auto frame = encoder->encode(samples);
            if (!frame || frame->empty() ||
                frame->size() > VoiceEncoder::most_frame_bytes)
                return SD_AUDIO_CODEC_FAILED;
            auto decoded = decoder->decode(*frame);
            if (!decoded || decoded->size() != samples.size())
                return SD_AUDIO_CODEC_FAILED;

            ++local.frames;
            local.encoded_bytes += static_cast<std::uint32_t>(frame->size());
            local.decoded_samples += static_cast<std::uint32_t>(decoded->size());
            local.decoded_nonzero_samples += static_cast<std::uint32_t>(
                std::ranges::count_if(*decoded, [](auto value) { return value != 0; }));
        }

        auto concealed = decoder->conceal();
        if (!concealed || concealed->size() != samples.size())
            return SD_AUDIO_CODEC_FAILED;
        local.concealed_samples = static_cast<std::uint32_t>(concealed->size());
        if (!local.silence_detected || !local.voice_detected ||
            local.frames != 50 || local.decoded_samples != 48000 ||
            !local.decoded_nonzero_samples)
            return SD_AUDIO_UNEXPECTED_RESULT;
        *out = local;
        return SD_AUDIO_OK;
    } catch (...) {
        // Never allow a C++ exception to cross the stable C ABI.
        return SD_AUDIO_INTERNAL_ERROR;
    }
}
