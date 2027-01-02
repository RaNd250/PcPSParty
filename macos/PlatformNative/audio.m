// SPDX-License-Identifier: AGPL-3.0-or-later
#import <AVFoundation/AVFoundation.h>
#include <AudioToolbox/AudioToolbox.h>
#include <pthread.h>
#include <stdatomic.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#define EXPORT __attribute__((visibility("default")))
#define FRAME 960U
#define RING 24000U

typedef struct {
    int16_t samples[RING];
    uint32_t read, count;
} PcmRing;

static uint32_t push(PcmRing *r, const int16_t *src, uint32_t count) {
    if (count > RING - r->count) return 0; // bounded, never block producer
    for (uint32_t i = 0; i < count; ++i)
        r->samples[(r->read + r->count + i) % RING] = src[i];
    r->count += count;
    return count;
}
static uint32_t pop(PcmRing *r, int16_t *dst, uint32_t capacity) {
    uint32_t count = capacity < r->count ? capacity : r->count;
    for (uint32_t i = 0; i < count; ++i) {
        dst[i] = r->samples[r->read];
        r->samples[r->read] = 0;
        r->read = (r->read + 1U) % RING;
    }
    r->count -= count;
    return count;
}

typedef struct {
    AudioQueueRef queue;
    pthread_mutex_t lock;
    atomic_bool active;
    bool input;
    PcmRing ring;
} AudioState;

static AudioStreamBasicDescription pcm_format(void) {
    return (AudioStreamBasicDescription){
        .mSampleRate = 48000, .mFormatID = kAudioFormatLinearPCM,
        .mFormatFlags = kLinearPCMFormatFlagIsSignedInteger | kLinearPCMFormatFlagIsPacked,
        .mBytesPerPacket = 2, .mFramesPerPacket = 1, .mBytesPerFrame = 2,
        .mChannelsPerFrame = 1, .mBitsPerChannel = 16
    };
}

static void output_callback(void *ctx, AudioQueueRef queue, AudioQueueBufferRef buffer) {
    AudioState *s = ctx;
    if (!atomic_load(&s->active)) return;
    uint32_t cap = buffer->mAudioDataBytesCapacity / 2U;
    memset(buffer->mAudioData, 0, cap * 2U);
    if (pthread_mutex_trylock(&s->lock) == 0) {
        pop(&s->ring, buffer->mAudioData, cap);
        pthread_mutex_unlock(&s->lock);
    }
    buffer->mAudioDataByteSize = cap * 2U;
    if (atomic_load(&s->active) && AudioQueueEnqueueBuffer(queue, buffer, 0, NULL) != noErr)
        atomic_store(&s->active, false);
}
static void input_callback(void *ctx, AudioQueueRef queue, AudioQueueBufferRef buffer,
                           const AudioTimeStamp *time, UInt32 packets,
                           const AudioStreamPacketDescription *descriptions) {
    (void)time; (void)packets; (void)descriptions;
    AudioState *s = ctx;
    if (!atomic_load(&s->active)) return;
    uint32_t size = buffer->mAudioDataByteSize;
    if (size <= buffer->mAudioDataBytesCapacity && size % 2U == 0 &&
        pthread_mutex_trylock(&s->lock) == 0) {
        push(&s->ring, buffer->mAudioData, size / 2U);
        pthread_mutex_unlock(&s->lock);
    }
    if (atomic_load(&s->active) && AudioQueueEnqueueBuffer(queue, buffer, 0, NULL) != noErr)
        atomic_store(&s->active, false);
}

EXPORT int32_t squadock_mic_authorized(void) {
    return [AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio] ==
        AVAuthorizationStatusAuthorized ? 1 : 0;
}
typedef void (*PermissionCallback)(int32_t entitled, void *ctx);
EXPORT void squadock_request_mic_permission(PermissionCallback cb, void *ctx) {
    if (!cb) return;
    AVAuthorizationStatus status = [AVCaptureDevice authorizationStatusForMediaType:AVMediaTypeAudio];
    if (status != AVAuthorizationStatusNotDetermined) {
        cb(status == AVAuthorizationStatusAuthorized ? 1 : 0, ctx);
        return;
    }
    [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL granted) {
        cb(granted ? 1 : 0, ctx);
    }];
}

