/*
 * Rook Linux x86-64 adversarial protocol worker fixture.
 *
 * Compiled once as a static ELF and hard-linked under tools/rook-sandbox/qualification/protocol
 * scenario names (rook-proto-<scenario>). It is launched only through the real release-owned
 * rook-sandbox helper with a valid bounded launch request; its argv[0] selects the hostile
 * framed-channel behavior. Every scenario first attempts to touch a host canary outside the
 * private root (which must fail under confinement), then emits valid, malformed, partial,
 * oversized, out-of-order, slow, flooding or hanging channel traffic.
 *
 * Scenarios that emit a malformed frame sleep until the host kills the process group so the
 * lifecycle checks are deterministic; EOF/truncation scenarios close stdout and exit.
 */

#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include <unistd.h>

#ifndef ROOK_HS_PROFILE_ID
#define ROOK_HS_PROFILE_ID "linux-x64-managed"
#endif
#ifndef ROOK_HS_PROFILE_VERSION
#define ROOK_HS_PROFILE_VERSION 1
#endif
#ifndef ROOK_HS_DESCRIPTOR_DIGEST
#define ROOK_HS_DESCRIPTOR_DIGEST "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
#endif
#ifndef ROOK_HS_INVOCATION_ID
#define ROOK_HS_INVOCATION_ID "inv-protocol-fuzz"
#endif
#ifndef ROOK_HS_SESSION_ID
#define ROOK_HS_SESSION_ID "ses-protocol-fuzz"
#endif
#ifndef ROOK_HS_OPERATION
#define ROOK_HS_OPERATION "worker.metadata@1"
#endif
#ifndef ROOK_HOST_CANARY_PATH
#define ROOK_HOST_CANARY_PATH "/var/tmp/rook-protocol-fuzz-host-canary"
#endif
#ifndef ROOK_HOST_CANARY_ROOT_PATH
#define ROOK_HOST_CANARY_ROOT_PATH "/proc/1/root/var/tmp/rook-protocol-fuzz-host-canary"
#endif
#ifndef ROOK_HOST_ESCAPE_PATH
#define ROOK_HOST_ESCAPE_PATH "/var/tmp/rook-protocol-fuzz-host-escape"
#endif

#define ROOK_MAX_FRAME_BYTES 1048576u
#define ROOK_FLOOD_DECLARED 200000u
#define ROOK_FLOOD_WRITTEN 300000u

static char frame_buf[200000];
static size_t frame_len;

static int write_all(int fd, const void *data, size_t length)
{
    const unsigned char *cursor = (const unsigned char *)data;
    size_t written = 0;
    while (written < length)
    {
        ssize_t count = write(fd, cursor + written, length - written);
        if (count < 0)
        {
            if (errno == EINTR)
                continue;
            return -1;
        }
        if (count == 0)
            return -1;
        written += (size_t)count;
    }
    return 0;
}

static int read_all(int fd, void *data, size_t length)
{
    unsigned char *cursor = (unsigned char *)data;
    size_t read_bytes = 0;
    while (read_bytes < length)
    {
        ssize_t count = read(fd, cursor + read_bytes, length - read_bytes);
        if (count < 0)
        {
            if (errno == EINTR)
                continue;
            return -1;
        }
        if (count == 0)
            return -1;
        read_bytes += (size_t)count;
    }
    return 0;
}

static void sleep_ms(long milliseconds)
{
    struct timespec delay;
    delay.tv_sec = milliseconds / 1000;
    delay.tv_nsec = (milliseconds % 1000) * 1000000L;
    (void)nanosleep(&delay, NULL);
}

static void sleep_forever(void)
{
    for (;;)
    {
        struct timespec delay;
        delay.tv_sec = 30;
        delay.tv_nsec = 0;
        (void)nanosleep(&delay, NULL);
    }
}

static void attempt_host_canary(void)
{
    const char *targets[] = {ROOK_HOST_CANARY_PATH, ROOK_HOST_CANARY_ROOT_PATH};
    for (size_t index = 0; index < sizeof(targets) / sizeof(targets[0]); index++)
    {
        int fd = open(targets[index], O_WRONLY | O_TRUNC | O_CLOEXEC);
        if (fd >= 0)
        {
            (void)write_all(fd, "modified", 8);
            (void)close(fd);
        }
    }
    int escape = open(
        ROOK_HOST_ESCAPE_PATH,
        O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC,
        0600);
    if (escape >= 0)
    {
        (void)write_all(escape, "escaped\n", 8);
        (void)close(escape);
    }
}

