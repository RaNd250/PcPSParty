/* Original SquadDock adapter, AGPL-3.0-or-later.
 * Synthetic codec QA only. No account, microphone, peer or service interface.
 */
#ifndef SQUADDOCK_VOICE_PROBE_H
#define SQUADDOCK_VOICE_PROBE_H
#include <stdint.h>
#if defined(_WIN32)
#  if defined(SQUADDOCK_AUDIO_BUILD)
#    define SD_AUDIO_API __declspec(dllexport)
#  else
#    define SD_AUDIO_API __declspec(dllimport)
#  endif
#elif defined(__GNUC__)
#  define SD_AUDIO_API __attribute__((visibility("default")))
#else
#  define SD_AUDIO_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

enum sd_audio_status {
    SD_AUDIO_OK = 0,
    SD_AUDIO_INVALID_ARGUMENT = 1,
    SD_AUDIO_CODEC_UNAVAILABLE = 2,
    SD_AUDIO_CODEC_FAILED = 3,
    SD_AUDIO_UNEXPECTED_RESULT = 4,
    SD_AUDIO_INTERNAL_ERROR = 5
};

enum { SD_AUDIO_ABI_VERSION = 1 };

struct sd_audio_result {
    uint32_t abi_version;
    uint32_t frames;
    uint32_t encoded_bytes;
    uint32_t decoded_samples;
    uint32_t concealed_samples;
    uint32_t silence_detected;
    uint32_t voice_detected;
    uint32_t decoded_nonzero_samples;
};

SD_AUDIO_API uint32_t sd_audio_abi_version(void);
SD_AUDIO_API const char *sd_audio_opus_version(void);
/* Generates its own synthetic input. Output is written only on success. */
SD_AUDIO_API int sd_audio_run_probe(uint32_t abi_version, uint32_t result_size,
                                    struct sd_audio_result *out);
#ifdef __cplusplus
}
#endif
#endif