EXPORT void squadock_audio_close(AudioState *s) {
    if (!s) return;
    atomic_store(&s->active, false);
    if (s->queue) {
        AudioQueueStop(s->queue, true);
        // Synchronous dispose: callbacks cannot outlive this state.
        if (AudioQueueDispose(s->queue, true) != noErr) return;
    }
    pthread_mutex_destroy(&s->lock);
    // Volatile writes prevent dead-store elimination on Apple SDKs,
    // where explicit_bzero is not declared.
    volatile unsigned char *wipe = (volatile unsigned char *)s;
    for (size_t i = 0; i < sizeof(*s); ++i) wipe[i] = 0;
    free(s);
}

EXPORT AudioState *squadock_audio_open(int32_t input, int32_t explicit_consent, int32_t *error) {
    if (!error) return NULL;
    *error = -1;
    if (!explicit_consent || (input && !squadock_mic_authorized())) return NULL;
    AudioState *s = calloc(1, sizeof(*s));
    if (!s) return NULL;
    if (pthread_mutex_init(&s->lock, NULL) != 0) { free(s); return NULL; }
    s->input = input != 0;
    atomic_init(&s->active, true);
    AudioStreamBasicDescription f = pcm_format();
    OSStatus rc = s->input ?
        AudioQueueNewInput(&f, input_callback, s, NULL, NULL, 0, &s->queue) :
        AudioQueueNewOutput(&f, output_callback, s, NULL, NULL, 0, &s->queue);
    for (int i = 0; rc == noErr && i < 4; ++i) {
        AudioQueueBufferRef buffer = NULL;
        rc = AudioQueueAllocateBuffer(s->queue, FRAME * 2U, &buffer);
        if (rc != noErr) break;
        memset(buffer->mAudioData, 0, FRAME * 2U);
        if (!s->input) buffer->mAudioDataByteSize = FRAME * 2U;
        rc = AudioQueueEnqueueBuffer(s->queue, buffer, 0, NULL);
    }
    if (rc == noErr) rc = AudioQueueStart(s->queue, NULL);
    *error = (int32_t)rc;
    if (rc != noErr) { squadock_audio_close(s); return NULL; }
    return s;
}
EXPORT int32_t squadock_audio_active(AudioState *s) {
    return s && atomic_load(&s->active) ? 1 : 0;
}
EXPORT int32_t squadock_audio_read(AudioState *s, int16_t *samples, uint32_t capacity) {
    if (!s || !s->input || !samples || capacity > RING || !atomic_load(&s->active)) return -1;
    pthread_mutex_lock(&s->lock);
    uint32_t count = pop(&s->ring, samples, capacity);
    pthread_mutex_unlock(&s->lock);
    return (int32_t)count;
}
EXPORT int32_t squadock_audio_write(AudioState *s, const int16_t *samples, uint32_t count) {
    if (!s || s->input || !samples || count > RING || !atomic_load(&s->active)) return -1;
    pthread_mutex_lock(&s->lock);
    uint32_t result = push(&s->ring, samples, count);
    pthread_mutex_unlock(&s->lock);
    return (int32_t)result;
}
EXPORT int32_t squadock_audio_volume(AudioState *s, float volume) {
    if (!s || s->input || !(volume >= 0.0f && volume <= 1.0f)) return -1;
    return AudioQueueSetParameter(s->queue, kAudioQueueParam_Volume, volume);
}
EXPORT int32_t squadock_audio_selftest(void) {
    // No OS audio devices or permissions requested by CI.
    AudioStreamBasicDescription f = pcm_format();
    if (f.mSampleRate != 48000 || f.mChannelsPerFrame != 1 || f.mBitsPerChannel != 16) return 1;
    PcmRing ring = {0};
    int16_t frame[FRAME], out[FRAME];
    for (uint32_t i = 0; i < FRAME; ++i) frame[i] = (int16_t)(i - 480);
    for (uint32_t cycle = 0; cycle < 30; ++cycle) {
        if (push(&ring, frame, FRAME) != FRAME ||
            pop(&ring, out, FRAME) != FRAME || memcmp(frame, out, sizeof(frame)) != 0) return 2;
    }
    for (uint32_t i = 0; i < RING / FRAME; ++i)
        if (push(&ring, frame, FRAME) != FRAME) return 3;
    if (push(&ring, frame, FRAME) != 0 || !ring.count) return 4;
    for (uint32_t i = 0; i < RING / FRAME; ++i)
        if (pop(&ring, out, FRAME) != FRAME) return 5;
    return pop(&ring, out, FRAME) == 0 ? 0 : 6;
}