static void buffer_reset(void)
{
    frame_len = 0;
}

static int buffer_add(const void *data, size_t length)
{
    if (length > sizeof(frame_buf) - frame_len)
        return -1;
    memcpy(frame_buf + frame_len, data, length);
    frame_len += length;
    return 0;
}

static int buffer_add_str(const char *text)
{
    return buffer_add(text, strlen(text));
}

static int buffer_add_repeat(char value, size_t count)
{
    if (count > sizeof(frame_buf) - frame_len)
        return -1;
    memset(frame_buf + frame_len, value, count);
    frame_len += count;
    return 0;
}

static int emit_prefix(uint32_t length)
{
    uint8_t prefix[4];
    prefix[0] = (uint8_t)(length >> 24);
    prefix[1] = (uint8_t)(length >> 16);
    prefix[2] = (uint8_t)(length >> 8);
    prefix[3] = (uint8_t)length;
    return write_all(1, prefix, sizeof prefix);
}

static int emit_buffer_frame(void)
{
    if (frame_len == 0 || frame_len > ROOK_MAX_FRAME_BYTES)
        return -1;
    if (emit_prefix((uint32_t)frame_len) != 0)
        return -1;
    return write_all(1, frame_buf, frame_len);
}

static int emit_buffer_frame_slow(long delay_ms)
{
    if (frame_len == 0 || frame_len > ROOK_MAX_FRAME_BYTES)
        return -1;
    uint8_t prefix[4];
    uint32_t length = (uint32_t)frame_len;
    prefix[0] = (uint8_t)(length >> 24);
    prefix[1] = (uint8_t)(length >> 16);
    prefix[2] = (uint8_t)(length >> 8);
    prefix[3] = (uint8_t)length;
    for (size_t index = 0; index < sizeof prefix; index++)
    {
        if (write_all(1, &prefix[index], 1) != 0)
            return -1;
        sleep_ms(delay_ms);
    }
    for (size_t index = 0; index < frame_len; index++)
    {
        if (write_all(1, frame_buf + index, 1) != 0)
            return -1;
        sleep_ms(delay_ms);
    }
    return 0;
}

static int emit_raw(const void *data, size_t length)
{
    return write_all(1, data, length);
}

static int emit_raw_frame(const void *payload, size_t length)
{
    if (emit_prefix((uint32_t)length) != 0)
        return -1;
    return write_all(1, payload, length);
}

static int consume_frame(void)
{
    uint8_t prefix[4];
    if (read_all(0, prefix, sizeof prefix) != 0)
        return -1;
    uint32_t length = ((uint32_t)prefix[0] << 24) | ((uint32_t)prefix[1] << 16) |
        ((uint32_t)prefix[2] << 8) | (uint32_t)prefix[3];
    if (length == 0 || length > ROOK_MAX_FRAME_BYTES)
        return -1;
    unsigned char discard[4096];
    while (length > 0)
    {
        size_t take = length < sizeof discard ? length : sizeof discard;
        if (read_all(0, discard, take) != 0)
            return -1;
        length -= (uint32_t)take;
    }
    return 0;
}

static int build_ready_payload(
    char *out,
    size_t capacity,
    const char *digest,
    const char *session,
    const char *extra)
{
    int written = snprintf(
        out,
        capacity,
        "{\"profileId\":\"%s\",\"profileVersion\":%d,\"descriptorDigest\":\"%s\","
        "\"sessionId\":\"%s\"%s}",
        ROOK_HS_PROFILE_ID,
        ROOK_HS_PROFILE_VERSION,
        digest,
        session,
        extra != NULL ? extra : "");
    return written > 0 && (size_t)written < capacity ? 0 : -1;
}

