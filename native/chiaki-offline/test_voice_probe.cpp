/* Original SquadDock adapter test, AGPL-3.0-or-later. */
#include "voice_probe.h"
#include <iostream>

int main() {
    sd_audio_result result{};
    result.frames = 99;
    if (sd_audio_abi_version() != SD_AUDIO_ABI_VERSION ||
        sd_audio_run_probe(0, sizeof(result), &result) != SD_AUDIO_INVALID_ARGUMENT ||
        result.frames != 99 ||
        sd_audio_run_probe(SD_AUDIO_ABI_VERSION, 1, &result) != SD_AUDIO_INVALID_ARGUMENT ||
        result.frames != 99 ||
        sd_audio_run_probe(SD_AUDIO_ABI_VERSION, sizeof(result), nullptr) != SD_AUDIO_INVALID_ARGUMENT)
        return 1;

    const auto status = sd_audio_run_probe(SD_AUDIO_ABI_VERSION, sizeof(result), &result);
    if (status != SD_AUDIO_OK) {
        std::cerr << "Synthetic audio failed: status " << status << '\n';
        return 2;
    }
    if (result.abi_version != SD_AUDIO_ABI_VERSION ||
        result.frames != 50 || result.encoded_bytes == 0 ||
        result.encoded_bytes > 20000 || result.decoded_samples != 48000 ||
        result.concealed_samples != 960 || result.silence_detected != 1 ||
        result.voice_detected != 1 || result.decoded_nonzero_samples == 0)
        return 3;
    std::cout << "PASS synthetic-only audio frames=" << result.frames
              << " encoded_bytes=" << result.encoded_bytes
              << " decoded_samples=" << result.decoded_samples
              << " conceal_samples=" << result.concealed_samples
              << " codec_tones_hz=440,880"
              << " Opus=" << sd_audio_opus_version() << '\n';
}
