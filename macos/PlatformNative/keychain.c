// SPDX-License-Identifier: AGPL-3.0-or-later
#include <CoreFoundation/CoreFoundation.h>
#include <Security/Security.h>
#include <stdint.h>
#include <string.h>

#define MAX_ITEM_BYTES (64U * 1024U)
// A separate synthetic namespace is reserved for offline CI only.
// Do not search/read any unrelated Keychain records.
static CFMutableDictionaryRef item_query(int testing) {
    CFMutableDictionaryRef q = CFDictionaryCreateMutable(NULL, 0,
        &kCFTypeDictionaryKeyCallBacks, &kCFTypeDictionaryValueCallBacks);
    if (!q) return NULL;
    CFDictionarySetValue(q, kSecClass, kSecClassGenericPassword);
    CFDictionarySetValue(q, kSecAttrService, testing ?
        CFSTR("cc.squadock.desktop.ci-self-test") : CFSTR("cc.squadock.desktop"));
    CFDictionarySetValue(q, kSecAttrAccount, CFSTR("session"));
    CFDictionarySetValue(q, kSecAttrSynchronizable, kCFBooleanFalse);
    return q;
}

__attribute__((visibility("default")))
int32_t squadock_keychain_save(int testing, const uint8_t *bytes, uint32_t length) {
    if (!bytes || !length || length > MAX_ITEM_BYTES) return errSecParam;
    CFMutableDictionaryRef q = item_query(testing);
    if (!q) return errSecAllocate;
    CFDataRef data = CFDataCreate(NULL, bytes, length);
    CFMutableDictionaryRef values = CFDictionaryCreateMutable(NULL, 0,
        &kCFTypeDictionaryKeyCallBacks, &kCFTypeDictionaryValueCallBacks);
    if (!data || !values) {
        if (data) CFRelease(data);
        if (values) CFRelease(values);
        CFRelease(q); return errSecAllocate;
    }
    CFDictionarySetValue(values, kSecValueData, data);
    OSStatus status = SecItemUpdate(q, values);
    if (status == errSecItemNotFound) {
        CFDictionarySetValue(q, kSecValueData, data);
        status = SecItemAdd(q, NULL);
    }
    CFRelease(values); CFRelease(data); CFRelease(q);
    return status;
}

__attribute__((visibility("default")))
int32_t squadock_keychain_load(int testing, uint8_t *buffer, uint32_t capacity,
                              uint32_t *length) {
    if (!buffer || !length || !capacity || capacity > MAX_ITEM_BYTES)
        return errSecParam;
    *length = 0;
    CFMutableDictionaryRef q = item_query(testing);
    if (!q) return errSecAllocate;
    CFDictionarySetValue(q, kSecReturnData, kCFBooleanTrue);
    CFDictionarySetValue(q, kSecMatchLimit, kSecMatchLimitOne);
    CFTypeRef result = NULL;
    OSStatus status = SecItemCopyMatching(q, &result);
    if (status == errSecSuccess) {
        if (!result || CFGetTypeID(result) != CFDataGetTypeID()) status = errSecDecode;
        else {
            CFIndex count = CFDataGetLength((CFDataRef)result);
            if (count < 1 || count > capacity) status = errSecDecode;
            else {
                memcpy(buffer, CFDataGetBytePtr((CFDataRef)result), (size_t)count);
                *length = (uint32_t)count;
            }
        }
    }
    if (result) CFRelease(result);
    CFRelease(q);
    return status;
}

__attribute__((visibility("default")))
int32_t squadock_keychain_clear(int testing) {
    CFMutableDictionaryRef q = item_query(testing);
    if (!q) return errSecAllocate;
    OSStatus status = SecItemDelete(q);
    CFRelease(q);
    return status == errSecItemNotFound ? errSecSuccess : status;
}