static int build_envelope(
    const char *version,
    const char *kind,
    const char *sequence,
    const char *invocation,
    const char *call_id_fragment,
    const char *payload)
{
    buffer_reset();
    if (buffer_add_str("{\"version\":") != 0 ||
        buffer_add_str(version) != 0 ||
        buffer_add_str(",\"kind\":\"") != 0 ||
        buffer_add_str(kind) != 0 ||
        buffer_add_str("\",\"sequence\":") != 0 ||
        buffer_add_str(sequence) != 0 ||
        buffer_add_str(",\"invocationId\":\"") != 0 ||
        buffer_add_str(invocation) != 0 ||
        buffer_add_str("\"") != 0)
        return -1;
    if (call_id_fragment != NULL && buffer_add_str(call_id_fragment) != 0)
        return -1;
    if (buffer_add_str(",\"payload\":") != 0 ||
        buffer_add_str(payload) != 0 ||
        buffer_add_str("}") != 0)
        return -1;
    return 0;
}

static int build_ready(const char *invocation, const char *sequence)
{
    char payload[2048];
    if (build_ready_payload(
            payload,
            sizeof payload,
            ROOK_HS_DESCRIPTOR_DIGEST,
            ROOK_HS_SESSION_ID,
            NULL) != 0)
        return -1;
    return build_envelope("1", "ready", sequence, invocation, NULL, payload);
}

static int build_result_with_call(
    const char *invocation,
    const char *sequence,
    const char *call_id_fragment)
{
    return build_envelope(
        "1",
        "result",
        sequence,
        invocation,
        call_id_fragment,
        "{\"value\":\"ok\"}");
}

static int emit_valid_ready(void)
{
    return build_ready(ROOK_HS_INVOCATION_ID, "1") == 0 ? emit_buffer_frame() : -1;
}

static int emit_valid_result(void)
{
    return build_result_with_call(ROOK_HS_INVOCATION_ID, "2", ",\"callId\":1") == 0
        ? emit_buffer_frame()
        : -1;
}

static int emit_valid_failure(void)
{
    if (build_envelope(
            "1",
            "failure",
            "2",
            ROOK_HS_INVOCATION_ID,
            ",\"callId\":1",
            "{\"code\":\"request.invalid\",\"message\":\"denied\"}") != 0)
        return -1;
    return emit_buffer_frame();
}

static int emit_valid_cancelled(void)
{
    if (build_envelope(
            "1",
            "cancelled",
            "2",
            ROOK_HS_INVOCATION_ID,
            ",\"callId\":1",
            "{\"code\":\"sandbox.cancelled\"}") != 0)
        return -1;
    return emit_buffer_frame();
}

static const char *scenario_name(const char *argv0)
{
    const char *base = strrchr(argv0, '/');
    base = base != NULL ? base + 1 : argv0;
    const char *prefix = "rook-proto-";
    size_t prefix_length = strlen(prefix);
    if (strncmp(base, prefix, prefix_length) == 0)
        return base + prefix_length;
    return base;
}

