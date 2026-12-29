// LuaJIT produces the same little-endian records the desktop reader consumes.
// All arithmetic on samples is modulo 2^32, including the bits of floats.
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include "zstd.h"
#include "common/xxhash.h"

#ifdef _WIN32
#define API __declspec(dllexport)
#else
#define API __attribute__((visibility("default")))
#endif
#define MAX_RAW (64u * 1024u * 1024u)

API uint32_t tl_checksum(const void *data, size_t size) {
    return XXH32(data, size, 0);
}

API void *tl_create(void) {
    ZSTD_CCtx *ctx = ZSTD_createCCtx();
    if (!ctx) return NULL;
    if (ZSTD_isError(ZSTD_CCtx_setParameter(ctx, ZSTD_c_compressionLevel, 9)) ||
        ZSTD_isError(ZSTD_CCtx_setParameter(ctx, ZSTD_c_checksumFlag, 1))) {
        ZSTD_freeCCtx(ctx);
        return NULL;
    }
    return ctx;
}

API void tl_free(void *ctx) { ZSTD_freeCCtx((ZSTD_CCtx *)ctx); }
API size_t tl_bound(size_t n) { return n <= MAX_RAW ? ZSTD_compressBound(n) : 0; }

// Frame table columns: object count, bullet count, parameter bytes, draw count.
static int valid(size_t size, const uint32_t *table, uint32_t frames, uint32_t width) {
    if (!size || size > MAX_RAW || !frames || frames > 32 || !table) return 0;
    if (width != 60 && width != 44 && width != 1) return 0;
    uint64_t total = 0;
    unsigned field = width == 60 ? 0 : width == 44 ? 3 : 2;
    for (unsigned i=0; i<frames; i++) total += table[i*4 + field];
    return total * width == size;
}

static void delta(uint8_t *data, size_t size, const uint32_t *table,
                  uint32_t frames, uint32_t width, int inverse) {
    unsigned col = width == 60 ? 0 : 3;
    size_t pos = inverse ? 0 : size;
    // Encode backwards, decode forwards. The first frame and new tail rows
    // are absolute. Row order and births/deaths need no special cases.
    for (unsigned step=0; step<frames; step++) {
        unsigned i = inverse ? step : frames-1-step;
        size_t current = table[4*i+col] * width;
        size_t previous = i ? table[4*(i-1)+col] * width : 0;
        if (!inverse) pos -= current;
        size_t common = current < previous ? current : previous;
        for (size_t j=0; j<common; j+=4) {
            uint32_t a, b;
            memcpy(&a, data+pos+j, 4);
            memcpy(&b, data+pos-previous+j, 4);
            a = inverse ? a+b : a-b;
            memcpy(data+pos+j, &a, 4);
        }
        if (inverse) pos += current;
    }
}

// src is a private writable staging area, never the live game objects.
API size_t tl_encode(void *ctx, void *dst, size_t cap, uint8_t *src, size_t size,
                     const uint32_t *table, uint32_t frames, uint32_t width) {
    if (!ctx || !src || !dst || !valid(size,table,frames,width)) return 0;
    uint8_t *shuffled = NULL;
    if (width != 1) {
        size_t rows = size/width;
        shuffled = malloc(size);
        if (!shuffled) return 0;
        delta(src,size,table,frames,width,0);
        for (size_t i=0; i<width; i++)
            for (size_t j=0; j<rows; j++)
                shuffled[i*rows+j] = src[j*width+i];
    }
    size_t n = ZSTD_compress2(ctx,dst,cap,shuffled ? shuffled : src,size);
    free(shuffled);
    return ZSTD_isError(n) ? 0 : n;
}

API int tl_decode(uint8_t *dst, size_t size, const uint8_t *src, size_t packed,
                  const uint32_t *table, uint32_t frames, uint32_t width) {
    if (!src || !dst || !valid(size,table,frames,width) ||
        !packed || packed > ZSTD_compressBound(size) ||
        ZSTD_getFrameContentSize(src,packed) != size ||
        ZSTD_findFrameCompressedSize(src,packed) != packed) return 0;
    uint8_t *buf = width == 1 ? dst : malloc(size);
    if (!buf) return 0;
    size_t n = ZSTD_decompress(buf,size,src,packed);
    if (width != 1) {
        if (n == size) {
            size_t rows = size/width;
            for (size_t i=0; i<width; i++)
                for (size_t j=0; j<rows; j++)
                    dst[j*width+i] = buf[i*rows+j];
            delta(dst,size,table,frames,width,1);
        }
        free(buf);
    }
    return n == size;
}
