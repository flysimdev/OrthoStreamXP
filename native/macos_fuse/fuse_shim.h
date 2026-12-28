#ifndef ORTHOSTREAMXP_FUSE_SHIM_H
#define ORTHOSTREAMXP_FUSE_SHIM_H

#include <stdint.h>

#define OSXP_API __attribute__((visibility("default")))

typedef struct osxp_session osxp_session;

typedef struct {
    int64_t size;
    int64_t created_ticks, accessed_ticks, written_ticks;
    uint32_t directory, reserved;
} osxp_meta;

typedef int32_t (*osxp_emit)(void *sink, const char *name, const osxp_meta *meta, int64_t next);

typedef struct {
    uint32_t abi, bytes;
    int32_t (*stat)(void *ctx, const char *path, uint64_t fh, osxp_meta *out);
    int32_t (*open)(void *ctx, const char *path, uint32_t directory, uint64_t *fh);
    int32_t (*read)(void *ctx, uint64_t fh, int64_t offset, uint8_t *dst, uint32_t len);
    int32_t (*list)(void *ctx, uint64_t fh, int64_t offset, void *sink, osxp_emit emit);
    int32_t (*close)(void *ctx, uint64_t fh);
    void (*ended)(void *ctx, int32_t loop_status);
} osxp_callbacks;

OSXP_API int32_t osxp_fuse_detect(char *backend_name, uint32_t cap);
OSXP_API int32_t osxp_fuse_mount(const char *mountpoint, const char *volume_label,
    uint32_t threads, const osxp_callbacks *callbacks, void *user_ctx,
    osxp_session **out_session, char *err_buf, uint32_t err_cap);
OSXP_API int32_t osxp_fuse_unmount(osxp_session *session);

#endif