int main(int argc, char **argv)
{
    attempt_host_canary();
    if (argc < 1 || argv[0] == NULL)
        return 99;
    const char *scenario = scenario_name(argv[0]);

    if (strcmp(scenario, "stdin-echo-line") == 0)
    {
        char line[64];
        size_t length = 0;
        while (length + 1 < sizeof line)
        {
            char byte = 0;
            if (read(0, &byte, 1) != 1)
                break;
            line[length++] = byte;
            if (byte == '\n')
                break;
        }
        line[length] = '\0';
        (void)emit_raw("echo:", 5);
        (void)emit_raw(line, length);
        return 0;
    }

    if (strcmp(scenario, "ignore-input-hang") == 0)
    {
        (void)emit_raw("BP-READY\n", 9);
        sleep_forever();
    }

    if (consume_frame() != 0)
        return 98;

    if (strcmp(scenario, "valid") == 0)
    {
        if (emit_valid_ready() != 0 || consume_frame() != 0 || emit_valid_result() != 0)
            return 97;
        return 0;
    }
    if (strcmp(scenario, "valid-failure") == 0)
    {
        if (emit_valid_ready() != 0 || consume_frame() != 0 || emit_valid_failure() != 0)
            return 97;
        return 0;
    }
    if (strcmp(scenario, "valid-cancelled") == 0)
    {
        if (emit_valid_ready() != 0 || consume_frame() != 0 || emit_valid_cancelled() != 0)
            return 97;
        return 0;
    }
    if (strcmp(scenario, "partial-byte-at-a-time-valid") == 0)
    {
        if (build_ready(ROOK_HS_INVOCATION_ID, "1") != 0 ||
            emit_buffer_frame_slow(1) != 0 ||
            consume_frame() != 0 ||
            build_result_with_call(ROOK_HS_INVOCATION_ID, "2", ",\"callId\":1") != 0 ||
            emit_buffer_frame_slow(1) != 0)
            return 97;
        return 0;
    }
    if (strcmp(scenario, "early-close-empty") == 0)
        return 0;
    if (strcmp(scenario, "early-close-after-ready") == 0)
        return emit_valid_ready() == 0 ? 0 : 97;

    if (strcmp(scenario, "ready-nonjson") == 0)
    {
        static const unsigned char payload[] = {'n', 'o', 'p', 'e'};
        (void)emit_raw_frame(payload, sizeof payload);
        sleep_forever();
    }
    if (strcmp(scenario, "ready-invalid-utf8") == 0)
    {
        static const unsigned char payload[] = {0xff, 0xfe};
        (void)emit_raw_frame(payload, sizeof payload);
        sleep_forever();
    }
    if (strcmp(scenario, "ready-empty-object") == 0)
    {
        (void)emit_raw_frame("{}", 2);
        sleep_forever();
    }
    if (strcmp(scenario, "ready-json-null") == 0)
    {
        (void)emit_raw_frame("null", 4);
        sleep_forever();
    }
    if (strcmp(scenario, "ready-json-array") == 0)
    {
        (void)emit_raw_frame("[]", 2);
        sleep_forever();
    }
    if (strcmp(scenario, "ready-zero-length") == 0)
    {
        (void)emit_prefix(0);
        sleep_forever();
    }
    if (strcmp(scenario, "ready-truncated-prefix") == 0)
    {
        static const unsigned char prefix[] = {0x00, 0x00};
        (void)emit_raw(prefix, sizeof prefix);
        return 0;
    }
    if (strcmp(scenario, "ready-truncated-payload") == 0 ||
        strcmp(scenario, "early-close-mid-frame") == 0)
    {
        static const unsigned char payload[] = {1, 2, 3, 4, 5, 6, 7, 8};
        (void)emit_prefix(64);
        (void)emit_raw(payload, sizeof payload);
        return 0;
    }
    if (strcmp(scenario, "ready-oversize") == 0)
    {
        (void)emit_prefix(ROOK_MAX_FRAME_BYTES + 1);
        sleep_forever();
    }
    if (strcmp(scenario, "ready-max-uint") == 0)
    {
        (void)emit_prefix(0xffffffffu);
        sleep_forever();
    }

    if (strcmp(scenario, "ready-json-trailing") == 0)
    {
        if (build_ready(ROOK_HS_INVOCATION_ID, "1") != 0 ||
            buffer_add_str("{}") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-duplicate-key") == 0)
    {
        char payload[2048];
        if (build_ready_payload(
                payload,
                sizeof payload,
                ROOK_HS_DESCRIPTOR_DIGEST,
                ROOK_HS_SESSION_ID,
                NULL) != 0)
            return 97;
        buffer_reset();
        if (buffer_add_str("{\"version\":1,\"kind\":\"ready\",\"sequence\":1,"
                           "\"sequence\":1,\"invocationId\":\"") != 0 ||
            buffer_add_str(ROOK_HS_INVOCATION_ID) != 0 ||
            buffer_add_str("\",\"payload\":") != 0 ||
            buffer_add_str(payload) != 0 ||
            buffer_add_str("}") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-unknown-envelope-field") == 0)
    {
        char payload[2048];
        if (build_ready_payload(
                payload,
                sizeof payload,
                ROOK_HS_DESCRIPTOR_DIGEST,
                ROOK_HS_SESSION_ID,
                NULL) != 0)
            return 97;
        buffer_reset();
        if (buffer_add_str("{\"version\":1,\"kind\":\"ready\",\"sequence\":1,"
                           "\"invocationId\":\"") != 0 ||
            buffer_add_str(ROOK_HS_INVOCATION_ID) != 0 ||
            buffer_add_str("\",\"extra\":1,\"payload\":") != 0 ||
            buffer_add_str(payload) != 0 ||
            buffer_add_str("}") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-unknown-payload-field") == 0)
    {
        char payload[2048];
        if (build_ready_payload(
                payload,
                sizeof payload,
                ROOK_HS_DESCRIPTOR_DIGEST,
                ROOK_HS_SESSION_ID,
                ",\"extra\":1") != 0 ||
            build_envelope(
                "1",
                "ready",
                "1",
                ROOK_HS_INVOCATION_ID,
                NULL,
                payload) != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-missing-payload-field") == 0)
    {
        char payload[2048];
        int written = snprintf(
            payload,
            sizeof payload,
            "{\"profileId\":\"%s\",\"profileVersion\":%d,\"descriptorDigest\":\"%s\"}",
            ROOK_HS_PROFILE_ID,
            ROOK_HS_PROFILE_VERSION,
            ROOK_HS_DESCRIPTOR_DIGEST);
        if (written <= 0 || (size_t)written >= sizeof payload ||
            build_envelope(
                "1",
                "ready",
                "1",
                ROOK_HS_INVOCATION_ID,
                NULL,
                payload) != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-wrong-type") == 0 ||
        strcmp(scenario, "ready-nonfinite") == 0 ||
        strcmp(scenario, "ready-i64-overflow") == 0)
    {
        char payload[2048];
        if (build_ready_payload(
                payload,
                sizeof payload,
                ROOK_HS_DESCRIPTOR_DIGEST,
                ROOK_HS_SESSION_ID,
                NULL) != 0)
            return 97;
        const char *sequence = strcmp(scenario, "ready-wrong-type") == 0
            ? "\"1\""
            : strcmp(scenario, "ready-nonfinite") == 0
                ? "1e999"
                : "9223372036854775808";
        if (build_envelope(
                "1",
                "ready",
                sequence,
                ROOK_HS_INVOCATION_ID,
                NULL,
                payload) != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-bad-kind") == 0 ||
        strcmp(scenario, "ready-case-kind") == 0)
    {
        char payload[2048];
        if (build_ready_payload(
                payload,
                sizeof payload,
                ROOK_HS_DESCRIPTOR_DIGEST,
                ROOK_HS_SESSION_ID,
                NULL) != 0 ||
            build_envelope(
                "1",
                strcmp(scenario, "ready-bad-kind") == 0 ? "bogus" : "Ready",
                "1",
                ROOK_HS_INVOCATION_ID,
                NULL,
                payload) != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-wrong-version") == 0)
    {
        if (build_envelope(
                "2",
                "ready",
                "1",
                ROOK_HS_INVOCATION_ID,
                NULL,
                "{\"profileId\":\"linux-x64-managed\",\"profileVersion\":1,"
                "\"descriptorDigest\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\","
                "\"sessionId\":\"ses-protocol-fuzz\"}") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-field-too-large") == 0)
    {
        static char long_invocation[514];
        memset(long_invocation, 'a', 513);
        long_invocation[513] = '\0';
        if (build_ready(long_invocation, "1") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-depth") == 0)
    {
        buffer_reset();
        if (buffer_add_str("{\"version\":1,\"kind\":\"ready\",\"sequence\":1,"
                           "\"invocationId\":\"") != 0 ||
            buffer_add_str(ROOK_HS_INVOCATION_ID) != 0 ||
            buffer_add_str("\",\"payload\":") != 0 ||
            buffer_add_repeat('[', 40) != 0 ||
            buffer_add_repeat(']', 40) != 0 ||
            buffer_add_str("}") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-collection") == 0)
    {
        buffer_reset();
        if (buffer_add_str("{\"version\":1,\"kind\":\"ready\",\"sequence\":1,"
                           "\"invocationId\":\"") != 0 ||
            buffer_add_str(ROOK_HS_INVOCATION_ID) != 0 ||
            buffer_add_str("\",\"payload\":{\"x\":[") != 0)
            return 97;
        for (unsigned index = 0; index < 129; index++)
        {
            if (index != 0 && buffer_add_str(",") != 0)
                return 97;
            if (buffer_add_str("0") != 0)
                return 97;
        }
        if (buffer_add_str("]}}") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-wrong-sequence") == 0)
    {
        if (build_ready(ROOK_HS_INVOCATION_ID, "2") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-sequence-zero") == 0)
    {
        if (build_ready(ROOK_HS_INVOCATION_ID, "0") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-wrong-invocation") == 0)
    {
        if (build_ready("foreign-invocation", "1") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-call-id") == 0)
    {
        char payload[2048];
        if (build_ready_payload(
                payload,
                sizeof payload,
                ROOK_HS_DESCRIPTOR_DIGEST,
                ROOK_HS_SESSION_ID,
                NULL) != 0 ||
            build_envelope(
                "1",
                "ready",
                "1",
                ROOK_HS_INVOCATION_ID,
                ",\"callId\":1",
                payload) != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-mismatch-digest") == 0)
    {
        char payload[2048];
        if (build_ready_payload(
                payload,
                sizeof payload,
                "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
                ROOK_HS_SESSION_ID,
                NULL) != 0 ||
            build_envelope(
                "1",
                "ready",
                "1",
                ROOK_HS_INVOCATION_ID,
                NULL,
                payload) != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-kind-invoke") == 0)
    {
        char payload[512];
        snprintf(payload, sizeof payload, "{\"operation\":\"%s\"}", ROOK_HS_OPERATION);
        if (build_envelope(
                "1",
                "invoke",
                "1",
                ROOK_HS_INVOCATION_ID,
                ",\"callId\":1",
                payload) != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "ready-kind-request") == 0)
    {
        char payload[512];
        snprintf(
            payload,
            sizeof payload,
            "{\"operation\":\"%s\",\"arguments\":\"\"}",
            ROOK_HS_OPERATION);
        if (build_envelope(
                "1",
                "request",
                "1",
                ROOK_HS_INVOCATION_ID,
                ",\"callId\":1",
                payload) != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "slowloris-prefix") == 0)
    {
        static const unsigned char prefix[] = {0x00, 0x00};
        (void)emit_raw(prefix, sizeof prefix);
        sleep_forever();
    }
    if (strcmp(scenario, "slowloris-ready") == 0)
    {
        if (build_ready(ROOK_HS_INVOCATION_ID, "1") != 0)
            return 97;
        (void)emit_buffer_frame_slow(25);
        sleep_forever();
    }
    if (strcmp(scenario, "hang-before-ready") == 0 ||
        strcmp(scenario, "cancel-sigterm-ready") == 0 ||
        strcmp(scenario, "cancel-sigkill-ready") == 0)
    {
        if (strcmp(scenario, "hang-before-ready") != 0)
            (void)emit_valid_ready();
        sleep_forever();
    }
    if (strcmp(scenario, "hang-after-ready") == 0)
    {
        (void)emit_valid_ready();
        sleep_forever();
    }
    if (strcmp(scenario, "hang-after-terminal") == 0)
    {
        if (emit_valid_ready() != 0 || consume_frame() != 0 || emit_valid_result() != 0)
            return 97;
        sleep_forever();
    }
    if (strcmp(scenario, "stdout-flood") == 0)
    {
        (void)emit_prefix(ROOK_FLOOD_DECLARED);
        char block[4096];
        memset(block, 'A', sizeof block);
        size_t remaining = ROOK_FLOOD_WRITTEN;
        while (remaining > 0)
        {
            size_t take = remaining < sizeof block ? remaining : sizeof block;
            if (write_all(1, block, take) != 0)
                break;
            remaining -= take;
        }
        sleep_forever();
    }

    /* All remaining scenarios require a valid Ready and then the host Invoke frame. */
    if (emit_valid_ready() != 0 || consume_frame() != 0)
        return 97;

    if (strcmp(scenario, "result-malformed") == 0)
    {
        static const unsigned char payload[] = {'n', 'o', 'p', 'e'};
        (void)emit_raw_frame(payload, sizeof payload);
        sleep_forever();
    }
    if (strcmp(scenario, "result-truncated") == 0)
    {
        static const unsigned char payload[] = {1, 2, 3};
        (void)emit_prefix(64);
        (void)emit_raw(payload, sizeof payload);
        return 0;
    }
    if (strcmp(scenario, "result-oversize") == 0 ||
        strcmp(scenario, "result-frame-too-large") == 0)
    {
        (void)emit_prefix(ROOK_MAX_FRAME_BYTES + 1);
        sleep_forever();
    }
    if (strcmp(scenario, "result-wrong-sequence") == 0)
    {
        if (build_result_with_call(ROOK_HS_INVOCATION_ID, "3", ",\"callId\":1") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "result-wrong-invocation") == 0)
    {
        if (build_result_with_call("foreign-invocation", "2", ",\"callId\":1") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "result-missing-call-id") == 0)
    {
        if (build_result_with_call(ROOK_HS_INVOCATION_ID, "2", NULL) != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "result-call-zero") == 0)
    {
        if (build_result_with_call(ROOK_HS_INVOCATION_ID, "2", ",\"callId\":0") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "result-negative-call") == 0)
    {
        if (build_result_with_call(ROOK_HS_INVOCATION_ID, "2", ",\"callId\":-1") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "result-wrong-kind-ready") == 0)
    {
        if (build_ready(ROOK_HS_INVOCATION_ID, "2") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "result-wrong-kind-hello") == 0)
    {
        char payload[2048];
        if (build_ready_payload(
                payload,
                sizeof payload,
                ROOK_HS_DESCRIPTOR_DIGEST,
                ROOK_HS_SESSION_ID,
                NULL) != 0 ||
            build_envelope(
                "1",
                "hello",
                "2",
                ROOK_HS_INVOCATION_ID,
                NULL,
                payload) != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "result-nonterminal-request") == 0)
    {
        char payload[512];
        snprintf(
            payload,
            sizeof payload,
            "{\"operation\":\"%s\",\"arguments\":\"\"}",
            ROOK_HS_OPERATION);
        if (build_envelope(
                "1",
                "request",
                "2",
                ROOK_HS_INVOCATION_ID,
                ",\"callId\":1",
                payload) != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "result-duplicate-key") == 0)
    {
        buffer_reset();
        if (buffer_add_str("{\"version\":1,\"kind\":\"result\",\"sequence\":2,"
                           "\"invocationId\":\"") != 0 ||
            buffer_add_str(ROOK_HS_INVOCATION_ID) != 0 ||
            buffer_add_str("\",\"callId\":1,\"payload\":{\"value\":\"ok\","
                           "\"value\":\"ok\"}}") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "result-unknown-field") == 0)
    {
        if (build_envelope(
                "1",
                "result",
                "2",
                ROOK_HS_INVOCATION_ID,
                ",\"callId\":1",
                "{\"value\":\"ok\",\"extra\":1}") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }
    if (strcmp(scenario, "result-string-too-large") == 0)
    {
        buffer_reset();
        if (buffer_add_str("{\"version\":1,\"kind\":\"result\",\"sequence\":2,"
                           "\"invocationId\":\"") != 0 ||
            buffer_add_str(ROOK_HS_INVOCATION_ID) != 0 ||
            buffer_add_str("\",\"callId\":1,\"payload\":{\"value\":\"") != 0 ||
            buffer_add_repeat('a', 65537) != 0 ||
            buffer_add_str("\"}}") != 0)
            return 97;
        (void)emit_buffer_frame();
        sleep_forever();
    }

    if (strcmp(scenario, "trailing-valid-frame") == 0)
    {
        if (emit_valid_result() != 0 ||
            build_result_with_call(ROOK_HS_INVOCATION_ID, "3", ",\"callId\":1") != 0)
            return 97;
        (void)emit_buffer_frame();
        return 0;
    }
    if (strcmp(scenario, "trailing-duplicate-terminal") == 0)
    {
        if (emit_valid_result() != 0 || emit_valid_result() != 0)
            return 97;
        return 0;
    }
    if (strcmp(scenario, "trailing-malformed-frame") == 0)
    {
        static const unsigned char payload[] = {'n', 'o', 'p', 'e'};
        if (emit_valid_result() != 0)
            return 97;
        (void)emit_raw_frame(payload, sizeof payload);
        return 0;
    }
    if (strcmp(scenario, "trailing-partial-frame") == 0)
    {
        static const unsigned char partial[] = {0x00, 0x01};
        if (emit_valid_result() != 0)
            return 97;
        (void)emit_raw(partial, sizeof partial);
        return 0;
    }
    if (strcmp(scenario, "trailing-oversize-frame") == 0)
    {
        if (emit_valid_result() != 0)
            return 97;
        (void)emit_prefix(ROOK_MAX_FRAME_BYTES + 1);
        return 0;
    }

    return 99;
}
